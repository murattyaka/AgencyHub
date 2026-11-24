using System.Globalization;
using System.Text.RegularExpressions;
using AgencyHub.Modules.Actions.Contracts;

namespace AgencyHub.Modules.Security.Domain;

/// <summary>Response of one probe request: status and the first few KB of the body (any content type).</summary>
internal sealed record ProbeResult(string Path, int? StatusCode, string Body, string? ContentType);

/// <summary>A safe, read-only GET that looks for one specific exposure. Matching is by content signature, never by
/// status code alone, so "soft 404" pages (200 + HTML for every path) do not produce false positives.</summary>
internal sealed record ProbeDefinition(string Path, string RuleKey);

/// <summary>Everything a scan observed. Built by the scanner, evaluated by <see cref="SecurityRules"/>.</summary>
internal sealed record ScanObservations(
    IReadOnlyDictionary<string, string> HomeHeaders,
    string HomeHtml,
    IReadOnlyList<ProbeResult> Probes,
    string? LatestWordPressVersion,
    DateOnly Today);

internal sealed record CmsInfo(string Name, string? Version);

/// <summary>
/// Rules of the active security scan (V3). Every probe is a single GET of a well-known path: no parameters,
/// no payloads, no form posts, no brute force. See SECURITY_CHECKLIST "Aktif güvenlik taraması".
/// </summary>
internal static partial class SecurityRules
{
    public const string Source = "security";

    /// <summary>Fixed probe list (about 20 requests per scan).</summary>
    public static readonly IReadOnlyList<ProbeDefinition> Probes =
    [
        new("/.git/HEAD", "security.git-exposed"),
        new("/.git/config", "security.git-exposed"),
        new("/.env", "security.env-exposed"),
        new("/.env.backup", "security.env-exposed"),
        new("/wp-config.php.bak", "security.config-backup"),
        new("/wp-config.php~", "security.config-backup"),
        new("/wp-config.php.save", "security.config-backup"),
        new("/config.php.bak", "security.config-backup"),
        new("/.htpasswd", "security.htpasswd"),
        new("/.DS_Store", "security.ds-store"),
        new("/phpinfo.php", "security.phpinfo"),
        new("/info.php", "security.phpinfo"),
        new("/server-status", "security.server-status"),
        new("/debug.log", "security.debug-log"),
        new("/wp-content/debug.log", "security.debug-log"),
        new("/uploads/", "security.directory-listing"),
        new("/wp-content/uploads/", "security.directory-listing"),
        new("/images/", "security.directory-listing"),
        new("/backup/", "security.directory-listing"),
    ];

    /// <summary>Only requested when WordPress was detected on the home page.</summary>
    public static readonly IReadOnlyList<ProbeDefinition> WordPressProbes =
    [
        new("/wp-json/wp/v2/users", "security.wp-user-enum"),
        new("/xmlrpc.php", "security.xmlrpc"),
    ];

    /// <summary>End of security support per PHP branch (php.net/supported-versions). Update yearly.</summary>
    private static readonly Dictionary<string, DateOnly> PhpEndOfLife = new(StringComparer.Ordinal)
    {
        ["5.6"] = new(2018, 12, 31),
        ["7.0"] = new(2019, 1, 10),
        ["7.1"] = new(2019, 12, 1),
        ["7.2"] = new(2020, 11, 30),
        ["7.3"] = new(2021, 12, 6),
        ["7.4"] = new(2022, 11, 28),
        ["8.0"] = new(2023, 11, 26),
        ["8.1"] = new(2025, 12, 31),
        ["8.2"] = new(2026, 12, 31),
        ["8.3"] = new(2027, 12, 31),
        ["8.4"] = new(2028, 12, 31),
    };

