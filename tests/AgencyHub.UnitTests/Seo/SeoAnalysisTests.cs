using System.Text;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Seo.Application;
using AgencyHub.Modules.Seo.Domain;

namespace AgencyHub.UnitTests.Seo;

public sealed class PageAnalyzerTests
{
    private static readonly Uri Page = new("https://www.ornek.com/blog/yazi");

    [Fact]
    public void Extracts_on_page_seo_facts()
    {
        const string Html = """
            <!doctype html>
            <html lang="tr">
            <head>
              <title>  Blog   yazısı  </title>
              <meta name="Description" content="Kısa açıklama">
              <meta name="viewport" content="width=device-width">
              <link rel="alternate canonical" href="https://www.ornek.com/blog/yazi">
              <meta property="og:title" content="Blog">
              <script type="application/ld+json">{"@type":"Article"}</script>
              <script>var gizli = "bu metin sayılmaz";</script>
            </head>
            <body>
              <h1>Ana başlık</h1><h2>Alt</h2><h4>Atlanan</h4><h1>İkinci</h1>
              <img src="a.png" alt="Logo"><img src="b.png" alt=""><img src="c.png">
              <p>bir iki üç dört beş</p>
              <style>.x{color:red}</style>
            </body>
            </html>
            """;

        var facts = PageAnalyzer.Analyze(Page, Encoding.UTF8.GetBytes(Html), 200, 150, 1, robotsHeader: null);

        Assert.Equal("Blog yazısı", facts.Title);
        Assert.Equal("Kısa açıklama", facts.MetaDescription);
        Assert.Equal(["Ana başlık", "İkinci"], facts.H1s);
        Assert.Equal([1, 2, 4, 1], facts.HeadingLevels);
        Assert.Equal("https://www.ornek.com/blog/yazi", facts.CanonicalUrl);
        Assert.Equal("tr", facts.Lang);
        Assert.True(facts.HasViewport);
        Assert.True(facts.HasOpenGraph);
        Assert.True(facts.HasStructuredData);
        Assert.False(facts.IsNoIndex);
        Assert.Equal(3, facts.ImageCount);
        Assert.Equal(1, facts.ImagesWithoutAlt); // alt="" is a valid decorative image
        Assert.Equal(10, facts.WordCount);       // headings + paragraph; script/style excluded
    }

    [Theory]
    [InlineData("""<meta name="robots" content="noindex, follow">""", null)]
    [InlineData("""<meta name="googlebot" content="NOINDEX">""", null)]
    [InlineData("", "noindex")]
    [InlineData("""<meta name="robots" content="none">""", null)]
    public void Detects_noindex_from_meta_tags_and_header(string head, string? header)
    {
        var html = $"<html><head>{head}</head><body></body></html>";

        var facts = PageAnalyzer.Analyze(Page, Encoding.UTF8.GetBytes(html), 200, 10, 0, header);

        Assert.True(facts.IsNoIndex);
    }

    [Fact]
    public void Collects_only_same_host_page_links()
    {
        const string Html = """
            <a href="/hakkinda">1</a>
            <a href="iletisim#form">2</a>
            <a href="https://www.ornek.com/hakkinda">duplicate</a>
            <a href="https://baska.com/">other host</a>
            <a href="https://ornek.com/">other subdomain</a>
            <a href="mailto:a@ornek.com">mail</a>
            <a href="javascript:alert(1)">js</a>
            <a href="/dosya.PDF">file</a>
            <a href="https://kullanici:parola@www.ornek.com/">userinfo</a>
            <a href="#yukari">fragment only</a>
            """;

        var facts = PageAnalyzer.Analyze(Page, Encoding.UTF8.GetBytes(Html), 200, 10, 0, null);

        Assert.Equal(
            ["https://www.ornek.com/hakkinda", "https://www.ornek.com/blog/iletisim", "https://www.ornek.com/blog/yazi"],
            facts.InternalLinks);
    }

    [Fact]
    public void Same_visible_text_gives_same_content_hash()
    {
        var words = string.Join(' ', Enumerable.Repeat("içerik", 40));
        var a = PageAnalyzer.Analyze(Page, Encoding.UTF8.GetBytes($"<p>{words}</p>"), 200, 1, 0, null);
        var b = PageAnalyzer.Analyze(Page, Encoding.UTF8.GetBytes($"<div>  {words}  </div><script>x</script>"), 200, 1, 0, null);
        var shortPage = PageAnalyzer.Analyze(Page, Encoding.UTF8.GetBytes("<p>kısa</p>"), 200, 1, 0, null);

        Assert.NotNull(a.ContentHash);
        Assert.Equal(a.ContentHash, b.ContentHash);
        Assert.Null(shortPage.ContentHash); // too short to call duplicate
    }
}

