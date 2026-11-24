using System.Text;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Modules.Seo.Domain;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Seo.Application;

internal sealed class SeoOptions
{
    public const string SectionName = "Seo";

    public int TickSeconds { get; set; } = 30;

    public int SyncSeconds { get; set; } = 300;

    /// <summary>Automatic re-crawl interval (weekly by default).</summary>
    public int CrawlIntervalHours { get; set; } = 24 * 7;

    public int RetryAfterFailureHours { get; set; } = 6;

    public int MaxPagesPerCrawl { get; set; } = 50;

    public int MaxDepth { get; set; } = 3;

    public int MaxSitemapUrls { get; set; } = 500;

    public int MaxBodyBytes { get; set; } = 2 * 1024 * 1024;

    /// <summary>Politeness delay between two requests to the same site.</summary>
    public int RequestDelayMilliseconds { get; set; } = 300;

    public int MaxConcurrentCrawls { get; set; } = 2;

    /// <summary>Pages of only the last N crawls per site are kept (issues and summaries are kept longer).</summary>
    public int KeepPagesOfLastCrawls { get; set; } = 2;
}

internal sealed class CrawlFailedException : Exception
{
    public CrawlFailedException(string message)
        : base(message)
    {
    }
}

internal sealed record CrawlResult(IReadOnlyList<PageFacts> Pages, SiteFacts Site);

/// <summary>
/// Breadth-first crawler for one site. All requests go through <see cref="SafeHttpClient"/> (SSRF layer 2),
/// stay on the start page's host, respect robots.txt and are rate limited and bounded in pages, depth and bytes.
/// </summary>
internal sealed class SeoCrawler
{
    private const int MaxRobotsBytes = 512 * 1024;
    private const int MaxSitemapFiles = 4;

    private readonly SafeHttpClient _http;
    private readonly IOptions<SeoOptions> _options;
    private readonly TimeProvider _timeProvider;

    public SeoCrawler(SafeHttpClient http, IOptions<SeoOptions> options, TimeProvider timeProvider)
    {
        _http = http;
        _options = options;
        _timeProvider = timeProvider;
    }

    public async Task<CrawlResult> CrawlAsync(Uri start, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        var options = _options.Value;

        var home = await _http.GetDocumentAsync(start, options.MaxBodyBytes, cancellationToken);
        if (!home.Completed)
        {
            throw new CrawlFailedException($"Ana sayfaya ulaşılamadı ({home.Failure}): {home.FailureDetail}");
        }

        if (home.StatusCode is not (>= 200 and < 300) || home.Body is null || !IsHtml(home.ContentType))
        {
            throw new CrawlFailedException($"Ana sayfa HTML döndürmedi (HTTP {home.StatusCode}, {home.ContentType ?? "içerik türü yok"}).");
        }

        var origin = new Uri(home.FinalUri.GetLeftPart(UriPartial.Authority));
        var robots = await ReadRobotsAsync(origin, cancellationToken);
        var sitemap = await ReadSitemapsAsync(origin, robots.Txt, cancellationToken);

        var pages = new List<PageFacts>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<(string Url, int Depth)>();

        var homeFacts = PageAnalyzer.Analyze(home.FinalUri, home.Body, home.StatusCode.Value, (int)home.ElapsedMilliseconds, 0, Header(home, "X-Robots-Tag"));
        pages.Add(homeFacts);
        seen.Add(home.FinalUri.AbsoluteUri);
        seen.Add(start.AbsoluteUri);
        Enqueue(homeFacts.InternalLinks, 1);
        Enqueue(sitemap.Urls.Where(u => Uri.TryCreate(u, UriKind.Absolute, out var s) && SameHost(s, origin)), 1);

        while (queue.Count > 0 && pages.Count < options.MaxPagesPerCrawl)
        {
            var (url, depth) = queue.Dequeue();
            var uri = new Uri(url);
            if (!robots.Txt.IsAllowed(uri))
            {
                continue;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(options.RequestDelayMilliseconds), _timeProvider, cancellationToken);
            var response = await _http.GetDocumentAsync(uri, options.MaxBodyBytes, cancellationToken);

            if (!response.Completed || response.StatusCode is null or >= 400)
            {
                pages.Add(PageFacts.Failed(url, response.StatusCode, (int)response.ElapsedMilliseconds, depth));
                continue;
            }

            // Redirected to another host or to a page we already have: nothing new to analyse.
            if (!SameHost(response.FinalUri, origin) || (response.RedirectCount > 0 && !seen.Add(response.FinalUri.AbsoluteUri)))
            {
                continue;
            }

            if (response.Body is null || !IsHtml(response.ContentType))
            {
                continue; // non-HTML resource behind a page-like URL
            }

            var facts = PageAnalyzer.Analyze(response.FinalUri, response.Body, response.StatusCode.Value, (int)response.ElapsedMilliseconds, depth, Header(response, "X-Robots-Tag"));
            pages.Add(facts);
            if (depth < options.MaxDepth)
            {
                Enqueue(facts.InternalLinks, depth + 1);
            }
        }

        return new CrawlResult(pages, new SiteFacts(home.FinalUri.AbsoluteUri, robots.Found, sitemap.Found, sitemap.Urls.Count, origin.Scheme == Uri.UriSchemeHttps));

        void Enqueue(IEnumerable<string> urls, int depth)
        {
            foreach (var url in urls)
            {
                if (seen.Count < options.MaxPagesPerCrawl * 20 && seen.Add(url))
                {
                    queue.Enqueue((url, depth));
                }
            }
        }
    }