    public static IReadOnlyList<Finding> Evaluate(ScanObservations o)
    {
        var findings = new Dictionary<string, Finding>(StringComparer.Ordinal);
        void Add(Finding f) => findings.TryAdd(f.RuleKey, f);

        foreach (var probe in o.Probes.Where(p => p.StatusCode == 200))
        {
            var finding = EvaluateProbe(probe);
            if (finding is not null)
            {
                Add(finding);
            }
        }

        EvaluateHeaders(o, Add);

        var cms = DetectCms(o.HomeHtml, o.HomeHeaders);
        if (cms is { Name: "WordPress" })
        {
            if (cms.Version is not null)
            {
                Add(new Finding("security.cms-version", FindingSeverity.Low, "WordPress sürümü herkese açık",
                    $"Ana sayfa WordPress {cms.Version} sürümünü ilan ediyor (meta generator).",
                    "Sürüm bilgisini gizleyin (generator etiketini kaldıran bir güvenlik eklentisi veya remove_action('wp_head','wp_generator')).",
                    "15 dk"));

                if (o.LatestWordPressVersion is { } latest && IsOlder(cms.Version, latest))
                {
                    Add(new Finding("security.wordpress-outdated", FindingSeverity.High, "WordPress güncel değil",
                        $"Kurulu sürüm {cms.Version}, güncel sürüm {latest}. Eski sürümlerin bilinen güvenlik açıkları vardır.",
                        "Yedek aldıktan sonra WordPress çekirdeğini, eklentileri ve temayı güncelleyin; otomatik küçük sürüm güncellemelerini açık tutun.",
                        "1-2 saat"));
                }
            }
        }

        return [.. findings.Values];
    }

