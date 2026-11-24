using System.Globalization;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Performance.Domain;

internal enum Strategy
{
    Mobile = 1,
    Desktop = 2,
}

internal enum RunStatus
{
    Completed = 1,
    Failed = 2,
}

/// <summary>Performance test schedule of one website.</summary>
internal sealed class PerformanceSite : Entity, ITenantOwned
{
    private PerformanceSite()
    {
    }

    public PerformanceSite(Guid websiteId, string name, string url, DateTimeOffset firstRunAt)
    {
        WebsiteId = websiteId;
        UpdateTarget(name, url);
        IsEnabled = true;
        NextRunAtUtc = firstRunAt;
    }

    public Guid AgencyId { get; private set; }

    public Guid WebsiteId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Url { get; private set; } = string.Empty;

    public bool IsEnabled { get; private set; }

    public DateTimeOffset NextRunAtUtc { get; private set; }

    public DateTimeOffset? LastRunAtUtc { get; private set; }

    /// <summary>Why the last attempt produced no result (quota, unreachable site…); null after a successful test.</summary>
    public string? LastError { get; private set; }

    public DateTimeOffset? LastErrorAtUtc { get; private set; }

    public void RecordError(string reason, DateTimeOffset now)
    {
        LastError = reason.Length <= PerformanceRun.ReasonMaxLength ? reason : reason[..PerformanceRun.ReasonMaxLength];
        LastErrorAtUtc = now;
    }

    public void UpdateTarget(string name, string url)
    {
        Name = name;
        Url = url;
    }

    public void Enable() => IsEnabled = true;

    public void Disable() => IsEnabled = false;

    public void RequestImmediateRun(DateTimeOffset now) => NextRunAtUtc = now;

    public void RunFinished(DateTimeOffset now, TimeSpan next, string? error)
    {
        LastRunAtUtc = now;
        NextRunAtUtc = now + next;
        if (error is null)
        {
            LastError = null;
            LastErrorAtUtc = null;
        }
        else
        {
            RecordError(error, now);
        }
    }
}

internal sealed record Opportunity(string Id, string Title, double SavingsMs);

/// <summary>Lab (Lighthouse) and field (Chrome UX Report) measurements returned by PageSpeed Insights.</summary>
internal sealed record PsiMeasurement(
    int Score,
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
    IReadOnlyList<Opportunity> Opportunities);

/// <summary>One PageSpeed Insights run (mobile or desktop).</summary>
internal sealed class PerformanceRun : Entity, ITenantOwned
{
    public const int ReasonMaxLength = 500;

    private PerformanceRun()
    {
    }

    private PerformanceRun(Guid websiteId, Strategy strategy, DateTimeOffset at)
    {
        WebsiteId = websiteId;
        Strategy = strategy;
        RunAtUtc = at;
    }

    public Guid AgencyId { get; private set; }

    public Guid WebsiteId { get; private set; }

    public Strategy Strategy { get; private set; }

    public RunStatus Status { get; private set; }

    public DateTimeOffset RunAtUtc { get; private set; }

    public int? Score { get; private set; }

    public double? LcpMs { get; private set; }

    public double? Cls { get; private set; }

    public double? TbtMs { get; private set; }

    public double? FcpMs { get; private set; }

    public double? SpeedIndexMs { get; private set; }

    public double? TtfbMs { get; private set; }

    public double? FieldLcpMs { get; private set; }

    public double? FieldInpMs { get; private set; }

    public double? FieldCls { get; private set; }

    public string? FieldCategory { get; private set; }

    /// <summary>Top opportunities as JSON (small, read only as a whole).</summary>
    public string? OpportunitiesJson { get; private set; }

    public string? FailureReason { get; private set; }

    public static PerformanceRun Completed(Guid websiteId, Strategy strategy, DateTimeOffset at, PsiMeasurement m, string opportunitiesJson) =>
        new(websiteId, strategy, at)
        {
            Status = RunStatus.Completed,
            Score = m.Score,
            LcpMs = m.LcpMs,
            Cls = m.Cls,
            TbtMs = m.TbtMs,
            FcpMs = m.FcpMs,
            SpeedIndexMs = m.SpeedIndexMs,
            TtfbMs = m.TtfbMs,
            FieldLcpMs = m.FieldLcpMs,
            FieldInpMs = m.FieldInpMs,
            FieldCls = m.FieldCls,
            FieldCategory = m.FieldCategory,
            OpportunitiesJson = opportunitiesJson,
        };

    public static PerformanceRun Failed(Guid websiteId, Strategy strategy, DateTimeOffset at, string reason) =>
        new(websiteId, strategy, at)
        {
            Status = RunStatus.Failed,
            FailureReason = reason.Length <= ReasonMaxLength ? reason : reason[..ReasonMaxLength],
        };
}

/// <summary>
/// Core Web Vitals thresholds (web.dev) and findings for the Action Center. Mobile results drive the findings
/// because Google indexes mobile-first; a desktop score finding is added only when desktop is also poor.
/// </summary>
internal static class PerformanceRules
{
    public const string Source = "performance";

