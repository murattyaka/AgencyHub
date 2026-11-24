using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Seo.Domain;
using AgencyHub.Modules.Seo.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Pagination;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Seo.Application;

internal sealed record SeoOverviewResponse(
    int Sites,
    int CrawledSites,
    int? AverageSeoScore,
    int? AverageContentScore,
    int PagesCrawled,
    int CriticalIssues,
    int HighIssues,
    int MediumIssues,
    int LowIssues,
    int ThinContentPages,
    int DuplicateContentPages,
    int CrawlsInProgress,
    DateTimeOffset? LastCrawledAtUtc);

internal sealed record CrawlInfo(
    Guid Id,
    CrawlStatus Status,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    int PagesCrawled,
    int? SeoScore,
    int? ContentScore,
    int CriticalIssues,
    int HighIssues,
    int MediumIssues,
    int LowIssues,
    bool RobotsTxtFound,
    bool SitemapFound,
    int SitemapUrlCount,
    string? FailureReason);

internal sealed record SeoSiteResponse(
    Guid WebsiteId,
    string Name,
    string Url,
    bool IsEnabled,
    DateTimeOffset? LastCrawledAtUtc,
    DateTimeOffset NextCrawlAtUtc,
    CrawlInfo? Current,
    CrawlInfo? Latest);

internal sealed record SeoIssueResponse(
    Guid Id,
    string RuleKey,
    IssueCategory Category,
    FindingSeverity Severity,
    string Title,
    string Recommendation,
    int AffectedPages,
    IReadOnlyList<string> SampleUrls);

internal sealed record SeoPageResponse(
    Guid Id,
    string Url,
    int? StatusCode,
    int LoadTimeMs,
    int Depth,
    string? Title,
    string? MetaDescription,
    string? H1,
    int H1Count,
    int WordCount,
    string? CanonicalUrl,
    bool IsNoIndex,
    int ImageCount,
    int ImagesWithoutAlt,
    int InternalLinkCount,
    int IssueCount);

internal sealed record SeoPageQuery(int? Page, int? PageSize, bool? OnlyWithIssues);

/// <summary>Read side for the panel. Every query runs through the tenant filter.</summary>
internal sealed class SeoQueries
{
    private readonly SeoModuleDbContext _db;
    private readonly TimeProvider _timeProvider;