    public static Finding? EvaluateProbe(ProbeResult probe)
    {
        var body = probe.Body;
        var looksHtml = body.Contains("<html", StringComparison.OrdinalIgnoreCase) || body.Contains("<!doctype", StringComparison.OrdinalIgnoreCase);

        switch (probe.Path)
        {
            case "/.git/HEAD" when body.StartsWith("ref: refs/", StringComparison.Ordinal) || GitObjectId().IsMatch(body.Trim()):
            case "/.git/config" when body.Contains("[core]", StringComparison.Ordinal) && !looksHtml:
                return new Finding("security.git-exposed", FindingSeverity.Critical, "Git deposu herkese açık",
                    $"{probe.Path} indirilebiliyor. Saldırgan kaynak kodun tamamını, geçmişini ve içine gömülü parolaları indirebilir.",
                    "Web sunucusunda .git klasörüne erişimi engelleyin (ör. nginx: location ~ /\\.git { deny all; }) veya klasörü yayın dizininden kaldırın; depoda parola varsa değiştirin.",
                    "1 saat");

            case "/.env" or "/.env.backup" when !looksHtml && EnvLine().IsMatch(body):
                return new Finding("security.env-exposed", FindingSeverity.Critical, "Ortam dosyası (.env) herkese açık",
                    $"{probe.Path} indirilebiliyor ve anahtar=değer satırları içeriyor (veritabanı parolası, API anahtarları olabilir).",
                    "Dosyayı yayın dizininden çıkarın veya erişimi engelleyin, içindeki TÜM parola ve anahtarları değiştirin.",
                    "1-2 saat");

            case "/wp-config.php.bak" or "/wp-config.php~" or "/wp-config.php.save" or "/config.php.bak"
                when !looksHtml && (body.Contains("DB_PASSWORD", StringComparison.Ordinal) || body.Contains("$db_pass", StringComparison.OrdinalIgnoreCase))
                    && (body.Contains("define(", StringComparison.Ordinal) || body.Contains("<?php", StringComparison.Ordinal)):
                return new Finding("security.config-backup", FindingSeverity.Critical, "Yapılandırma yedeği herkese açık",
                    $"{probe.Path} düz metin olarak indirilebiliyor ve veritabanı bilgilerini içeriyor.",
                    "Yedek dosyayı sunucudan silin ve veritabanı parolasını değiştirin.",
                    "30 dk");

            case "/.htpasswd" when HtpasswdLine().IsMatch(body):
                return new Finding("security.htpasswd", FindingSeverity.Critical, ".htpasswd dosyası herkese açık",
                    "Parola özetleri indirilebiliyor; zayıf parolalar çevrimdışı kırılabilir.",
                    "Dosyayı yayın dizininin dışına taşıyın ve parolaları değiştirin.",
                    "30 dk");

            case "/.DS_Store" when body.Length >= 8 && body.AsSpan(4, 4).SequenceEqual("Bud1"):
                return new Finding("security.ds-store", FindingSeverity.Medium, ".DS_Store dosyası herkese açık",
                    "macOS klasör meta verisi, sunucudaki dosya ve klasör adlarını ifşa ediyor.",
                    ".DS_Store dosyalarını silin ve yayına alma sürecinden hariç tutun.",
                    "15 dk");

            case "/phpinfo.php" or "/info.php" when body.Contains("phpinfo()", StringComparison.Ordinal) && body.Contains("PHP Version", StringComparison.Ordinal):
                return new Finding("security.phpinfo", FindingSeverity.High, "phpinfo() sayfası herkese açık",
                    $"{probe.Path} sunucu yapılandırmasını, modülleri ve ortam değişkenlerini gösteriyor.",
                    "Test dosyasını sunucudan silin.",
                    "5 dk");

            case "/server-status" when body.Contains("Apache Server Status", StringComparison.Ordinal):
                return new Finding("security.server-status", FindingSeverity.Medium, "Apache server-status herkese açık",
                    "Anlık istekler, istemci IP adresleri ve iç URL'ler görülebiliyor.",
                    "mod_status erişimini yalnızca yerel ağ veya yönetici IP'leri ile sınırlayın.",
                    "30 dk");

            case "/debug.log" or "/wp-content/debug.log" when DebugLogLine().IsMatch(body):
                return new Finding("security.debug-log", FindingSeverity.Medium, "Hata günlüğü herkese açık",
                    $"{probe.Path} PHP hata kayıtlarını (dosya yolları, sorgular) gösteriyor.",
                    "Günlük dosyasını silin, WP_DEBUG_LOG'u kapatın veya günlüğü yayın dizini dışına yazdırın.",
                    "15 dk");

            case "/uploads/" or "/wp-content/uploads/" or "/images/" or "/backup/" when IsDirectoryListing(body):
                return new Finding("security.directory-listing", FindingSeverity.Medium, "Dizin listeleme açık",
                    $"{probe.Path} klasörünün içeriği listelenebiliyor; yüklenen veya yedek dosyalar keşfedilebilir.",
                    "Sunucuda dizin listelemeyi kapatın (Apache: Options -Indexes, nginx: autoindex off, IIS: directoryBrowse enabled=false).",
                    "15 dk");

            case "/wp-json/wp/v2/users" when body.TrimStart().StartsWith('[') && body.Contains("\"slug\"", StringComparison.Ordinal):
                return new Finding("security.wp-user-enum", FindingSeverity.Medium, "WordPress kullanıcı adları listelenebiliyor",
                    "REST API (/wp-json/wp/v2/users) kullanıcı adlarını herkese gösteriyor; parola deneme saldırılarını kolaylaştırır.",
                    "users uç noktasını anonim isteklere kapatın (güvenlik eklentisi veya rest_endpoints filtresi).",
                    "30 dk");

            case "/xmlrpc.php" when body.Contains("XML-RPC server accepts POST requests only", StringComparison.Ordinal):
                return new Finding("security.xmlrpc", FindingSeverity.Low, "XML-RPC açık",
                    "xmlrpc.php etkin; toplu parola denemeleri ve pingback kötüye kullanımı için kullanılabilir.",
                    "Jetpack vb. ihtiyaç yoksa XML-RPC'yi kapatın veya erişimi sınırlayın.",
                    "15 dk");
        }

        return null;
    }

