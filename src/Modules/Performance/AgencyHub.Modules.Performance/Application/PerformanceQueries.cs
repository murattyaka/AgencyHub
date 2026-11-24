using System.Text.Json;
using AgencyHub.Modules.Performance.Domain;
using AgencyHub.Modules.Performance.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Performance.Application;

internal enum VitalRating
{
    Good = 1,
    NeedsImprovement = 2,
    Poor = 3,
}

internal sealed record VitalsSummary(int Good, int NeedsImprovement, int Poor);

internal sealed record PerformanceOverviewResponse(
    int Sites,
    int TestedSites,
    int? AverageMobileScore,
    int? AverageDesktopScore,
    VitalsSummary Lcp,
    VitalsSummary Cls,
    VitalsSummary Responsiveness,
    DateTimeOffset? LastRunAtUtc,
    bool UsesApiKey);

internal sealed record RunResponse(
    Guid Id,
    Strategy Strategy,
    RunStatus Status,
    DateTimeOffset RunAtUtc,
    int? Score,
    double? LcpMs,
    double? Cls,
    double? TbtMs,
    double? FcpMs,
    double? SpeedIndexMs,
    double? TtfbMs,
    double? FieldLcpMs,
    double? FieldInpMs,
    double? FieldCls,
    string? FieldCategory,
    IReadOnlyList<Opportunity> Opportunities,
    string? FailureReason);

internal sealed record PerformanceSiteResponse(
    Guid WebsiteId,
    string Name,
    string Url,
    bool IsEnabled,
    DateTimeOffset? LastRunAtUtc,
    DateTimeOffset NextRunAtUtc,
    RunResponse? Mobile,
    RunResponse? Desktop,
    string? LastFailure,
    DateTimeOffset? LastFailureAtUtc);

internal sealed record ScorePoint(DateTimeOffset At, Strategy Strategy, int Score, double? LcpMs, double? Cls, double? TbtMs);

/// <summary>Read side for the panel. Every query runs through the tenant filter.</summary>
internal sealed class PerformanceQueries
{
    private readonly PerformanceModuleDbContext _db;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<PerformanceOptions> _options;

    public PerformanceQueries(PerformanceModuleDbContext db, TimeProvider timeProvider, IOptions<PerformanceOptions> options)
    {
        _db = db;
        _timeProvider = timeProvider;
        _options = options;
    }

    public async Task<PerformanceOverviewResponse> OverviewAsync(CancellationToken cancellationToken)
    {
        var sites = await SitesAsync(cancellationToken);
        var active = sites.Where(s => s.IsEnabled).ToList();
        var mobile = active.Where(s => s.Mobile is not null).Select(s => s.Mobile!).ToList();
        var desktop = active.Where(s => s.Desktop is not null).Select(s => s.Desktop!).ToList();

        static int? Average(IEnumerable<int?> scores)
        {
            var list = scores.Where(s => s.HasValue).Select(s => s!.Value).ToList();
            return list.Count == 0 ? null : (int)Math.Round(list.Average());
        }

        return new PerformanceOverviewResponse(
            active.Count,
            active.Count(s => s.Mobile is not null || s.Desktop is not null),
            Average(mobile.Select(r => r.Score)),
            Average(desktop.Select(r => r.Score)),
            Summarize(mobile.Select(r => Rate(r.FieldLcpMs ?? r.LcpMs, PerformanceRules.LcpGood, PerformanceRules.LcpPoor))),
            Summarize(mobile.Select(r => Rate(r.FieldCls ?? r.Cls, PerformanceRules.ClsGood, PerformanceRules.ClsPoor))),
            Summarize(mobile.Select(r => r.FieldInpMs is { } inp
                ? Rate(inp, PerformanceRules.InpGood, PerformanceRules.InpPoor)
                : Rate(r.TbtMs, PerformanceRules.TbtGood, PerformanceRules.TbtPoor))),
            active.Max(s => s.LastRunAtUtc),
            !string.IsNullOrWhiteSpace(_options.Value.PageSpeedApiKey));
    }

