using System.Globalization;
using System.Text.RegularExpressions;
using AgencyHub.Modules.Settings.Contracts;

namespace AgencyHub.Modules.Settings.Application;

internal enum SettingType
{
    Int = 1,
    Choice = 2,
    Color = 3,
}

internal enum SettingScope
{
    /// <summary>Each agency's Owner/Admin sets it; the platform administrator sets default and bounds.</summary>
    Agency = 1,

    /// <summary>Only the platform administrator sets it (background cleanups, platform-wide limits).</summary>
    Platform = 2,
}

internal sealed record SettingOption(string Value, string Label);

/// <param name="Key">One of <see cref="SettingKeys"/>.</param>
/// <param name="Group">Section id on the settings page.</param>
/// <param name="Label">Turkish name.</param>
/// <param name="Description">Turkish explanation: what changes and when it takes effect.</param>
/// <param name="Type">Int, Choice or Color (hex).</param>
/// <param name="Scope">Who edits it.</param>
/// <param name="Default">Value when nobody set one (code default).</param>
/// <param name="Min">Hard lower bound (Int).</param>
/// <param name="Max">Hard upper bound (Int).</param>
/// <param name="Unit">Turkish unit shown next to the value.</param>
/// <param name="Options">Choice values.</param>
internal sealed record SettingDefinition(
    string Key,
    string Group,
    string Label,
    string Description,
    SettingType Type,
    SettingScope Scope,
    string Default,
    int? Min = null,
    int? Max = null,
    string? Unit = null,
    IReadOnlyList<SettingOption>? Options = null);

internal sealed record SettingGroup(string Id, string Label, string Description);

/// <summary>
/// Every parameter an agency or the platform can change without code (ADR-048). A setting appears here ONLY when a
/// module really reads it: adding a key means wiring its consumer first.
/// </summary>
internal static partial class SettingsCatalog
{
    public const string Notifications = "notifications";
    public const string Finance = "finance";
    public const string Automation = "automation";
    public const string Appearance = "appearance";

    public static readonly IReadOnlyList<SettingGroup> Groups =
    [
        new(Notifications, "Bildirim ve hatırlatmalar", "Günlük finans otomasyonunun (hatırlatmalar, özet, takip görevleri) zamanı ve uyarı süreleri."),
        new(Finance, "Finans varsayılanları", "Vade süresi, belge önekleri ve KDV listesi Finans ve Satış ayarlarında yönetilir; bu bölüm onlara götürür."),
        new(Automation, "Akış Stüdyosu ve formlar", "Akışların ve herkese açık formların sınırları ve saklama süreleri."),
        new(Appearance, "Görünüm ve bölge", "Saat dilimi, paneldeki ana renk ve varsayılan tema. e-Fatura belgeleri yasal olarak Türkiye saatiyle düzenlenir ve saat diliminden etkilenmez."),
    ];

    /// <summary>IANA ids offered to agencies (a curated list: every id must exist on the Worker's server).</summary>
    public static readonly IReadOnlyList<SettingOption> TimeZones =
    [
        new("Europe/Istanbul", "Türkiye (UTC+3)"),
        new("Europe/London", "Birleşik Krallık (Londra)"),
        new("Europe/Berlin", "Orta Avrupa (Berlin, Paris, Roma)"),
        new("Europe/Athens", "Doğu Avrupa (Atina, Helsinki)"),
        new("Asia/Dubai", "Körfez (Dubai, UTC+4)"),
        new("Asia/Baku", "Azerbaycan (Bakü, UTC+4)"),
        new("America/New_York", "ABD Doğu (New York)"),
        new("America/Los_Angeles", "ABD Batı (Los Angeles)"),
        new("UTC", "Eş güdümlü evrensel saat (UTC)"),
    ];