    public const double LcpGood = 2500, LcpPoor = 4000;
    public const double ClsGood = 0.1, ClsPoor = 0.25;
    public const double InpGood = 200, InpPoor = 500;
    public const double TbtGood = 200, TbtPoor = 600;
    public const double TtfbGood = 800, TtfbPoor = 1800;

    public static IReadOnlyList<Finding> Evaluate(string url, PsiMeasurement mobile, PsiMeasurement? desktop)
    {
        ArgumentNullException.ThrowIfNull(mobile);
        var findings = new List<Finding>();
        var top = string.Join(", ", mobile.Opportunities.Take(3).Select(o => o.Title));
        var hint = top.Length > 0 ? $" Öncelikli iyileştirmeler: {top}." : string.Empty;

        if (mobile.Score < 50)
        {
            findings.Add(new Finding("perf.mobile-score", FindingSeverity.High, "Mobil performans skoru düşük",
                F($"{url} mobil Lighthouse skoru {mobile.Score}/100."),
                "Görselleri sıkıştırın ve modern formatlara (WebP/AVIF) çevirin, kullanılmayan JavaScript'i kaldırın, kritik olmayan betikleri erteleyin." + hint, "1–3 gün"));
        }
        else if (mobile.Score < 90)
        {
            findings.Add(new Finding("perf.mobile-score", FindingSeverity.Medium, "Mobil performans skoru geliştirilebilir",
                F($"{url} mobil Lighthouse skoru {mobile.Score}/100."),
                "PageSpeed fırsatlarını sırayla uygulayın." + hint, "4–8 saat"));
        }

        if (desktop is { Score: < 50 })
        {
            findings.Add(new Finding("perf.desktop-score", FindingSeverity.Medium, "Masaüstü performans skoru düşük",
                F($"{url} masaüstü Lighthouse skoru {desktop.Score}/100."),
                "Sunucu yanıt süresini, büyük görselleri ve render'ı engelleyen kaynakları inceleyin.", "4–8 saat"));
        }

        // Field data (real users) wins over lab data when it exists.
        var lcp = mobile.FieldLcpMs ?? mobile.LcpMs;
        var lcpSource = mobile.FieldLcpMs is null ? "laboratuvar" : "gerçek kullanıcı";
        if (lcp is > LcpGood)
        {
            findings.Add(new Finding("cwv.lcp", lcp > LcpPoor ? FindingSeverity.High : FindingSeverity.Medium,
                "Largest Contentful Paint (LCP) yavaş",
                F($"Mobil LCP {lcp / 1000:0.0} sn ({lcpSource} verisi; iyi ≤ 2,5 sn)."),
                "En büyük görseli/başlığı önceliklendirin (preload, fetchpriority=high), görseli küçültün ve sunucu yanıt süresini düşürün.", "4–8 saat"));
        }

        var cls = mobile.FieldCls ?? mobile.Cls;
        if (cls is > ClsGood)
        {
            findings.Add(new Finding("cwv.cls", cls > ClsPoor ? FindingSeverity.High : FindingSeverity.Medium,
                "Sayfa düzeni kayıyor (CLS)",
                F($"Mobil CLS {cls:0.00} (iyi ≤ 0,10)."),
                "Görsel, reklam ve iframe'lere sabit boyut verin; yazı tiplerinde font-display ve boyut ayarlarını kullanın.", "2–4 saat"));
        }

        if (mobile.FieldInpMs is { } inp && inp > InpGood)
        {
            findings.Add(new Finding("cwv.inp", inp > InpPoor ? FindingSeverity.High : FindingSeverity.Medium,
                "Etkileşime yanıt yavaş (INP)",
                F($"Gerçek kullanıcılarda INP {inp:0} ms (iyi ≤ 200 ms)."),
                "Uzun JavaScript görevlerini bölün, üçüncü taraf betikleri azaltın, olay işleyicilerini hafifletin.", "1–2 gün"));
        }
        else if (mobile.FieldInpMs is null && mobile.TbtMs is { } tbt && tbt > TbtGood)
        {
            findings.Add(new Finding("cwv.tbt", tbt > TbtPoor ? FindingSeverity.High : FindingSeverity.Medium,
                "Ana iş parçacığı uzun süre bloke (TBT)",
                F($"Mobil Total Blocking Time {tbt:0} ms (iyi ≤ 200 ms)."),
                "Kullanılmayan JavaScript'i kaldırın, betikleri erteleyin (defer/async) ve kod bölme uygulayın.", "4–8 saat"));
        }

        if (mobile.TtfbMs is { } ttfb && ttfb > TtfbGood)
        {
            findings.Add(new Finding("perf.ttfb", ttfb > TtfbPoor ? FindingSeverity.High : FindingSeverity.Medium,
                "Sunucu yanıt süresi yüksek (TTFB)",
                F($"İlk bayt süresi {ttfb:0} ms (iyi ≤ 800 ms)."),
                "Sayfa önbelleklemesi (full-page cache) ve CDN kullanın; yavaş veritabanı sorgularını inceleyin.", "4–8 saat"));
        }

        return findings;
    }

    private static string F(FormattableString value) => value.ToString(CultureInfo.GetCultureInfo("tr-TR"));
}
