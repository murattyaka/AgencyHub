using System.Security.Cryptography;
using System.Text;
using AgencyHub.Modules.Seo.Domain;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace AgencyHub.Modules.Seo.Application;

/// <summary>
/// Extracts SEO facts from an HTML document with AngleSharp. The parser never executes scripts or loads
/// sub-resources; it only builds a DOM from the bytes the crawler already downloaded.
/// </summary>
internal static class PageAnalyzer
{
    private static readonly HtmlParser Parser = new(new HtmlParserOptions { IsScripting = false });

    private static readonly string[] NonPageExtensions =
    [
        ".pdf", ".jpg", ".jpeg", ".png", ".gif", ".webp", ".svg", ".ico", ".zip", ".rar", ".7z", ".gz", ".mp3", ".mp4",
        ".avi", ".mov", ".webm", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".css", ".js", ".json", ".xml", ".txt",
        ".woff", ".woff2", ".ttf", ".eot", ".exe", ".dmg", ".apk",
    ];

    public static PageFacts Analyze(Uri url, byte[] html, int statusCode, int loadTimeMs, int depth, string? robotsHeader)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(html);

        using var stream = new MemoryStream(html, writable: false);
        using var document = Parser.ParseDocument(stream);

        var title = Clean(document.Title);
        var description = Clean(Meta(document, "description"));
        var robots = string.Join(',', Meta(document, "robots"), Meta(document, "googlebot"), robotsHeader);
        var isNoIndex = robots.Contains("noindex", StringComparison.OrdinalIgnoreCase)
            || robots.Contains("none", StringComparison.OrdinalIgnoreCase);

        var headings = document.QuerySelectorAll("h1, h2, h3, h4, h5, h6").ToList();
        var h1s = headings.Where(h => h.LocalName == "h1").Select(h => Clean(h.TextContent) ?? string.Empty).ToList();
        var levels = headings.Select(h => h.LocalName[1] - '0').ToList();

        var canonical = document.QuerySelectorAll("link[rel]")
            .FirstOrDefault(l => l.GetAttribute("rel")!.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains("canonical", StringComparer.OrdinalIgnoreCase))
            ?.GetAttribute("href");

        var images = document.QuerySelectorAll("img").ToList();
        var structured = document.QuerySelector("script[type='application/ld+json'], [itemscope]") is not null;
        var openGraph = document.QuerySelectorAll("meta[property]")
            .Any(m => m.GetAttribute("property")!.StartsWith("og:", StringComparison.OrdinalIgnoreCase));

        var links = new List<string>();
        foreach (var anchor in document.QuerySelectorAll("a[href]"))
        {
            if (NormalizeLink(url, anchor.GetAttribute("href")) is { } link && !links.Contains(link, StringComparer.Ordinal))
            {
                links.Add(link);
            }
        }

        var text = VisibleText(document);
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        return new PageFacts(
            url.AbsoluteUri,
            statusCode,
            loadTimeMs,
            depth,
            IsHtml: true,
            title,
            description,
            h1s,
            levels,
            Clean(canonical),
            isNoIndex,
            Clean(document.DocumentElement.GetAttribute("lang")),
            HasViewport: Meta(document, "viewport") is not null,
            openGraph,
            structured,
            images.Count,
            images.Count(i => !i.HasAttribute("alt")),
            words.Length,
            words.Length >= 30 ? Hash(string.Join(' ', words)) : null,
            links);
    }

    /// <summary>
    /// Resolves a link against its page and returns it only if it points to another page on the SAME host
    /// (fragment removed, http/https only, no obvious file downloads). Everything else is ignored.
    /// </summary>
    public static string? NormalizeLink(Uri page, string? href)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(page, href.Trim(), out var target))
        {
            return null;
        }

        if ((target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps)
            || !string.Equals(target.Host, page.Host, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(target.UserInfo))
        {
            return null;
        }

        var path = target.AbsolutePath;
        if (NonPageExtensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        return new UriBuilder(target) { Fragment = string.Empty }.Uri.AbsoluteUri;
    }

    private static string? Meta(IDocument document, string name) =>
        document.QuerySelectorAll("meta[name]")
            .FirstOrDefault(m => string.Equals(m.GetAttribute("name"), name, StringComparison.OrdinalIgnoreCase))
            ?.GetAttribute("content");

    private static string VisibleText(IDocument document)
    {
        if (document.Body is null)
        {
            return string.Empty;
        }

        foreach (var element in document.Body.QuerySelectorAll("script, style, noscript, template, svg").ToList())
        {
            element.Remove();
        }

        // Join text nodes with spaces: TextContent would glue adjacent blocks ("<h1>A</h1><p>B</p>" → "AB").
        return string.Join(' ', document.Body.GetDescendants().OfType<IText>().Select(t => t.Data));
    }

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToUpperInvariant())));
}