    public static readonly IReadOnlyList<SettingDefinition> All =
    [
        new(SettingKeys.FinanceRunHour, Notifications, "Günlük otomasyon saati",
            "Abonelik faturaları, müşteri hatırlatmaları, ekip özeti ve takip görevleri her gün bu saatten sonra bir kez çalışır (Türkiye saati). Değişiklik bir sonraki turda geçerli olur.",
            SettingType.Int, SettingScope.Agency, "8", 0, 23, "saat"),
        new(SettingKeys.FinanceOverdueTaskDays, Notifications, "Gecikmiş fatura için takip görevi",
            "Vadesi bu kadar gün geçen faturalar için CRM'de takip görevi açılır.",
            SettingType.Int, SettingScope.Agency, "7", 1, 60, "gün"),
        new(SettingKeys.FinanceQuoteWarningDays, Notifications, "Teklif süresi uyarısı",
            "Geçerlilik süresi bitmesine bu kadar gün kalan tekliflerde satış takibi açılır.",
            SettingType.Int, SettingScope.Agency, "3", 1, 14, "gün"),
        new(SettingKeys.FinanceRenewalWarningDays, Notifications, "Abonelik yenileme uyarısı",
            "Yenilenmesine bu kadar gün kalan abonelikler için takip açılır.",
            SettingType.Int, SettingScope.Agency, "30", 1, 90, "gün"),
        new(SettingKeys.FinanceOverdueEventWindowDays, Notifications, "Fatura gecikme tetikleyicisi penceresi (Akış Stüdyosu)",
            "\"Fatura vadesi geçti\" tetikleyicisi, vadesi son bu kadar gün içinde geçmiş faturalar için çalışır (her fatura için bir kez). Daha eski borçlar tetikleyiciyi çalıştırmaz; böylece ilk kullanımda eski faturalar akışları boğmaz.",
            SettingType.Int, SettingScope.Agency, "7", 1, 30, "gün"),
        new(SettingKeys.MonitoringSslWarningDays, Notifications, "SSL sertifikası uyarısı (Akış Stüdyosu)",
            "Sertifikanın bitmesine bu kadar gün kaldığında \"SSL sertifikası bitiyor\" tetikleyicisi çalışır (her sertifika için bir kez). Aksiyon Merkezi'ndeki SSL bulguları ayrı ve sabit eşiklerle (30 ve 7 gün) çalışır.",
            SettingType.Int, SettingScope.Agency, "30", 1, 90, "gün"),

        new(SettingKeys.DomainsExpiryWarningDays, Notifications, "Alan adı bitiş uyarısı (Akış Stüdyosu)",
            "Alan adı kaydının bitmesine bu kadar gün kaldığında \"Alan adı bitiyor\" tetikleyicisi çalışır (her bitiş tarihi için bir kez). Aksiyon Merkezi'ndeki alan adı bulguları ayrı ve sabit eşiklerle çalışır.",
            SettingType.Int, SettingScope.Agency, "30", 1, 90, "gün"),

        new(SettingKeys.AutomationMaxRunsPerHour, Automation, "Akış başına saatlik çalışma sınırı",
            "Bir akış saatte en fazla bu kadar çalışır; fazlası \"Sınır aşıldı\" olarak kaydedilir (olay fırtınalarına karşı koruma).",
            SettingType.Int, SettingScope.Agency, "30", 1, 500, "çalışma/saat"),
        new(SettingKeys.FormMaxSubmissionsPerHour, Automation, "Form başına saatlik başvuru sınırı",
            "Bir form saatte en fazla bu kadar başvuru kabul eder; fazlası \"çok fazla başvuru\" yanıtı alır (spam koruması).",
            SettingType.Int, SettingScope.Agency, "60", 1, 1000, "başvuru/saat"),
        new(SettingKeys.FormCaptcha, Automation, "Formlarda CAPTCHA (Google reCAPTCHA)",
            "Açıkken herkese açık formlarda \"Ben robot değilim\" doğrulaması istenir. Yalnızca platform tarafında reCAPTCHA anahtarları tanımlıysa çalışır; tanımlı değilse bu ayarın etkisi olmaz.",
            SettingType.Choice, SettingScope.Agency, "on", Options: [new("on", "Açık"), new("off", "Kapalı")]),
        new(SettingKeys.FormSubmissionRetentionDays, Automation, "Form başvurularını saklama süresi",
            "Bundan eski başvurular silinir (KVKK). Yeni bir başvuru geldikçe temizlenir.",
            SettingType.Int, SettingScope.Agency, "365", 30, 730, "gün"),

        new(SettingKeys.TimeZone, Appearance, "Saat dilimi",
            "İş günü, zamanlanmış akışlar, günlük finans otomasyonu, haftalık rapor ve mesajlardaki saatler bu saat dilimine göre çalışır. Yaz saati uygulayan dilimlerde zamanlama yerel saate göre kayar. Değişiklik bir sonraki turda geçerli olur.",
            SettingType.Choice, SettingScope.Agency, AgencyTimeZone.DefaultId, Options: TimeZones),

        new(SettingKeys.AccentColor, Appearance, "Ana renk",
            "Düğmeler ve vurgular için renk (#RRGGBB). Boş bırakırsanız varsayılan mavi kullanılır. Panele yeniden girişte tüm üyelerde uygulanır.",
            SettingType.Color, SettingScope.Agency, string.Empty),
        new(SettingKeys.DefaultTheme, Appearance, "Varsayılan tema",
            "Kendi tercihini henüz seçmemiş üyeler için açık ya da koyu tema. Üyenin kendi seçimi önceliklidir.",
            SettingType.Choice, SettingScope.Agency, "dark", Options: [new("dark", "Koyu"), new("light", "Açık")]),

        new(SettingKeys.AutomationEventRetentionDays, Automation, "Akış olaylarını saklama süresi (platform)",
            "İşlenmiş olay kayıtları bu süreden sonra tüm ajanslarda silinir (saatlik temizlik).",
            SettingType.Int, SettingScope.Platform, "30", 1, 365, "gün"),
        new(SettingKeys.AutomationRunRetentionDays, Automation, "Akış çalışma geçmişini saklama süresi (platform)",
            "Biten çalıştırmalar bu süreden sonra tüm ajanslarda silinir; bekleyen ve onay bekleyenler silinmez.",
            SettingType.Int, SettingScope.Platform, "90", 7, 730, "gün"),
    ];