public sealed class RobotsTxtTests
{
    [Fact]
    public void Uses_the_wildcard_group_and_longest_match_wins()
    {
        var robots = RobotsTxt.Parse("""
            User-agent: googlebot
            Disallow: /

            User-agent: *
            Disallow: /admin
            Allow: /admin/public
            Disallow: /*.json$
            Sitemap: https://www.ornek.com/sitemap.xml
            """);

        Assert.True(robots.IsAllowed(new Uri("https://www.ornek.com/")));
        Assert.False(robots.IsAllowed(new Uri("https://www.ornek.com/admin/users")));
        Assert.True(robots.IsAllowed(new Uri("https://www.ornek.com/admin/public/x")));
        Assert.False(robots.IsAllowed(new Uri("https://www.ornek.com/data/a.json")));
        Assert.True(robots.IsAllowed(new Uri("https://www.ornek.com/data/a.json?v=1")));
        Assert.Equal(["https://www.ornek.com/sitemap.xml"], robots.Sitemaps);
    }

    [Fact]
    public void Prefers_the_group_for_our_product_token()
    {
        var robots = RobotsTxt.Parse("User-agent: *\nDisallow: /\n\nUser-agent: AgencyHub\nDisallow: /ozel\n");

        Assert.True(robots.IsAllowed(new Uri("https://a.com/sayfa")));
        Assert.False(robots.IsAllowed(new Uri("https://a.com/ozel/1")));
    }

    [Fact]
    public void Empty_or_garbage_file_allows_everything()
    {
        Assert.True(RobotsTxt.Parse("<html>not robots</html>").IsAllowed(new Uri("https://a.com/x")));
        Assert.True(RobotsTxt.Empty.IsAllowed(new Uri("https://a.com/x")));
    }
}

public sealed class SitemapReaderTests
{
    [Fact]
    public void Reads_urlset_and_sitemap_index()
    {
        var urlset = SitemapReader.TryRead(Encoding.UTF8.GetBytes("""
            <?xml version="1.0"?>
            <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
              <url><loc> https://a.com/1 </loc><lastmod>2026-01-01</lastmod></url>
              <url><loc>https://a.com/2</loc></url>
            </urlset>
            """), 100);
        var index = SitemapReader.TryRead(Encoding.UTF8.GetBytes("""
            <sitemapindex xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
              <sitemap><loc>https://a.com/s1.xml</loc></sitemap>
            </sitemapindex>
            """), 100);

        Assert.NotNull(urlset);
        Assert.False(urlset.IsIndex);
        Assert.Equal(["https://a.com/1", "https://a.com/2"], urlset.Locations);
        Assert.NotNull(index);
        Assert.True(index.IsIndex);
        Assert.Equal(["https://a.com/s1.xml"], index.Locations);
    }

    [Fact]
    public void Rejects_dtd_and_external_entities()
    {
        const string Xxe = """
            <?xml version="1.0"?>
            <!DOCTYPE urlset [<!ENTITY xxe SYSTEM "file:///c:/windows/win.ini">]>
            <urlset><url><loc>&xxe;</loc></url></urlset>
            """;

        Assert.Null(SitemapReader.TryRead(Encoding.UTF8.GetBytes(Xxe), 100));
    }

    [Fact]
    public void Rejects_non_sitemap_documents_and_respects_the_limit()
    {
        Assert.Null(SitemapReader.TryRead(Encoding.UTF8.GetBytes("<html><body>404</body></html>"), 100));
        Assert.Null(SitemapReader.TryRead(Encoding.UTF8.GetBytes("not xml"), 100));

        var many = "<urlset>" + string.Concat(Enumerable.Range(0, 50).Select(i => $"<url><loc>https://a.com/{i}</loc></url>")) + "</urlset>";
        Assert.Equal(10, SitemapReader.TryRead(Encoding.UTF8.GetBytes(many), 10)!.Locations.Count);
    }
}

public sealed class SeoRulesTests
{
    private static readonly SiteFacts HealthySite = new("https://a.com/", RobotsTxtFound: true, SitemapFound: true, SitemapUrlCount: 3, IsHttps: true);

    [Fact]
    public void Healthy_site_has_no_issues_and_full_scores()
    {
        var summary = SeoRules.Evaluate([Good("https://a.com/", 0), Good("https://a.com/b", 1)], HealthySite);

        Assert.Empty(summary.Issues);
        Assert.Equal(100, summary.SeoScore);
        Assert.Equal(100, summary.ContentScore);
    }