    private static void EvaluateHeaders(ScanObservations o, Action<Finding> add)
    {
        if (o.HomeHeaders.TryGetValue("Server", out var server) && VersionNumber().IsMatch(server))
        {
            add(new Finding("security.server-version", FindingSeverity.Low, "Sunucu yazılım sürümü ifşa ediliyor",
                $"Server başlığı: \"{server}\". Saldırganlar sürüme özel açıkları hedefleyebilir.",
                "Sürüm bilgisini gizleyin (Apache: ServerTokens Prod, nginx: server_tokens off, IIS: removeServerHeader).",
                "15 dk"));
        }

        var poweredBy = o.HomeHeaders.TryGetValue("X-Powered-By", out var pb) ? pb : null;
        var aspNet = o.HomeHeaders.TryGetValue("X-AspNet-Version", out var asp) ? asp : null;
        if ((poweredBy is not null && VersionNumber().IsMatch(poweredBy)) || aspNet is not null)
        {
            add(new Finding("security.powered-by", FindingSeverity.Low, "Uygulama platformu sürümü ifşa ediliyor",
                $"X-Powered-By: \"{poweredBy ?? "—"}\"{(aspNet is null ? string.Empty : $", X-AspNet-Version: \"{aspNet}\"")}.",
                "Bu başlıkları kaldırın (PHP: expose_php = Off, IIS/ASP.NET: enableVersionHeader=false).",
                "15 dk"));
        }

        if (poweredBy is not null && PhpVersion().Match(poweredBy) is { Success: true } php)
        {
            var branch = $"{php.Groups[1].Value}.{php.Groups[2].Value}";
            if (PhpEndOfLife.TryGetValue(branch, out var eol))
            {
                if (eol < o.Today)
                {
                    add(new Finding("security.php-eol", FindingSeverity.High, $"PHP {branch} artık güvenlik güncellemesi almıyor",
                        $"Sunucu PHP {php.Value["PHP/".Length..]} kullanıyor; {branch} sürümünün desteği {eol.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} tarihinde bitti.",
                        "Barındırma panelinden desteklenen bir PHP sürümüne (8.3+) geçin; önce eklenti/tema uyumluluğunu test edin.",
                        "2-4 saat"));
                }
                else if (eol < o.Today.AddDays(90))
                {
                    add(new Finding("security.php-eol", FindingSeverity.Low, $"PHP {branch} desteği yakında bitiyor",
                        $"PHP {branch} güvenlik desteği {eol.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} tarihinde bitiyor.",
                        "PHP yükseltmesini planlayın.",
                        "2-4 saat"));
                }
            }
        }
    }

    public static CmsInfo? DetectCms(string html, IReadOnlyDictionary<string, string> headers)
    {
        var generator = GeneratorMeta().Match(html);
        var generatorValue = generator.Success ? generator.Groups[1].Value : headers.TryGetValue("X-Generator", out var g) ? g : null;

        if (generatorValue?.StartsWith("WordPress", StringComparison.OrdinalIgnoreCase) == true)
        {
            var version = VersionNumberCapture().Match(generatorValue);
            return new CmsInfo("WordPress", version.Success ? version.Value : null);
        }

        if (html.Contains("/wp-content/", StringComparison.OrdinalIgnoreCase) || html.Contains("/wp-includes/", StringComparison.OrdinalIgnoreCase))
        {
            return new CmsInfo("WordPress", null);
        }

        if (generatorValue is not null)
        {
            foreach (var name in new[] { "Joomla", "Drupal", "Wix", "Shopify", "TYPO3", "PrestaShop", "OpenCart" })
            {
                if (generatorValue.Contains(name, StringComparison.OrdinalIgnoreCase))
                {
                    var version = VersionNumberCapture().Match(generatorValue);
                    return new CmsInfo(name, version.Success ? version.Value : null);
                }
            }
        }

        return null;
    }

    /// <summary>True when <paramref name="installed"/> is behind <paramref name="latest"/> by at least one minor release.</summary>
    public static bool IsOlder(string installed, string latest)
    {
        static int[] Parts(string v) => v.Split('.').Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).Concat([0, 0]).Take(2).ToArray();
        var a = Parts(installed);
        var b = Parts(latest);
        return a[0] < b[0] || (a[0] == b[0] && a[1] < b[1]);
    }

    private static bool IsDirectoryListing(string body) =>
        body.Contains("<title>Index of /", StringComparison.OrdinalIgnoreCase)
        || body.Contains("Directory Listing For", StringComparison.Ordinal)
        || body.Contains("[To Parent Directory]", StringComparison.Ordinal);

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex GitObjectId();

    [GeneratedRegex(@"^\s*[A-Z][A-Z0-9_]{2,}\s*=", RegexOptions.Multiline)]
    private static partial Regex EnvLine();

    [GeneratedRegex(@"^[^:\s<]+:(\$apr1\$|\$2[aby]\$|\{SHA\}|[A-Za-z0-9./]{13}$)", RegexOptions.Multiline)]
    private static partial Regex HtpasswdLine();

    [GeneratedRegex(@"PHP (Notice|Warning|Fatal error|Parse error|Deprecated)")]
    private static partial Regex DebugLogLine();

    [GeneratedRegex(@"/\d+(\.\d+)+")]
    private static partial Regex VersionNumber();

    [GeneratedRegex(@"\d+(\.\d+)+")]
    private static partial Regex VersionNumberCapture();

    [GeneratedRegex(@"PHP/(\d+)\.(\d+)(\.\d+)?", RegexOptions.IgnoreCase)]
    private static partial Regex PhpVersion();

    [GeneratedRegex("<meta[^>]+name=[\"']generator[\"'][^>]+content=[\"']([^\"']+)[\"']|<meta[^>]+content=[\"']([^\"']+)[\"'][^>]+name=[\"']generator[\"']", RegexOptions.IgnoreCase)]
    private static partial Regex GeneratorMeta();
}

