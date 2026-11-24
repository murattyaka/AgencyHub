using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Monitoring.Domain;
using AgencyHub.Modules.Monitoring.Infrastructure;
using AgencyHub.Modules.Website.Contracts;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Monitoring.Application;

/// <summary>
/// Worker-only scheduler (ADR-022). Each tick it
///  1. synchronises monitored sites with the active websites (per agency, inside that agency's tenant scope),
///  2. runs due checks in parallel (bounded), each in its own scope with the site's tenant set,
///  3. hourly removes check results older than the retention period.
/// Assumes a single Worker instance; a distributed lock is needed before scaling out (technical debt).
/// </summary>
internal sealed partial class MonitoringScheduler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<MonitoringOptions> _options;
    private readonly ILogger<MonitoringScheduler> _logger;
    private DateTimeOffset _lastSync = DateTimeOffset.MinValue;
    private DateTimeOffset _lastCleanup = DateTimeOffset.MinValue;

    public MonitoringScheduler(IServiceScopeFactory scopes, TimeProvider timeProvider, IOptions<MonitoringOptions> options, ILogger<MonitoringScheduler> logger)
    {
        _scopes = scopes;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(_logger, _options.Value.TickSeconds, _options.Value.MaxConcurrentChecks);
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

    internal async Task TickAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var options = _options.Value;

        if (now - _lastSync >= TimeSpan.FromSeconds(options.SyncSeconds))
        {
            await SynchronizeSitesAsync(now, cancellationToken);
            _lastSync = now;
        }

        await RunDueChecksAsync(now, cancellationToken);

        if (now - _lastCleanup >= TimeSpan.FromHours(1))
        {
            await CleanupAsync(now, cancellationToken);
            _lastCleanup = now;
        }
    }

    private async Task SynchronizeSitesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        IReadOnlyList<MonitoringTarget> targets;
        List<(Guid AgencyId, Guid WebsiteId)> known;
        using (var scope = _scopes.CreateScope())
        {
            targets = await scope.ServiceProvider.GetRequiredService<IWebsiteMonitoringTargets>().ListActiveAsync(cancellationToken);
            known = await PlatformSites(scope).Select(s => new ValueTuple<Guid, Guid>(s.AgencyId, s.WebsiteId)).ToListAsync(cancellationToken);
        }

        var agencies = targets.Select(t => t.AgencyId).Concat(known.Select(k => k.AgencyId)).Distinct();
        foreach (var agencyId in agencies)
        {
            using var scope = _scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
            var db = scope.ServiceProvider.GetRequiredService<MonitoringModuleDbContext>();

            var agencyTargets = targets.Where(t => t.AgencyId == agencyId).ToDictionary(t => t.WebsiteId);
            var sites = await db.Sites.ToListAsync(cancellationToken);

            foreach (var site in sites)
            {
                if (agencyTargets.Remove(site.WebsiteId, out var target))
                {
                    site.UpdateTarget(target.Name, target.Url, target.Host);
                    site.Enable(now);
                }
                else
                {
                    site.Disable(); // website paused or deleted
                }
            }

            foreach (var target in agencyTargets.Values)
            {
                db.Sites.Add(new MonitoredSite(target.WebsiteId, target.Name, target.Url, target.Host, _options.Value.DefaultIntervalSeconds, now));
            }

            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task RunDueChecksAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<(Guid Id, Guid AgencyId)> due;
        using (var scope = _scopes.CreateScope())
        {
            due = await PlatformSites(scope)
                .Where(s => s.IsEnabled && s.NextCheckAtUtc <= now)
                .OrderBy(s => s.NextCheckAtUtc)
                .Take(_options.Value.BatchSize)
                .Select(s => new ValueTuple<Guid, Guid>(s.Id, s.AgencyId))
                .ToListAsync(cancellationToken);
        }

        await Parallel.ForEachAsync(
            due,
            new ParallelOptions { MaxDegreeOfParallelism = _options.Value.MaxConcurrentChecks, CancellationToken = cancellationToken },
            async (item, token) =>
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(item.AgencyId);
                    await scope.ServiceProvider.GetRequiredService<SiteCheckRunner>().RunAsync(item.Id, token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogCheckFailed(_logger, ex, item.Id);
                }
            });
    }

    private async Task CleanupAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MonitoringModuleDbContext>();
        var cutoff = now.AddDays(-_options.Value.RetentionDays);

        // SECURITY REVIEWED: platform-wide retention delete; only removes rows by age, never changes AgencyId.
        var removed = await db.Checks
            .IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName])
            .Where(c => c.CheckedAtUtc < cutoff)
            .ExecuteDeleteAsync(cancellationToken);

        if (removed > 0)
        {
            LogCleanup(_logger, removed);
        }
    }

    /// <summary>SECURITY REVIEWED: platform scheduler reads only ids and timing data across tenants.</summary>
    private static IQueryable<MonitoredSite> PlatformSites(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<MonitoringModuleDbContext>().Sites
            .IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName])
            .AsNoTracking();

    [LoggerMessage(Level = LogLevel.Information, Message = "Monitoring scheduler started: tick {TickSeconds}s, max {MaxConcurrency} parallel checks")]
    private static partial void LogStarted(ILogger logger, int tickSeconds, int maxConcurrency);

    [LoggerMessage(Level = LogLevel.Error, Message = "Monitoring scheduler tick failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Check for monitored site {MonitoredSiteId} failed")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception, Guid monitoredSiteId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Count} expired check results")]
    private static partial void LogCleanup(ILogger logger, int count);
}