    public static SettingDefinition? Find(string? key) => All.FirstOrDefault(d => d.Key == key);

    /// <summary>
    /// Checks and normalizes one value. Int must lie in [min, max]; Choice must be an option; Color is "#rrggbb" or
    /// empty (= unset). Returns the Turkish error, or null when valid.
    /// </summary>
    public static string? Normalize(SettingDefinition definition, string? input, int min, int max, out string? value)
    {
        value = string.IsNullOrWhiteSpace(input) ? null : input.Trim();
        if (value is null)
        {
            return null; // unset: back to the default
        }

        switch (definition.Type)
        {
            case SettingType.Int:
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                {
                    return $"\"{definition.Label}\" için bir tam sayı girin.";
                }

                if (number < min || number > max)
                {
                    return $"\"{definition.Label}\" {min} ile {max} arasında olmalı.";
                }

                value = number.ToString(CultureInfo.InvariantCulture);
                return null;
            case SettingType.Choice:
                var wanted = value;
                var option = definition.Options?.FirstOrDefault(o => o.Value == wanted);
                if (option is null)
                {
                    return $"\"{definition.Label}\" için listeden bir değer seçin.";
                }

                value = option.Value;
                return null;
            case SettingType.Color:
                if (!ColorPattern().IsMatch(value))
                {
                    return $"\"{definition.Label}\" #RRGGBB biçiminde olmalı (ör. #2457E6).";
                }

                value = value.ToUpperInvariant();
                return null;
            default:
                return "Bilinmeyen ayar türü.";
        }
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex ColorPattern();
}
