using System.Globalization;
using AgencyHub.Modules.Actions.Contracts;

namespace AgencyHub.Modules.Seo.Domain;

internal static class FindingSources
{
    public const string Seo = "seo";
    public const string Content = "content";
}

/// <summary>
/// Technical SEO and content rules (V2). Every rule has a stable key so repeated detections update the same action.
/// Scoring is deliberately simple and explainable (ADR-026):
/// score = 100 − Σ weight(severity) × (0.5 + 0.5 × share of affected pages), clamped to 0..100,
/// with weights Critical 20, High 10, Medium 5, Low 2. Site-wide issues count with share 1.
/// </summary>
internal static class SeoRules
{
    public const int TitleMin = 10;
    public const int TitleMax = 60;
    public const int DescriptionMin = 50;
    public const int DescriptionMax = 160;
    public const int ThinContentWords = 300;

    public static readonly SeoRule HomepageNoIndex = new("seo.homepage-noindex", IssueCategory.Seo, FindingSeverity.Critical,
        "Ana sayfa arama motorlarına kapalı (noindex)",
        "Ana sayfadaki <meta name=\"robots\" content=\"noindex\"> etiketini veya X-Robots-Tag başlığını kaldırın.", "15 dakika");

    public static readonly SeoRule BrokenLinks = new("seo.broken-links", IssueCategory.Seo, FindingSeverity.High,
        "Kırık iç bağlantılar",
        "Hata veren sayfaları düzeltin, 301 ile doğru adrese yönlendirin veya bu sayfalara verilen bağlantıları kaldırın.", "1–3 saat");

    public static readonly SeoRule TitleMissing = new("seo.title-missing", IssueCategory.Seo, FindingSeverity.High,
        "Title etiketi eksik",
        "Her sayfaya benzersiz, sayfa içeriğini anlatan bir <title> ekleyin.", "30 dakika");

    public static readonly SeoRule TitleLength = new("seo.title-length", IssueCategory.Seo, FindingSeverity.Low,
        "Title uzunluğu uygun değil",
        $"Title'ı {TitleMin}–{TitleMax} karakter aralığında tutun; önemli anahtar kelimeyi başa yazın.", "30 dakika");

    public static readonly SeoRule TitleDuplicate = new("seo.title-duplicate", IssueCategory.Seo, FindingSeverity.Medium,
        "Aynı title birden fazla sayfada kullanılıyor",
        "Her sayfa için farklı bir title yazın; arama motorları hangi sayfanın öne çıkacağına karar veremiyor.", "1 saat");

    public static readonly SeoRule DescriptionMissing = new("seo.meta-description-missing", IssueCategory.Seo, FindingSeverity.Medium,
        "Meta description eksik",
        $"Sayfayı özetleyen {DescriptionMin}–{DescriptionMax} karakterlik bir meta description ekleyin.", "30 dakika");

    public static readonly SeoRule DescriptionLength = new("seo.meta-description-length", IssueCategory.Seo, FindingSeverity.Low,
        "Meta description uzunluğu uygun değil",
        $"Meta description'ı {DescriptionMin}–{DescriptionMax} karakter aralığına getirin.", "30 dakika");

    public static readonly SeoRule DescriptionDuplicate = new("seo.meta-description-duplicate", IssueCategory.Seo, FindingSeverity.Low,
        "Aynı meta description birden fazla sayfada",
        "Her sayfa için içeriğe özgü bir meta description yazın.", "1 saat");

    public static readonly SeoRule H1Missing = new("seo.h1-missing", IssueCategory.Seo, FindingSeverity.Medium,
        "H1 başlığı eksik",
        "Her sayfada sayfanın konusunu anlatan tek bir <h1> kullanın.", "30 dakika");

    public static readonly SeoRule H1Multiple = new("seo.h1-multiple", IssueCategory.Seo, FindingSeverity.Low,
        "Birden fazla H1 başlığı",
        "Sayfada tek bir <h1> bırakın; diğer başlıkları <h2>/<h3> yapın.", "30 dakika");

    public static readonly SeoRule HeadingOrder = new("seo.heading-order", IssueCategory.Seo, FindingSeverity.Low,
        "Başlık hiyerarşisi atlanıyor",
        "Başlık seviyelerini sırayla kullanın (H1 → H2 → H3); seviye atlamayın.", "1 saat");

    public static readonly SeoRule CanonicalMissing = new("seo.canonical-missing", IssueCategory.Seo, FindingSeverity.Low,
        "Canonical etiketi eksik",
        "Her sayfaya kendi tercih edilen adresini gösteren <link rel=\"canonical\"> ekleyin.", "30 dakika");

    public static readonly SeoRule LangMissing = new("seo.lang-missing", IssueCategory.Seo, FindingSeverity.Low,
        "Sayfa dili belirtilmemiş",
        "<html lang=\"tr\"> gibi bir dil özniteliği ekleyin.", "15 dakika");

