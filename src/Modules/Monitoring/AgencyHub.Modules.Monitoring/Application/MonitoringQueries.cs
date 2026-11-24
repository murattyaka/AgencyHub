using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Monitoring.Domain;
using AgencyHub.Modules.Monitoring.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Pagination;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Monitoring.Application;

internal sealed record MonitoringOverviewResponse(
    int MonitoredSites,
    int Up,
    int Down,
    int Unknown,
    double? Uptime30dPercent,
    int? AverageResponseMs24h,
    int OpenIncidents,
    int SslExpiringWithin30Days,
    int SslInvalid,
    DateTimeOffset? LastCheckedAtUtc);

internal sealed record OpenIncidentInfo(Guid Id, DateTimeOffset StartedAtUtc, string Cause, string Recommendation);

internal sealed record MonitoredSiteResponse(
    Guid WebsiteId,
    string Name,
    string Url,
    string Host,
    bool IsEnabled,
    SiteState State,
    DateTimeOffset? LastCheckedAtUtc,
    DateTimeOffset NextCheckAtUtc,
    int? LastHttpStatus,
    int? LastResponseTimeMs,
    CheckFailure LastFailure,
    double? Uptime24hPercent,
    double? Uptime30dPercent,
    DateTimeOffset? SslNotAfterUtc,
    int? SslDaysRemaining,
    bool? SslValid,
    string? SslIssuer,
    string? SslProtocol,
    OpenIncidentInfo? OpenIncident);

internal sealed record CheckPoint(DateTimeOffset At, int? ResponseTimeMs, double UpRatio, int Count);

internal sealed record IncidentResponse(
    Guid Id,
    Guid WebsiteId,
    string SiteName,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? ResolvedAtUtc,
    CheckFailure Failure,
    int? HttpStatus,
    string Cause,
    string Recommendation);

internal sealed record IncidentQuery(int? Page, int? PageSize, Guid? WebsiteId, bool? OnlyOpen);

/// <summary>Read side for the panel. Every query runs through the tenant filter.</summary>
internal sealed class MonitoringQueries
{
    private const int MaxHours = 24 * 30;

    private readonly MonitoringModuleDbContext _db;
    private readonly TimeProvider _timeProvider;

    public MonitoringQueries(MonitoringModuleDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    public async Task<MonitoringOverviewResponse> OverviewAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var sites = await _db.Sites.AsNoTracking().Where(s => s.IsEnabled).ToListAsync(cancellationToken);

        var since30 = now.AddDays(-30);
        var since24 = now.AddHours(-24);
        var recent = _db.Checks.AsNoTracking().Where(c => c.CheckedAtUtc >= since30);
        var total30 = await recent.CountAsync(cancellationToken);
        var up30 = await recent.CountAsync(c => c.IsUp, cancellationToken);
        var avg24 = await _db.Checks.AsNoTracking()
            .Where(c => c.CheckedAtUtc >= since24 && c.IsUp)
            .AverageAsync(c => (double?)c.ResponseTimeMs, cancellationToken);
        var openIncidents = await _db.Incidents.AsNoTracking().CountAsync(i => i.ResolvedAtUtc == null, cancellationToken);

        return new MonitoringOverviewResponse(
            sites.Count,
            sites.Count(s => s.State == SiteState.Up),
            sites.Count(s => s.State == SiteState.Down),
            sites.Count(s => s.State == SiteState.Unknown),
            total30 > 0 ? Math.Round(100.0 * up30 / total30, 2) : null,
            avg24 is null ? null : (int)Math.Round(avg24.Value),
            openIncidents,
            sites.Count(s => s.SslNotAfterUtc is { } end && end > now && end <= now.AddDays(30)),
            sites.Count(s => s.SslValid == false),
            sites.Max(s => s.LastCheckedAtUtc));
    }

    public async Task<IReadOnlyList<MonitoredSiteResponse>> SitesAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var sites = await _db.Sites.AsNoTracking().OrderBy(s => s.Name).ToListAsync(cancellationToken);
        var uptime = await UptimeBySiteAsync(now, cancellationToken);
        var openIds = sites.Where(s => s.OpenIncidentId.HasValue).Select(s => s.OpenIncidentId!.Value).ToList();
        var incidents = await _db.Incidents.AsNoTracking().Where(i => openIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, cancellationToken);

