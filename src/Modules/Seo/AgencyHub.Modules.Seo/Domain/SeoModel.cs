using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Seo.Domain;

internal enum CrawlStatus
{
    Queued = 0,
    Running = 1,
    Completed = 2,
    Failed = 3,
}

internal enum IssueCategory
{
    Seo = 1,
    Content = 2,
}

/// <summary>SEO crawl schedule of one website. Copied fields (name, URL) are kept in sync by the scheduler.</summary>
internal sealed class SeoSite : Entity, ITenantOwned
{
    private SeoSite()
    {
    }

    public SeoSite(Guid websiteId, string name, string url, DateTimeOffset firstCrawlAt)
    {
        WebsiteId = websiteId;
        UpdateTarget(name, url);
        IsEnabled = true;
        NextCrawlAtUtc = firstCrawlAt;
    }

    public Guid AgencyId { get; private set; }

    public Guid WebsiteId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Url { get; private set; } = string.Empty;

    public bool IsEnabled { get; private set; }

    public DateTimeOffset NextCrawlAtUtc { get; private set; }

    public DateTimeOffset? LastCrawledAtUtc { get; private set; }

    public Guid? LastCrawlId { get; private set; }

    public void UpdateTarget(string name, string url)
    {
        Name = name;
        Url = url;
    }

    public void Enable() => IsEnabled = true;

    public void Disable() => IsEnabled = false;

    public void RequestImmediateCrawl(DateTimeOffset now) => NextCrawlAtUtc = now;

    /// <summary>A successful crawl becomes the site's current result.</summary>
    public void CrawlCompleted(Guid crawlId, DateTimeOffset now, TimeSpan interval)
    {
        LastCrawlId = crawlId;
        LastCrawledAtUtc = now;
        NextCrawlAtUtc = now + interval;
    }

    /// <summary>A failed crawl keeps the previous result and is retried sooner.</summary>
    public void CrawlFailed(DateTimeOffset now, TimeSpan retryAfter) => NextCrawlAtUtc = now + retryAfter;
}

/// <summary>One crawl run with its aggregated results.</summary>
internal sealed class SeoCrawl : Entity, ITenantOwned
{
    public const int ReasonMaxLength = 500;

    private SeoCrawl()
    {
    }

    public SeoCrawl(Guid websiteId, DateTimeOffset startedAt)
    {
        WebsiteId = websiteId;
        StartedAtUtc = startedAt;
        Status = CrawlStatus.Running;
    }

    public Guid AgencyId { get; private set; }

    public Guid WebsiteId { get; private set; }

    public CrawlStatus Status { get; private set; }

    public DateTimeOffset StartedAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    public int PagesCrawled { get; private set; }

    public int? SeoScore { get; private set; }

    public int? ContentScore { get; private set; }

    public int CriticalIssues { get; private set; }

    public int HighIssues { get; private set; }

    public int MediumIssues { get; private set; }

    public int LowIssues { get; private set; }

    public bool RobotsTxtFound { get; private set; }

    public bool SitemapFound { get; private set; }

    public int SitemapUrlCount { get; private set; }

    public string? FailureReason { get; private set; }

    public void Complete(CrawlSummary summary, DateTimeOffset now)
    {
        Status = CrawlStatus.Completed;
        CompletedAtUtc = now;
        PagesCrawled = summary.PagesCrawled;
        SeoScore = summary.SeoScore;
        ContentScore = summary.ContentScore;
        CriticalIssues = summary.Count(FindingSeverity.Critical);
        HighIssues = summary.Count(FindingSeverity.High);
        MediumIssues = summary.Count(FindingSeverity.Medium);
        LowIssues = summary.Count(FindingSeverity.Low);
        RobotsTxtFound = summary.RobotsTxtFound;
        SitemapFound = summary.SitemapFound;
        SitemapUrlCount = summary.SitemapUrlCount;
    }

    public void Fail(string reason, DateTimeOffset now)
    {
        Status = CrawlStatus.Failed;
        CompletedAtUtc = now;
        FailureReason = reason.Length <= ReasonMaxLength ? reason : reason[..ReasonMaxLength];
    }
}

/// <summary>Facts stored for one crawled page (the HTML itself is not stored).</summary>
internal sealed class SeoPage : Entity, ITenantOwned
{
    public const int UrlMaxLength = 2000;
    public const int TextMaxLength = 500;

    private SeoPage()
    {
    }