    private async Task<(bool Found, RobotsTxt Txt)> ReadRobotsAsync(Uri origin, CancellationToken cancellationToken)
    {
        var response = await _http.GetDocumentAsync(new Uri(origin, "/robots.txt"), MaxRobotsBytes, cancellationToken);
        if (!response.Completed || response.StatusCode is not (>= 200 and < 300) || response.Body is null
            || !string.Equals(response.ContentType, "text/plain", StringComparison.OrdinalIgnoreCase))
        {
            return (false, RobotsTxt.Empty);
        }

        return (true, RobotsTxt.Parse(Encoding.UTF8.GetString(response.Body)));
    }

    private async Task<(bool Found, IReadOnlyList<string> Urls)> ReadSitemapsAsync(Uri origin, RobotsTxt robots, CancellationToken cancellationToken)
    {
        var options = _options.Value;
        var pending = new Queue<Uri>();
        foreach (var location in robots.Sitemaps)
        {
            if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && SameHost(uri, origin))
            {
                pending.Enqueue(uri);
            }
        }

        if (pending.Count == 0)
        {
            pending.Enqueue(new Uri(origin, "/sitemap.xml"));
        }

        var found = false;
        var urls = new List<string>();
        var fetched = 0;
        while (pending.Count > 0 && fetched < MaxSitemapFiles && urls.Count < options.MaxSitemapUrls)
        {
            fetched++;
            var response = await _http.GetDocumentAsync(pending.Dequeue(), options.MaxBodyBytes, cancellationToken);
            if (!response.Completed || response.StatusCode is not (>= 200 and < 300) || response.Body is null
                || SitemapReader.TryRead(response.Body, options.MaxSitemapUrls) is not { } document)
            {
                continue;
            }

            found = true;
            foreach (var location in document.Locations)
            {
                if (!Uri.TryCreate(location, UriKind.Absolute, out var uri) || !SameHost(uri, origin))
                {
                    continue;
                }

                if (document.IsIndex)
                {
                    pending.Enqueue(uri);
                }
                else if (urls.Count < options.MaxSitemapUrls)
                {
                    urls.Add(new UriBuilder(uri) { Fragment = string.Empty }.Uri.AbsoluteUri);
                }
            }
        }

        return (found, urls);
    }

    private static bool SameHost(Uri uri, Uri origin) => string.Equals(uri.Host, origin.Host, StringComparison.OrdinalIgnoreCase);

    private static bool IsHtml(string? contentType) =>
        string.Equals(contentType, "text/html", StringComparison.OrdinalIgnoreCase)
        || string.Equals(contentType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase);

    private static string? Header(OutboundResponse response, string name) =>
        response.Headers.TryGetValue(name, out var value) ? value : null;
}