        return sites.Select(s =>
        {
            uptime.TryGetValue(s.Id, out var u);
            var incident = s.OpenIncidentId is { } id && incidents.TryGetValue(id, out var i)
                ? new OpenIncidentInfo(i.Id, i.StartedAtUtc, i.Cause, i.Recommendation)
                : null;
            return new MonitoredSiteResponse(
                s.WebsiteId, s.Name, s.Url, s.Host, s.IsEnabled, s.State, s.LastCheckedAtUtc, s.NextCheckAtUtc,
                s.LastHttpStatus, s.LastResponseTimeMs, s.LastFailure, u.Day, u.Month,
                s.SslNotAfterUtc, s.SslNotAfterUtc is { } end ? (int)Math.Floor((end - now).TotalDays) : null,
                s.SslValid, s.SslIssuer, s.SslProtocol, incident);
        }).ToList();
    }

    /// <summary>Response-time series for charts: raw points up to 48 h, hourly buckets beyond.</summary>
    public async Task<IReadOnlyList<CheckPoint>> ChecksAsync(Guid websiteId, int hours, CancellationToken cancellationToken)
    {
        hours = Math.Clamp(hours, 1, MaxHours);
        var site = await _db.Sites.AsNoTracking().SingleOrDefaultAsync(s => s.WebsiteId == websiteId, cancellationToken)
            ?? throw new NotFoundException("Website", websiteId);

        var since = _timeProvider.GetUtcNow().AddHours(-hours);
        var checks = await _db.Checks.AsNoTracking()
            .Where(c => c.MonitoredSiteId == site.Id && c.CheckedAtUtc >= since)
            .OrderBy(c => c.CheckedAtUtc)
            .Select(c => new { c.CheckedAtUtc, c.IsUp, c.ResponseTimeMs })
            .ToListAsync(cancellationToken);

        if (hours <= 48)
        {
            return checks.Select(c => new CheckPoint(c.CheckedAtUtc, c.IsUp ? c.ResponseTimeMs : null, c.IsUp ? 1 : 0, 1)).ToList();
        }

        return checks
            .GroupBy(c => new DateTimeOffset(c.CheckedAtUtc.Year, c.CheckedAtUtc.Month, c.CheckedAtUtc.Day, c.CheckedAtUtc.Hour, 0, 0, TimeSpan.Zero))
            .Select(g =>
            {
                var up = g.Where(c => c.IsUp).ToList();
                return new CheckPoint(
                    g.Key,
                    up.Count > 0 ? (int)Math.Round(up.Average(c => c.ResponseTimeMs)) : null,
                    Math.Round((double)up.Count / g.Count(), 4),
                    g.Count());
            })
            .ToList();
    }

    public async Task<PagedResult<IncidentResponse>> IncidentsAsync(IncidentQuery query, CancellationToken cancellationToken)
    {
        var incidents = _db.Incidents.AsNoTracking();
        if (query.WebsiteId is { } websiteId)
        {
            incidents = incidents.Where(i => i.WebsiteId == websiteId);
        }

        if (query.OnlyOpen == true)
        {
            incidents = incidents.Where(i => i.ResolvedAtUtc == null);
        }

        return await incidents
            .Join(_db.Sites.AsNoTracking(), i => i.MonitoredSiteId, s => s.Id, (i, s) => new { i, s.Name })
            .OrderByDescending(x => x.i.StartedAtUtc)
            .Select(x => new IncidentResponse(x.i.Id, x.i.WebsiteId, x.Name, x.i.StartedAtUtc, x.i.ResolvedAtUtc, x.i.Failure, x.i.HttpStatus, x.i.Cause, x.i.Recommendation))
            .ToPagedResultAsync(new PageRequest { Page = query.Page ?? 1, PageSize = query.PageSize ?? PageRequest.DefaultPageSize }, cancellationToken);
    }

    public async Task RequestCheckAsync(Guid websiteId, CancellationToken cancellationToken)
    {
        var site = await _db.Sites.SingleOrDefaultAsync(s => s.WebsiteId == websiteId && s.IsEnabled, cancellationToken)
            ?? throw new NotFoundException("Website", websiteId);
        site.RequestImmediateCheck(_timeProvider.GetUtcNow());
        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<Dictionary<Guid, (double? Day, double? Month)>> UptimeBySiteAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since30 = now.AddDays(-30);
        var since24 = now.AddHours(-24);
        var rows = await _db.Checks.AsNoTracking()
            .Where(c => c.CheckedAtUtc >= since30)
            .GroupBy(c => c.MonitoredSiteId)
            .Select(g => new
            {
                SiteId = g.Key,
                Total = g.Count(),
                Up = g.Count(c => c.IsUp),
                DayTotal = g.Count(c => c.CheckedAtUtc >= since24),
                DayUp = g.Count(c => c.CheckedAtUtc >= since24 && c.IsUp),
            })
            .ToListAsync(cancellationToken);

        static double? Percent(int up, int total) => total == 0 ? null : Math.Round(100.0 * up / total, 2);
        return rows.ToDictionary(r => r.SiteId, r => (Percent(r.DayUp, r.DayTotal), Percent(r.Up, r.Total)));
    }
}