    public SeoQueries(SeoModuleDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    public async Task<SeoOverviewResponse> OverviewAsync(CancellationToken cancellationToken)
    {
        var sites = await _db.Sites.AsNoTracking().Where(s => s.IsEnabled).ToListAsync(cancellationToken);
        var currentIds = sites.Where(s => s.LastCrawlId.HasValue).Select(s => s.LastCrawlId!.Value).ToList();
        var current = await _db.Crawls.AsNoTracking().Where(c => currentIds.Contains(c.Id)).ToListAsync(cancellationToken);
        var running = await _db.Crawls.AsNoTracking().CountAsync(c => c.Status == CrawlStatus.Running, cancellationToken);
        var content = await _db.Issues.AsNoTracking()
            .Where(i => currentIds.Contains(i.CrawlId) && i.Category == IssueCategory.Content)
            .Select(i => new { i.RuleKey, i.AffectedPages })
            .ToListAsync(cancellationToken);

        static int? Average(IEnumerable<int?> values)
        {
            var list = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
            return list.Count == 0 ? null : (int)Math.Round(list.Average());
        }

        return new SeoOverviewResponse(
            sites.Count,
            current.Count,
            Average(current.Select(c => c.SeoScore)),
            Average(current.Select(c => c.ContentScore)),
            current.Sum(c => c.PagesCrawled),
            current.Sum(c => c.CriticalIssues),
            current.Sum(c => c.HighIssues),
            current.Sum(c => c.MediumIssues),
            current.Sum(c => c.LowIssues),
            content.Where(i => i.RuleKey == SeoRules.ThinContent.Key).Sum(i => i.AffectedPages),
            content.Where(i => i.RuleKey == SeoRules.DuplicateContent.Key).Sum(i => i.AffectedPages),
            running,
            sites.Max(s => s.LastCrawledAtUtc));
    }

    public async Task<IReadOnlyList<SeoSiteResponse>> SitesAsync(CancellationToken cancellationToken)
    {
        var sites = await _db.Sites.AsNoTracking().OrderBy(s => s.Name).ToListAsync(cancellationToken);
        var currentIds = sites.Where(s => s.LastCrawlId.HasValue).Select(s => s.LastCrawlId!.Value).ToList();
        var current = await _db.Crawls.AsNoTracking().Where(c => currentIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken);

        var latestIds = await _db.Crawls.AsNoTracking()
            .GroupBy(c => c.WebsiteId)
            .Select(g => g.OrderByDescending(c => c.StartedAtUtc).Select(c => c.Id).First())
            .ToListAsync(cancellationToken);
        var latest = await _db.Crawls.AsNoTracking().Where(c => latestIds.Contains(c.Id)).ToDictionaryAsync(c => c.WebsiteId, cancellationToken);

        return sites.Select(s => new SeoSiteResponse(
            s.WebsiteId, s.Name, s.Url, s.IsEnabled, s.LastCrawledAtUtc, s.NextCrawlAtUtc,
            s.LastCrawlId is { } id && current.TryGetValue(id, out var c) ? Info(c) : null,
            latest.TryGetValue(s.WebsiteId, out var l) ? Info(l) : null)).ToList();
    }

    public async Task<IReadOnlyList<SeoIssueResponse>> IssuesAsync(Guid websiteId, IssueCategory? category, CancellationToken cancellationToken)
    {
        var crawlId = await CurrentCrawlIdAsync(websiteId, cancellationToken);
        if (crawlId is null)
        {
            return [];
        }

        var issues = _db.Issues.AsNoTracking().Where(i => i.CrawlId == crawlId);
        if (category is { } c)
        {
            issues = issues.Where(i => i.Category == c);
        }

        var rows = await issues.ToListAsync(cancellationToken);
        return rows
            .OrderBy(i => i.Severity)
            .ThenByDescending(i => i.AffectedPages)
            .Select(i => new SeoIssueResponse(i.Id, i.RuleKey, i.Category, i.Severity, i.Title, i.Recommendation, i.AffectedPages,
                i.SampleUrls.Split('\n', StringSplitOptions.RemoveEmptyEntries)))
            .ToList();
    }

    public async Task<PagedResult<SeoPageResponse>> PagesAsync(Guid websiteId, SeoPageQuery query, CancellationToken cancellationToken)
    {
        var request = new PageRequest { Page = query.Page ?? 1, PageSize = query.PageSize ?? PageRequest.DefaultPageSize };
        var crawlId = await CurrentCrawlIdAsync(websiteId, cancellationToken);
        if (crawlId is null)
        {
            return new PagedResult<SeoPageResponse>([], request.Page, request.PageSize, 0);
        }

        var pages = _db.Pages.AsNoTracking().Where(p => p.CrawlId == crawlId);
        if (query.OnlyWithIssues == true)
        {
            pages = pages.Where(p => p.IssueCount > 0);
        }

        return await pages
            .OrderByDescending(p => p.IssueCount)
            .ThenBy(p => p.Depth)
            .ThenBy(p => p.Url)
            .Select(p => new SeoPageResponse(p.Id, p.Url, p.StatusCode, p.LoadTimeMs, p.Depth, p.Title, p.MetaDescription, p.H1, p.H1Count,
                p.WordCount, p.CanonicalUrl, p.IsNoIndex, p.ImageCount, p.ImagesWithoutAlt, p.InternalLinkCount, p.IssueCount))
            .ToPagedResultAsync(request, cancellationToken);
    }

    public async Task RequestCrawlAsync(Guid websiteId, CancellationToken cancellationToken)
    {
        var site = await _db.Sites.SingleOrDefaultAsync(s => s.WebsiteId == websiteId && s.IsEnabled, cancellationToken)
            ?? throw new NotFoundException("Website", websiteId);
        site.RequestImmediateCrawl(_timeProvider.GetUtcNow());
        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<Guid?> CurrentCrawlIdAsync(Guid websiteId, CancellationToken cancellationToken)
    {
        var site = await _db.Sites.AsNoTracking().SingleOrDefaultAsync(s => s.WebsiteId == websiteId, cancellationToken)
            ?? throw new NotFoundException("Website", websiteId);
        return site.LastCrawlId;
    }

    private static CrawlInfo Info(SeoCrawl c) =>
        new(c.Id, c.Status, c.StartedAtUtc, c.CompletedAtUtc, c.PagesCrawled, c.SeoScore, c.ContentScore,
            c.CriticalIssues, c.HighIssues, c.MediumIssues, c.LowIssues, c.RobotsTxtFound, c.SitemapFound, c.SitemapUrlCount, c.FailureReason);
}
