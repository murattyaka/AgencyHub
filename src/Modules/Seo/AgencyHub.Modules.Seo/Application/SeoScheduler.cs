using System.Collections.Concurrent;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Seo.Domain;
using AgencyHub.Modules.Seo.Infrastructure;
using AgencyHub.Modules.Website.Contracts;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Seo.Application;

/// <summary>
/// Worker-only crawl scheduler (same model as the monitoring scheduler, ADR-022/026): synchronises crawl targets
/// with active websites per tenant, then runs due crawls with bounded parallelism, each in its own tenant scope.
/// A new website is crawled right away, afterwards weekly; editors can request an immediate crawl.
/// </summary>
internal sealed partial class SeoScheduler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<SeoOptions> _options;
    private readonly ILogger<SeoScheduler> _logger;
    private readonly ConcurrentDictionary<Guid, byte> _running = new();
    private DateTimeOffset _lastSync = DateTimeOffset.MinValue;

    public SeoScheduler(IServiceScopeFactory scopes, TimeProvider timeProvider, IOptions<SeoOptions> options, ILogger<SeoScheduler> logger)
    {
        _scopes = scopes;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RecoverInterruptedCrawlsAsync(stoppingToken);
        LogStarted(_logger, _options.Value.MaxConcurrentCrawls, _options.Value.MaxPagesPerCrawl);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.Value.TickSeconds), _timeProvider);
        var inFlight = new List<Task>();
        do
        {
            try
            {
                inFlight.RemoveAll(t => t.IsCompleted);
                await TickAsync(inFlight, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogTickFailed(_logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));

        await Task.WhenAll(inFlight);
    }

    /// <summary>Synchronises targets and starts due crawls without waiting for them (crawls take minutes).</summary>
    internal async Task TickAsync(List<Task> inFlight, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        if (now - _lastSync >= TimeSpan.FromSeconds(_options.Value.SyncSeconds))
        {
            await SynchronizeSitesAsync(now, cancellationToken);
            _lastSync = now;
        }

        var free = _options.Value.MaxConcurrentCrawls - inFlight.Count;
        if (free <= 0)
        {
            return;
        }

        List<(Guid Id, Guid AgencyId)> due;
        using (var scope = _scopes.CreateScope())
        {
            due = await PlatformSites(scope)
                .Where(s => s.IsEnabled && s.NextCrawlAtUtc <= now)
                .OrderBy(s => s.NextCrawlAtUtc)
                .Select(s => new ValueTuple<Guid, Guid>(s.Id, s.AgencyId))
                .Take(free + _running.Count)
                .ToListAsync(cancellationToken);
        }

        foreach (var item in due.Where(d => !_running.ContainsKey(d.Id)).Take(free))
        {
            _running.TryAdd(item.Id, 0);
            inFlight.Add(RunCrawlAsync(item.Id, item.AgencyId, cancellationToken));
        }
    }

    /// <summary>Runs synchronously for tests: synchronise, then crawl every due site one by one.</summary>
    internal async Task RunDueNowAsync(CancellationToken cancellationToken)
    {
        var inFlight = new List<Task>();
        _lastSync = DateTimeOffset.MinValue;
        await TickAsync(inFlight, cancellationToken);
        await Task.WhenAll(inFlight);
    }

    private async Task RunCrawlAsync(Guid seoSiteId, Guid agencyId, CancellationToken cancellationToken)
    {
        await Task.Yield();
        try
        {
            using var scope = _scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
            await scope.ServiceProvider.GetRequiredService<SeoCrawlRunner>().RunAsync(seoSiteId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCrawlFailed(_logger, ex, seoSiteId);
        }
        finally
        {
            _running.TryRemove(seoSiteId, out _);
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
            var db = scope.ServiceProvider.GetRequiredService<SeoModuleDbContext>();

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
                db.Sites.Add(new SeoSite(target.WebsiteId, target.Name, target.Url, now));
            }

            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>Crawls that were running when the Worker stopped can never finish: mark them failed.</summary>
    private async Task RecoverInterruptedCrawlsAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SeoModuleDbContext>();
        var now = _timeProvider.GetUtcNow();

        // SECURITY REVIEWED: platform-wide status repair; changes only Status/CompletedAt/FailureReason, never AgencyId.
        await db.Crawls
            .IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName])
            .Where(c => c.Status == CrawlStatus.Running)
            .ExecuteUpdateAsync(
                s => s.SetProperty(c => c.Status, CrawlStatus.Failed)
                    .SetProperty(c => c.CompletedAtUtc, now)
                    .SetProperty(c => c.FailureReason, "Tarama sırasında Worker yeniden başlatıldı."),
                cancellationToken);
    }

    /// <summary>SECURITY REVIEWED: platform scheduler reads only ids and timing data across tenants.</summary>
    private static IQueryable<SeoSite> PlatformSites(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<SeoModuleDbContext>().Sites
            .IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName])
            .AsNoTracking();

    [LoggerMessage(Level = LogLevel.Information, Message = "SEO scheduler started: max {MaxConcurrency} parallel crawls, {MaxPages} pages per crawl")]
    private static partial void LogStarted(ILogger logger, int maxConcurrency, int maxPages);

    [LoggerMessage(Level = LogLevel.Error, Message = "SEO scheduler tick failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "SEO crawl for site {SeoSiteId} failed")]
    private static partial void LogCrawlFailed(ILogger logger, Exception exception, Guid seoSiteId);
}