/// <summary>Change monitoring: compares the home page against the previous snapshot and the approved script hosts.</summary>
internal static class ChangeDetector
{
    public static string? Summarize(SiteSnapshot? previous, string? title, string contentHash, IReadOnlyCollection<string> scriptHosts)
    {
        if (previous is null)
        {
            return null;
        }

        var parts = new List<string>();
        if (!string.Equals(previous.Title, title, StringComparison.Ordinal))
        {
            parts.Add($"Başlık değişti: \"{previous.Title}\" → \"{title}\"");
        }

        var before = previous.Hosts().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = scriptHosts.Where(h => !before.Contains(h)).ToList();
        var removed = before.Where(h => !scriptHosts.Contains(h, StringComparer.OrdinalIgnoreCase)).ToList();
        if (added.Count > 0)
        {
            parts.Add("Yeni script kaynağı: " + string.Join(", ", added));
        }

        if (removed.Count > 0)
        {
            parts.Add("Kaldırılan script kaynağı: " + string.Join(", ", removed));
        }

        if (parts.Count == 0 && !string.Equals(previous.ContentHash, contentHash, StringComparison.Ordinal))
        {
            parts.Add("Sayfa içeriği değişti.");
        }

        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>
    /// A script host that the agency has not approved is treated as High: injected third-party scripts are how
    /// card skimmers and SEO spam arrive. The first scan sets the baseline (nothing is reported then).
    /// </summary>
    public static Finding? UnapprovedScripts(SecuritySite site, IReadOnlyCollection<string> scriptHosts)
    {
        if (!site.HasBaseline)
        {
            return null;
        }

        var approved = site.ApprovedHosts();
        var unknown = scriptHosts.Where(h => !approved.Contains(h)).Order(StringComparer.Ordinal).ToList();
        return unknown.Count == 0
            ? null
            : new Finding("security.new-script-host", FindingSeverity.High, "Onaylanmamış yeni script kaynağı",
                $"Ana sayfa daha önce görülmeyen alan adlarından JavaScript yüklüyor: {string.Join(", ", unknown)}.",
                "Bu scriptleri siz eklediyseniz Güvenlik Merkezi'nde onaylayın. Tanımıyorsanız site ele geçirilmiş olabilir: dosya değişikliklerini, yönetici hesaplarını ve eklentileri hemen kontrol edin.",
                "1 saat");
    }
}

/// <summary>0–100 risk score from open security-related actions (higher = safer). Transparent weights, documented.</summary>
internal static class RiskScore
{
    public static readonly IReadOnlySet<string> Sources = new HashSet<string>(StringComparer.Ordinal) { SecurityRules.Source, "ssl", "security-headers", "domain", "email" };

    public static int Calculate(IEnumerable<FindingSeverity> openFindings) =>
        Math.Max(0, 100 - openFindings.Sum(s => s switch
        {
            FindingSeverity.Critical => 30,
            FindingSeverity.High => 15,
            FindingSeverity.Medium => 7,
            _ => 2,
        }));
}
