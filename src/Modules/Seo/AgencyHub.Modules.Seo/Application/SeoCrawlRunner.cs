using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Seo.Domain;
using AgencyHub.Modules.Seo.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Seo.Application;

/// <summary>Runs one crawl for one site. Must be called inside the site's tenant scope.</summary>
internal sealed partial class SeoCrawlRunner
{
    private readonly SeoModuleDbContext _db;
    private readonly SeoCrawler _crawler;
    private readonly IFindingSink _findings;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<SeoOptions> _options;
    private readonly ILogger<SeoCrawlRunner> _logger;

    public SeoCrawlRunner(
        SeoModuleDbContext db, SeoCrawler crawler, IFindingSink findings, TimeProvider timeProvider, IOptions<SeoOptions> options, ILogger<SeoCrawlRunner> logger)
    {
        _db = db;
        _crawler = crawler;
        _findings = findings;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
    }

    public async Task RunAsync(Guid seoSiteId, CancellationToken cancellationToken)
    {
        var site = await _db.Sites.SingleOrDefaultAsync(s => s.Id == seoSiteId && s.IsEnabled, cancellationToken);
        if (site is null)
        {
            return;
        }

        var options = _options.Value;
        var crawl = new SeoCrawl(site.WebsiteId, _timeProvider.GetUtcNow());
        _db.Crawls.Add(crawl);
        await _db.SaveChangesAsync(cancellationToken);

        CrawlSummary summary;
        IReadOnlyList<PageFacts> pages;
        try
        {
            var result = await _crawler.CrawlAsync(new Uri(site.Url), cancellationToken);
            pages = result.Pages;
            summary = SeoRules.Evaluate(pages, result.Site);
        }
        catch (CrawlFailedException ex)
        {
            await FailAsync(site, crawl, ex.Message, cancellationToken);
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCrawlError(_logger, ex, site.WebsiteId);
            await FailAsync(site, crawl, "Tarama beklenmeyen bir hata nedeniyle tamamlanamadı.", cancellationToken);
            return;
        }

        var now = _timeProvider.GetUtcNow();
        var issueCountByUrl = summary.Issues
            .SelectMany(i => i.AffectedUrls)
            .GroupBy(u => u, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        foreach (var facts in pages)
        {
            var page = new SeoPage(crawl.Id, facts) { IssueCount = issueCountByUrl.GetValueOrDefault(facts.Url) };
            _db.Pages.Add(page);
        }

        foreach (var issue in summary.Issues)
        {
            _db.Issues.Add(new SeoIssue(crawl.Id, site.WebsiteId, issue));
        }

        crawl.Complete(summary, now);
        site.CrawlCompleted(crawl.Id, now, TimeSpan.FromHours(options.CrawlIntervalHours));
        await _db.SaveChangesAsync(cancellationToken);

        await _findings.SyncAsync(site.WebsiteId, FindingSources.Seo,
            summary.Issues.Where(i => i.Rule.Category == IssueCategory.Seo).Select(SeoRules.ToFinding).ToList(), cancellationToken);
        await _findings.SyncAsync(site.WebsiteId, FindingSources.Content,
            summary.Issues.Where(i => i.Rule.Category == IssueCategory.Content).Select(SeoRules.ToFinding).ToList(), cancellationToken);

        await PruneOldPagesAsync(site.WebsiteId, options.KeepPagesOfLastCrawls, cancellationToken);
        LogCrawlCompleted(_logger, site.WebsiteId, summary.PagesCrawled, summary.SeoScore, summary.ContentScore);
    }

    private async Task FailAsync(SeoSite site, SeoCrawl crawl, string reason, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        crawl.Fail(reason, now);
        site.CrawlFailed(now, TimeSpan.FromHours(_options.Value.RetryAfterFailureHours));
        await _db.SaveChangesAsync(cancellationToken);
        LogCrawlFailed(_logger, site.WebsiteId, reason);
    }

    private async Task PruneOldPagesAsync(Guid websiteId, int keep, CancellationToken cancellationToken)
    {
        var oldCrawlIds = await _db.Crawls
            .Where(c => c.WebsiteId == websiteId && c.Status == CrawlStatus.Completed)
            .OrderByDescending(c => c.StartedAtUtc)
            .Skip(Math.Max(keep, 1))
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);

        if (oldCrawlIds.Count > 0)
        {
            // Runs through the tenant query filter: only this agency's rows can match.
            await _db.Pages.Where(p => oldCrawlIds.Contains(p.CrawlId)).ExecuteDeleteAsync(cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "SEO crawl of website {WebsiteId} completed: {Pages} pages, SEO {SeoScore}, content {ContentScore}")]
    private static partial void LogCrawlCompleted(ILogger logger, Guid websiteId, int pages, int seoScore, int contentScore);

    [LoggerMessage(Level = LogLevel.Warning, Message = "SEO crawl of website {WebsiteId} failed: {Reason}")]
    private static partial void LogCrawlFailed(ILogger logger, Guid websiteId, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "SEO crawl of website {WebsiteId} threw an unexpected error")]
    private static partial void LogCrawlError(ILogger logger, Exception exception, Guid websiteId);
}
