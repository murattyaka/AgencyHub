using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Security.Domain;
using AgencyHub.Modules.Security.Infrastructure;
using AgencyHub.Modules.Website.Contracts;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Security.Application;

/// <summary>
/// Worker-only. Keeps security profiles in sync with websites, performs requested/weekly ownership checks and runs
/// due scans ONE AT A TIME (active requests are deliberately slow and polite). Every job runs in its own tenant scope.
/// </summary>
internal sealed partial class SecurityScheduler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<SecurityOptions> _options;
    private readonly ILogger<SecurityScheduler> _logger;
    private DateTimeOffset _lastSync = DateTimeOffset.MinValue;

    public SecurityScheduler(IServiceScopeFactory scopes, TimeProvider timeProvider, IOptions<SecurityOptions> options, ILogger<SecurityScheduler> logger)
    {
        _scopes = scopes;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(_logger, _options.Value.ScanIntervalHours);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.Value.TickSeconds), _timeProvider);
        do
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogTickFailed(_logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One pass: sync, verification checks, then at most one scan. Also called directly by tests.</summary>
    internal async Task TickAsync(CancellationToken cancellationToken, bool synchronize = true)
    {
        var now = _timeProvider.GetUtcNow();
        if (synchronize && now - _lastSync >= TimeSpan.FromSeconds(_options.Value.SyncSeconds))
        {
            await SynchronizeSitesAsync(cancellationToken);
            _lastSync = now;
        }

        List<(Guid Id, Guid AgencyId)> toVerify;
        (Guid Id, Guid AgencyId)? toScan;
        using (var scope = _scopes.CreateScope())
        {
            var sites = await PlatformSites(scope).ToListAsync(cancellationToken);
            toVerify = sites.Where(s => s.NeedsVerificationCheck(now)).Select(s => (s.Id, s.AgencyId)).Take(20).ToList();
            toScan = sites.Where(s => s.IsScanDue(now))
                .OrderBy(s => s.ScanRequestedAtUtc is null).ThenBy(s => s.NextScanAtUtc)
                .Select(s => ((Guid, Guid)?)(s.Id, s.AgencyId))
                .FirstOrDefault();
        }

        foreach (var (id, agencyId) in toVerify)
        {
            await InTenantAsync(agencyId, sp => VerifyAsync(sp, id, cancellationToken));
        }

        if (toScan is { } scan)
        {
            await InTenantAsync(scan.AgencyId, sp => sp.GetRequiredService<SecurityScanRunner>().RunAsync(scan.Id, cancellationToken));
        }
    }

    private async Task VerifyAsync(IServiceProvider services, Guid siteId, CancellationToken cancellationToken)
    {
        var db = services.GetRequiredService<SecurityModuleDbContext>();
        var site = await db.Sites.SingleOrDefaultAsync(s => s.Id == siteId, cancellationToken);
        if (site is null)
        {
            return;
        }

        var wasVerified = site.IsVerified;
        var (method, error) = await services.GetRequiredService<OwnershipVerifier>().VerifyAsync(site, cancellationToken);
        var now = _timeProvider.GetUtcNow();
        if (method is { } m)
        {
            site.MarkVerified(m, now);
        }
        else
        {
            site.MarkVerificationFailed(wasVerified ? $"Doğrulama kaldırılmış görünüyor, aktif tarama durduruldu. {error}" : error ?? "Doğrulanamadı.", now);
        }

        await db.SaveChangesAsync(cancellationToken);
        LogVerification(_logger, site.WebsiteId, site.VerificationStatus);
    }

    private async Task InTenantAsync(Guid agencyId, Func<IServiceProvider, Task> work)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
            await work(scope.ServiceProvider);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogJobFailed(_logger, ex, agencyId);
        }
    }

    private async Task SynchronizeSitesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<MonitoringTarget> targets;
        List<Guid> knownAgencies;
        using (var scope = _scopes.CreateScope())
        {
            targets = await scope.ServiceProvider.GetRequiredService<IWebsiteMonitoringTargets>().ListActiveAsync(cancellationToken);
            knownAgencies = await PlatformSites(scope).Select(s => s.AgencyId).Distinct().ToListAsync(cancellationToken);
        }

        foreach (var agencyId in targets.Select(t => t.AgencyId).Concat(knownAgencies).Distinct())
        {
            await InTenantAsync(agencyId, async sp =>
            {
                var db = sp.GetRequiredService<SecurityModuleDbContext>();
                var agencyTargets = targets.Where(t => t.AgencyId == agencyId).ToDictionary(t => t.WebsiteId);
                foreach (var site in await db.Sites.ToListAsync(cancellationToken))
                {
                    if (agencyTargets.Remove(site.WebsiteId, out var target))
                    {
                        site.UpdateTarget(target.Name, target.Url); // a new host resets verification
                        site.Enable();
                    }
                    else
                    {
                        site.Disable();
                    }
                }

                foreach (var target in agencyTargets.Values)
                {
                    db.Sites.Add(new SecuritySite(target.WebsiteId, target.Name, target.Url));
                }

                await db.SaveChangesAsync(cancellationToken);
            });
        }
    }

    /// <summary>SECURITY REVIEWED: the platform scheduler reads scheduling fields across tenants; work runs per tenant.</summary>
    private static IQueryable<SecuritySite> PlatformSites(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<SecurityModuleDbContext>().Sites
            .IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName])
            .AsNoTracking();

    [LoggerMessage(Level = LogLevel.Information, Message = "Security scheduler started: scans every {Hours} h for verified sites")]
    private static partial void LogStarted(ILogger logger, int hours);

    [LoggerMessage(Level = LogLevel.Error, Message = "Security scheduler tick failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Security job for agency {AgencyId} failed")]
    private static partial void LogJobFailed(ILogger logger, Exception exception, Guid agencyId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Ownership check for website {WebsiteId}: {Status}")]
    private static partial void LogVerification(ILogger logger, Guid websiteId, VerificationStatus status);
}