    [Fact]
    public void Detects_page_level_problems()
    {
        var pages = new[]
        {
            Good("https://a.com/", 0) with { IsNoIndex = true, HasStructuredData = false },
            Good("https://a.com/b", 1) with { Title = null, MetaDescription = "kısa", H1s = [], HeadingLevels = [2, 4] },
            Good("https://a.com/c", 1) with { Title = "Aynı başlık burada", H1s = ["a", "b"], CanonicalUrl = null, Lang = null, ImagesWithoutAlt = 2 },
            Good("https://a.com/d", 1) with { Title = "Aynı başlık burada", HasViewport = false, HasOpenGraph = false, WordCount = 120 },
            PageFacts.Failed("https://a.com/kirik", 404, 30, 2),
        };

        var keys = SeoRules.Evaluate(pages, HealthySite with { RobotsTxtFound = false, SitemapFound = false }).Issues.Select(i => i.Rule.Key).ToHashSet();

        Assert.Equal(
            new HashSet<string>
            {
                "seo.homepage-noindex", "seo.broken-links", "seo.title-missing", "seo.title-duplicate", "seo.meta-description-length",
                "seo.h1-missing", "seo.h1-multiple", "seo.heading-order", "seo.canonical-missing", "seo.lang-missing",
                "seo.viewport-missing", "seo.og-missing", "seo.schema-missing", "seo.image-alt", "seo.robots-missing",
                "seo.sitemap-missing", "content.thin",
            },
            keys);
    }

    [Fact]
    public void Noindex_pages_are_not_judged_for_on_page_rules()
    {
        var pages = new[] { Good("https://a.com/", 0), Good("https://a.com/taslak", 1) with { IsNoIndex = true, Title = null, WordCount = 5 } };

        Assert.Empty(SeoRules.Evaluate(pages, HealthySite).Issues);
    }

    [Fact]
    public void Detects_duplicate_content_by_hash()
    {
        var pages = new[] { Good("https://a.com/", 0), Good("https://a.com/x", 1) with { ContentHash = "SAME" }, Good("https://a.com/y", 1) with { ContentHash = "SAME" } };

        var issue = Assert.Single(SeoRules.Evaluate(pages, HealthySite).Issues);

        Assert.Equal("content.duplicate", issue.Rule.Key);
        Assert.Equal(2, issue.AffectedUrls.Count);
    }

    [Theory]
    [InlineData(FindingSeverity.Critical, 1, 1, 80)] // 100 - 20 × (0.5 + 0.5 × 1)
    [InlineData(FindingSeverity.High, 1, 4, 94)]     // 100 - 10 × (0.5 + 0.125) = 93.75
    [InlineData(FindingSeverity.Medium, 2, 4, 96)]   // 100 - 5 × 0.75 = 96.25
    [InlineData(FindingSeverity.Low, 0, 4, 99)]      // 100 - 2 × 0.5
    public void Score_follows_the_documented_formula(FindingSeverity severity, int affected, int total, int expected)
    {
        var rule = new SeoRule("x", IssueCategory.Seo, severity, "t", "r", "e");
        var issue = new DetectedIssue(rule, Enumerable.Range(0, affected).Select(i => $"u{i}").ToList(), total, "ev");

        Assert.Equal(expected, SeoRules.Score([issue], IssueCategory.Seo));
        Assert.Equal(100, SeoRules.Score([issue], IssueCategory.Content));
    }

    [Fact]
    public void Score_never_goes_below_zero()
    {
        var issues = Enumerable.Range(0, 10)
            .Select(i => new DetectedIssue(new SeoRule($"k{i}", IssueCategory.Seo, FindingSeverity.Critical, "t", "r", "e"), ["u"], 1, "e"));

        Assert.Equal(0, SeoRules.Score(issues, IssueCategory.Seo));
    }

    [Theory]
    [InlineData(new[] { 1, 2, 3, 2, 3 }, false)]
    [InlineData(new[] { 1, 3 }, true)]
    [InlineData(new[] { 2, 4 }, true)]
    [InlineData(new[] { 1, 2, 1, 2 }, false)]
    [InlineData(new int[0], false)]
    public void Heading_order(int[] levels, bool skips) => Assert.Equal(skips, SeoRules.SkipsHeadingLevel(levels));

    [Fact]
    public void Findings_carry_rule_texts_and_evidence()
    {
        var summary = SeoRules.Evaluate([Good("https://a.com/", 0) with { WordCount = 12 }], HealthySite);

        var finding = SeoRules.ToFinding(Assert.Single(summary.Issues));

        Assert.Equal("content.thin", finding.RuleKey);
        Assert.Contains("https://a.com/ (12)", finding.Evidence, StringComparison.Ordinal);
        Assert.Equal(SeoRules.ThinContent.Recommendation, finding.Recommendation);
    }

    [Fact]
    public void Rule_keys_are_unique() =>
        Assert.Equal(SeoRules.All.Count, SeoRules.All.Select(r => r.Key).Distinct(StringComparer.Ordinal).Count());

    private static PageFacts Good(string url, int depth) => new(
        url, 200, 100, depth, IsHtml: true,
        Title: "Uygun uzunlukta başlık " + url,
        MetaDescription: "Sayfayı yeterince ayrıntılı anlatan ve elli karakterden uzun açıklama: " + url,
        H1s: ["Başlık"], HeadingLevels: [1, 2, 3], CanonicalUrl: url, IsNoIndex: false, Lang: "tr", HasViewport: true,
        HasOpenGraph: true, HasStructuredData: true, ImageCount: 2, ImagesWithoutAlt: 0, WordCount: 600,
        ContentHash: "hash-" + url, InternalLinks: []);
}