    public static readonly SeoRule ViewportMissing = new("seo.viewport-missing", IssueCategory.Seo, FindingSeverity.Medium,
        "Mobil viewport etiketi eksik",
        "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"> ekleyin; mobil sıralama bundan etkilenir.", "15 dakika");

    public static readonly SeoRule OpenGraphMissing = new("seo.og-missing", IssueCategory.Seo, FindingSeverity.Low,
        "Open Graph etiketleri eksik",
        "og:title, og:description ve og:image ekleyin; sosyal medyada paylaşım önizlemesi düzgün görünür.", "30 dakika");

    public static readonly SeoRule StructuredDataMissing = new("seo.schema-missing", IssueCategory.Seo, FindingSeverity.Low,
        "Yapılandırılmış veri (schema.org) yok",
        "Ana sayfaya en azından Organization/WebSite JSON-LD işaretlemesi ekleyin.", "1 saat");

    public static readonly SeoRule ImageAlt = new("seo.image-alt", IssueCategory.Seo, FindingSeverity.Medium,
        "Görsellerde alt metni eksik",
        "Görsellere içeriği anlatan alt metinleri ekleyin (dekoratif görseller için alt=\"\").", "1–2 saat");

    public static readonly SeoRule RobotsMissing = new("seo.robots-missing", IssueCategory.Seo, FindingSeverity.Low,
        "robots.txt bulunamadı",
        "Kök dizine bir robots.txt ekleyin ve sitemap adresini içinde belirtin.", "15 dakika");

    public static readonly SeoRule SitemapMissing = new("seo.sitemap-missing", IssueCategory.Seo, FindingSeverity.Medium,
        "XML sitemap bulunamadı",
        "Bir sitemap.xml oluşturun, robots.txt'de belirtin ve Google Search Console'a gönderin.", "30 dakika");

    public static readonly SeoRule ThinContent = new("content.thin", IssueCategory.Content, FindingSeverity.Medium,
        "Zayıf içerikli sayfalar",
        $"{ThinContentWords} kelimenin altındaki sayfaları ziyaretçinin sorusunu yanıtlayacak şekilde genişletin veya benzer sayfalarla birleştirin.", "2–4 saat");

    public static readonly SeoRule DuplicateContent = new("content.duplicate", IssueCategory.Content, FindingSeverity.Medium,
        "Birebir aynı içerikli sayfalar",
        "Kopya sayfaları birleştirin ya da canonical etiketiyle asıl sayfayı gösterin.", "1–2 saat");

    public static IReadOnlyList<SeoRule> All { get; } =
    [
        HomepageNoIndex, BrokenLinks, TitleMissing, TitleLength, TitleDuplicate, DescriptionMissing, DescriptionLength,
        DescriptionDuplicate, H1Missing, H1Multiple, HeadingOrder, CanonicalMissing, LangMissing, ViewportMissing,
        OpenGraphMissing, StructuredDataMissing, ImageAlt, RobotsMissing, SitemapMissing, ThinContent, DuplicateContent,
    ];

    public static CrawlSummary Evaluate(IReadOnlyList<PageFacts> pages, SiteFacts site)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(site);

        var issues = new List<DetectedIssue>();
        var html = pages.Where(p => p.IsOk && p.IsHtml).ToList();
        var indexable = html.Where(p => !p.IsNoIndex).ToList();
        var total = Math.Max(indexable.Count, 1);

        void Add(SeoRule rule, IEnumerable<PageFacts> affected, int totalPages, Func<IReadOnlyList<string>, string> evidence)
        {
            var urls = affected.Select(p => p.Url).Distinct(StringComparer.Ordinal).ToList();
            if (urls.Count > 0)
            {
                issues.Add(new DetectedIssue(rule, urls, totalPages, evidence(urls)));
            }
        }

        string Pages(IReadOnlyList<string> urls) =>
            string.Create(CultureInfo.InvariantCulture, $"{urls.Count} sayfa: {string.Join(", ", urls.Take(3))}{(urls.Count > 3 ? " …" : string.Empty)}");

        var home = html.FirstOrDefault(p => p.Depth == 0);
        if (home is { IsNoIndex: true })
        {
            Add(HomepageNoIndex, [home], 1, _ => $"{home.Url} noindex olarak işaretli.");
        }

        var broken = pages.Where(p => p.StatusCode is >= 400 || p.StatusCode is null).ToList();
        Add(BrokenLinks, broken, Math.Max(pages.Count, 1), urls => string.Create(CultureInfo.InvariantCulture,
            $"{urls.Count} iç bağlantı hata veriyor: {string.Join(", ", broken.Take(3).Select(p => $"{p.Url} ({(p.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "yanıt yok")})"))}"));

        Add(TitleMissing, indexable.Where(p => string.IsNullOrWhiteSpace(p.Title)), total, Pages);
        Add(TitleLength, indexable.Where(p => !string.IsNullOrWhiteSpace(p.Title) && (p.Title!.Length < TitleMin || p.Title.Length > TitleMax)), total, Pages);
        Add(TitleDuplicate, Duplicates(indexable, p => p.Title), total, Pages);

        Add(DescriptionMissing, indexable.Where(p => string.IsNullOrWhiteSpace(p.MetaDescription)), total, Pages);
        Add(DescriptionLength, indexable.Where(p => !string.IsNullOrWhiteSpace(p.MetaDescription)
            && (p.MetaDescription!.Length < DescriptionMin || p.MetaDescription.Length > DescriptionMax)), total, Pages);
        Add(DescriptionDuplicate, Duplicates(indexable, p => p.MetaDescription), total, Pages);

        Add(H1Missing, indexable.Where(p => p.H1s.Count == 0), total, Pages);
        Add(H1Multiple, indexable.Where(p => p.H1s.Count > 1), total, Pages);
        Add(HeadingOrder, indexable.Where(p => SkipsHeadingLevel(p.HeadingLevels)), total, Pages);
        Add(CanonicalMissing, indexable.Where(p => string.IsNullOrWhiteSpace(p.CanonicalUrl)), total, Pages);
        Add(LangMissing, indexable.Where(p => string.IsNullOrWhiteSpace(p.Lang)), total, Pages);
        Add(ViewportMissing, indexable.Where(p => !p.HasViewport), total, Pages);
        Add(OpenGraphMissing, indexable.Where(p => !p.HasOpenGraph), total, Pages);
        if (home is { HasStructuredData: false })
        {
            Add(StructuredDataMissing, [home], 1, _ => "Ana sayfada JSON-LD veya microdata bulunamadı.");
        }

        var withoutAlt = indexable.Where(p => p.ImagesWithoutAlt > 0).ToList();
        Add(ImageAlt, withoutAlt, total, urls => string.Create(CultureInfo.InvariantCulture,
            $"{withoutAlt.Sum(p => p.ImagesWithoutAlt)} görsel, {urls.Count} sayfada: {string.Join(", ", urls.Take(3))}"));

        if (!site.RobotsTxtFound)
        {
            issues.Add(new DetectedIssue(RobotsMissing, [site.HomeUrl], 1, "/robots.txt adresi 200 yanıtı vermedi."));
        }

        if (!site.SitemapFound)
        {
            issues.Add(new DetectedIssue(SitemapMissing, [site.HomeUrl], 1, "robots.txt'de ve /sitemap.xml adresinde geçerli bir sitemap bulunamadı."));
        }

        var thin = indexable.Where(p => p.WordCount < ThinContentWords).ToList();
        Add(ThinContent, thin, total, urls => string.Create(CultureInfo.InvariantCulture,
            $"{urls.Count} sayfa {ThinContentWords} kelimenin altında: {string.Join(", ", thin.Take(3).Select(p => $"{p.Url} ({p.WordCount})"))}"));
        Add(DuplicateContent, Duplicates(indexable, p => p.ContentHash), total, Pages);

        return new CrawlSummary(
            pages.Count,
            Score(issues, IssueCategory.Seo),
            Score(issues, IssueCategory.Content),
            issues.OrderBy(i => i.Rule.Severity).ThenByDescending(i => i.AffectedUrls.Count).ToList(),
            site.RobotsTxtFound,
            site.SitemapFound,
            site.SitemapUrlCount);
    }

