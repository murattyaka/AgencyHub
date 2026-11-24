using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Performance.Domain;
using AgencyHub.Modules.Performance.Infrastructure;
using AgencyHub.Modules.Website.Contracts;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Performance.Application;

/// <summary>
/// Worker-only scheduler for PageSpeed Insights tests (ADR-027). Runs one site at a time with a pause between
/// sites, and stops for <see cref="PerformanceOptions.QuotaBackoffMinutes"/> after a quota error.
/// </summary>
internal sealed partial class PerformanceScheduler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<PerformanceOptions> _options;
    private readonly ILogger<PerformanceScheduler> _logger;
    private DateTimeOffset _lastSync = DateTimeOffset.MinValue;
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

    public PerformanceScheduler(IServiceScopeFactory scopes, TimeProvider timeProvider, IOptions<PerformanceOptions> options, ILogger<PerformanceScheduler> logger)
    {
        _scopes = scopes;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(_logger, _options.Value.RunIntervalHours, string.IsNullOrWhiteSpace(_options.Value.PageSpeedApiKey) ? "keyless" : "API key");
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

        if (now < _pausedUntil)
        {
            return;
        }

        List<(Guid Id, Guid AgencyId)> due;
        using (var scope = _scopes.CreateScope())
        {
            due = await PlatformSites(scope)
                .Where(s => s.IsEnabled && s.NextRunAtUtc <= now)
                .OrderBy(s => s.NextRunAtUtc)
                .Take(5)
                .Select(s => new ValueTuple<Guid, Guid>(s.Id, s.AgencyId))
                .ToListAsync(cancellationToken);
        }

        for (var i = 0; i < due.Count; i++)
        {
            if (i > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(options.DelayBetweenSitesSeconds), _timeProvider, cancellationToken);
            }

            RunOutcome outcome;
            try
            {
                using var scope = _scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(due[i].AgencyId);
                outcome = await scope.ServiceProvider.GetRequiredService<PerformanceTestRunner>().RunAsync(due[i].Id, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogRunFailed(_logger, ex, due[i].Id);
                continue;
            }

            if (outcome == RunOutcome.QuotaExceeded)
            {
                _pausedUntil = _timeProvider.GetUtcNow().AddMinutes(options.QuotaBackoffMinutes);
                LogQuota(_logger, options.QuotaBackoffMinutes);
                return;
            }
        }
    }

    private async Task SynchronizeSitesAsync(DateTimeOffset now, CancellationToken cancellationToken)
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
            using var scope = _scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
            var db = scope.ServiceProvider.GetRequiredService<PerformanceModuleDbContext>();

            var agencyTargets = targets.Where(t => t.AgencyId == agencyId).ToDictionary(t => t.WebsiteId);
            foreach (var site in await db.Sites.ToListAsync(cancellationToken))
            {
                if (agencyTargets.Remove(site.WebsiteId, out var target))
                {
                    site.UpdateTarget(target.Name, target.Url);
                    site.Enable();
                }
                else
                {
                    site.Disable();
                }
            }

            foreach (var target in agencyTargets.Values)
            {
                db.Sites.Add(new PerformanceSite(target.WebsiteId, target.Name, target.Url, now));
            }

            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>SECURITY REVIEWED: platform scheduler reads only ids and timing data across tenants.</summary>
    private static IQueryable<PerformanceSite> PlatformSites(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<PerformanceModuleDbContext>().Sites
            .IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName])
            .AsNoTracking();

    [LoggerMessage(Level = LogLevel.Information, Message = "Performance scheduler started: every {Hours} h, PageSpeed Insights {Mode}")]
    private static partial void LogStarted(ILogger logger, int hours, string mode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Performance scheduler tick failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Performance test for site {PerformanceSiteId} failed")]
    private static partial void LogRunFailed(ILogger logger, Exception exception, Guid performanceSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "PageSpeed Insights quota exceeded; pausing performance tests for {Minutes} minutes")]
    private static partial void LogQuota(ILogger logger, int minutes);
}