    public async Task<IReadOnlyList<PerformanceSiteResponse>> SitesAsync(CancellationToken cancellationToken)
    {
        var sites = await _db.Sites.AsNoTracking().OrderBy(s => s.Name).ToListAsync(cancellationToken);

        var latestCompletedIds = await _db.Runs.AsNoTracking()
            .Where(r => r.Status == RunStatus.Completed)
            .GroupBy(r => new { r.WebsiteId, r.Strategy })
            .Select(g => g.OrderByDescending(r => r.RunAtUtc).Select(r => r.Id).First())
            .ToListAsync(cancellationToken);
        var completed = await _db.Runs.AsNoTracking()
            .Where(r => latestCompletedIds.Contains(r.Id))
            .ToDictionaryAsync(r => (r.WebsiteId, r.Strategy), cancellationToken);

        return sites.Select(s => new PerformanceSiteResponse(
            s.WebsiteId, s.Name, s.Url, s.IsEnabled, s.LastRunAtUtc, s.NextRunAtUtc,
            completed.TryGetValue((s.WebsiteId, Strategy.Mobile), out var m) ? ToResponse(m) : null,
            completed.TryGetValue((s.WebsiteId, Strategy.Desktop), out var d) ? ToResponse(d) : null,
            s.LastError,
            s.LastErrorAtUtc)).ToList();
    }

    public async Task<IReadOnlyList<ScorePoint>> HistoryAsync(Guid websiteId, int days, CancellationToken cancellationToken)
    {
        days = Math.Clamp(days, 1, 180);
        if (!await _db.Sites.AsNoTracking().AnyAsync(s => s.WebsiteId == websiteId, cancellationToken))
        {
            throw new NotFoundException("Website", websiteId);
        }

        var since = _timeProvider.GetUtcNow().AddDays(-days);
        return await _db.Runs.AsNoTracking()
            .Where(r => r.WebsiteId == websiteId && r.Status == RunStatus.Completed && r.RunAtUtc >= since)
            .OrderBy(r => r.RunAtUtc)
            .Select(r => new ScorePoint(r.RunAtUtc, r.Strategy, r.Score ?? 0, r.LcpMs, r.Cls, r.TbtMs))
            .ToListAsync(cancellationToken);
    }

    public async Task RequestRunAsync(Guid websiteId, CancellationToken cancellationToken)
    {
        var site = await _db.Sites.SingleOrDefaultAsync(s => s.WebsiteId == websiteId && s.IsEnabled, cancellationToken)
            ?? throw new NotFoundException("Website", websiteId);
        site.RequestImmediateRun(_timeProvider.GetUtcNow());
        await _db.SaveChangesAsync(cancellationToken);
    }

    internal static VitalRating? Rate(double? value, double good, double poor) => value switch
    {
        null => null,
        _ when value <= good => VitalRating.Good,
        _ when value <= poor => VitalRating.NeedsImprovement,
        _ => VitalRating.Poor,
    };

    private static VitalsSummary Summarize(IEnumerable<VitalRating?> ratings)
    {
        var list = ratings.Where(r => r.HasValue).Select(r => r!.Value).ToList();
        return new VitalsSummary(
            list.Count(r => r == VitalRating.Good),
            list.Count(r => r == VitalRating.NeedsImprovement),
            list.Count(r => r == VitalRating.Poor));
    }

    private static RunResponse ToResponse(PerformanceRun r) =>
        new(r.Id, r.Strategy, r.Status, r.RunAtUtc, r.Score, r.LcpMs, r.Cls, r.TbtMs, r.FcpMs, r.SpeedIndexMs, r.TtfbMs,
            r.FieldLcpMs, r.FieldInpMs, r.FieldCls, r.FieldCategory,
            string.IsNullOrEmpty(r.OpportunitiesJson) ? [] : JsonSerializer.Deserialize<List<Opportunity>>(r.OpportunitiesJson) ?? [],
            r.FailureReason);
}