    public static int Score(IEnumerable<DetectedIssue> issues, IssueCategory category)
    {
        var penalty = issues
            .Where(i => i.Rule.Category == category)
            .Sum(i => Weight(i.Rule.Severity) * (0.5 + (0.5 * Math.Min(1.0, (double)i.AffectedUrls.Count / Math.Max(i.TotalPages, 1)))));
        return (int)Math.Clamp(Math.Round(100 - penalty), 0, 100);
    }

    public static Finding ToFinding(DetectedIssue issue) =>
        new(issue.Rule.Key, issue.Rule.Severity, issue.Rule.Title, issue.Evidence, issue.Rule.Recommendation, issue.Rule.Effort);

    internal static bool SkipsHeadingLevel(IReadOnlyList<int> levels)
    {
        var previous = 0;
        foreach (var level in levels)
        {
            if (previous > 0 && level > previous + 1)
            {
                return true;
            }

            previous = level;
        }

        return false;
    }

    private static double Weight(FindingSeverity severity) => severity switch
    {
        FindingSeverity.Critical => 20,
        FindingSeverity.High => 10,
        FindingSeverity.Medium => 5,
        _ => 2,
    };

    private static IEnumerable<PageFacts> Duplicates(IEnumerable<PageFacts> pages, Func<PageFacts, string?> key) =>
        pages
            .Where(p => !string.IsNullOrWhiteSpace(key(p)))
            .GroupBy(p => key(p)!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g);
}