    public SeoPage(Guid crawlId, PageFacts facts)
    {
        CrawlId = crawlId;
        Url = Cut(facts.Url, UrlMaxLength)!;
        StatusCode = facts.StatusCode;
        LoadTimeMs = facts.LoadTimeMs;
        Depth = facts.Depth;
        Title = Cut(facts.Title, TextMaxLength);
        MetaDescription = Cut(facts.MetaDescription, TextMaxLength);
        H1 = Cut(facts.H1s.Count > 0 ? facts.H1s[0] : null, TextMaxLength);
        H1Count = facts.H1s.Count;
        WordCount = facts.WordCount;
        CanonicalUrl = Cut(facts.CanonicalUrl, UrlMaxLength);
        IsNoIndex = facts.IsNoIndex;
        ImageCount = facts.ImageCount;
        ImagesWithoutAlt = facts.ImagesWithoutAlt;
        InternalLinkCount = facts.InternalLinks.Count;
    }

    public Guid AgencyId { get; private set; }

    public Guid CrawlId { get; private set; }

    public string Url { get; private set; } = string.Empty;

    public int? StatusCode { get; private set; }

    public int LoadTimeMs { get; private set; }

    public int Depth { get; private set; }

    public string? Title { get; private set; }

    public string? MetaDescription { get; private set; }

    public string? H1 { get; private set; }

    public int H1Count { get; private set; }

    public int WordCount { get; private set; }

    public string? CanonicalUrl { get; private set; }

    public bool IsNoIndex { get; private set; }

    public int ImageCount { get; private set; }

    public int ImagesWithoutAlt { get; private set; }

    public int InternalLinkCount { get; private set; }

    public int IssueCount { get; set; }

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}

/// <summary>One rule violation in a crawl, aggregated over the affected pages.</summary>
internal sealed class SeoIssue : Entity, ITenantOwned
{
    public const int SampleMaxLength = 4000;

    private SeoIssue()
    {
    }

    public SeoIssue(Guid crawlId, Guid websiteId, DetectedIssue issue)
    {
        CrawlId = crawlId;
        WebsiteId = websiteId;
        RuleKey = issue.Rule.Key;
        Category = issue.Rule.Category;
        Severity = issue.Rule.Severity;
        Title = issue.Rule.Title;
        Recommendation = issue.Rule.Recommendation;
        AffectedPages = issue.AffectedUrls.Count;
        SampleUrls = string.Join('\n', issue.AffectedUrls.Take(10));
        if (SampleUrls.Length > SampleMaxLength)
        {
            SampleUrls = SampleUrls[..SampleMaxLength];
        }
    }

    public Guid AgencyId { get; private set; }

    public Guid CrawlId { get; private set; }

    public Guid WebsiteId { get; private set; }

    public string RuleKey { get; private set; } = string.Empty;

    public IssueCategory Category { get; private set; }

    public FindingSeverity Severity { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string Recommendation { get; private set; } = string.Empty;

    public int AffectedPages { get; private set; }

    public string SampleUrls { get; private set; } = string.Empty;
}

/// <summary>Everything the rules need to know about one fetched page.</summary>
internal sealed record PageFacts(
    string Url,
    int? StatusCode,
    int LoadTimeMs,
    int Depth,
    bool IsHtml,
    string? Title,
    string? MetaDescription,
    IReadOnlyList<string> H1s,
    IReadOnlyList<int> HeadingLevels,
    string? CanonicalUrl,
    bool IsNoIndex,
    string? Lang,
    bool HasViewport,
    bool HasOpenGraph,
    bool HasStructuredData,
    int ImageCount,
    int ImagesWithoutAlt,
    int WordCount,
    string? ContentHash,
    IReadOnlyList<string> InternalLinks)
{
    public bool IsOk => StatusCode is >= 200 and < 300;

    public bool IsIndexableHtml => IsOk && IsHtml && !IsNoIndex;

    public static PageFacts Failed(string url, int? statusCode, int loadTimeMs, int depth) =>
        new(url, statusCode, loadTimeMs, depth, false, null, null, [], [], null, false, null, false, false, false, 0, 0, 0, null, []);
}

/// <summary>Site-level facts collected outside individual pages.</summary>
internal sealed record SiteFacts(string HomeUrl, bool RobotsTxtFound, bool SitemapFound, int SitemapUrlCount, bool IsHttps);

internal sealed record SeoRule(string Key, IssueCategory Category, FindingSeverity Severity, string Title, string Recommendation, string Effort);

internal sealed record DetectedIssue(SeoRule Rule, IReadOnlyList<string> AffectedUrls, int TotalPages, string Evidence);

internal sealed record CrawlSummary(
    int PagesCrawled,
    int SeoScore,
    int ContentScore,
    IReadOnlyList<DetectedIssue> Issues,
    bool RobotsTxtFound,
    bool SitemapFound,
    int SitemapUrlCount)
{
    public int Count(FindingSeverity severity) => Issues.Count(i => i.Rule.Severity == severity);
}
