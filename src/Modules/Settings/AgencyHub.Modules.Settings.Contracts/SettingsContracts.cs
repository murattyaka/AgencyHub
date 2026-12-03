namespace AgencyHub.Modules.Settings.Contracts;

/// <summary>
/// Keys of the parametric settings (ADR-048). Other modules read them through <see cref="ISettingsReader"/>; the
/// catalog (labels, bounds, defaults) lives in the Settings module.
/// </summary>
public static class SettingKeys
{
    // Bildirim ve hatırlatmalar (Finans otomasyonu)
    public const string FinanceRunHour = "finance.runHour";
    public const string FinanceOverdueTaskDays = "finance.overdueTaskDays";
    public const string FinanceQuoteWarningDays = "finance.quoteWarningDays";
    public const string FinanceRenewalWarningDays = "finance.renewalWarningDays";
    public const string FinanceOverdueEventWindowDays = "finance.overdueEventWindowDays";

    // Site izleme
    public const string MonitoringSslWarningDays = "monitoring.sslWarningDays";

    // Alan adları
    public const string DomainsExpiryWarningDays = "domains.expiryWarningDays";

    // Akış Stüdyosu ve formlar
    public const string AutomationMaxRunsPerHour = "automation.maxRunsPerHour";
    public const string FormMaxSubmissionsPerHour = "forms.maxSubmissionsPerHour";
    public const string FormSubmissionRetentionDays = "forms.submissionRetentionDays";
    public const string FormCaptcha = "forms.captcha";

    // Bölge
    public const string TimeZone = "region.timeZone";

    // Görünüm
    public const string AccentColor = "appearance.accentColor";
    public const string DefaultTheme = "appearance.defaultTheme";

    // Platform (yalnızca platform yöneticisi)
    public const string AutomationEventRetentionDays = "automation.eventRetentionDays";
    public const string AutomationRunRetentionDays = "automation.runRetentionDays";
}

/// <summary>
/// The values explicitly set for an agency (or by the platform administrator as a default), already clamped to the
/// allowed bounds. A key nobody set is absent: callers pass their own fallback (the appsettings value, so operators
/// keep their existing configuration).
/// </summary>
public sealed class EffectiveSettings
{
    public static readonly EffectiveSettings Empty = new(new Dictionary<string, string>());

    private readonly IReadOnlyDictionary<string, string> _values;

    public EffectiveSettings(IReadOnlyDictionary<string, string> values) => _values = values;

    /// <param name="key">One of <see cref="SettingKeys"/>.</param>
    /// <param name="fallback">Used when neither the agency nor the platform set the key.</param>
    public int GetInt(string key, int fallback) =>
        _values.TryGetValue(key, out var raw) && int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;

    public string? Text(string key) => _values.GetValueOrDefault(key);

    /// <summary>The agency's time zone (default: Türkiye). Business dates, schedules and reminders follow it.</summary>
    public TimeZoneInfo TimeZone => AgencyTimeZone.Resolve(Text(SettingKeys.TimeZone));

    /// <summary>The configured IANA id (stored on schedules so a changed zone can be detected).</summary>
    public string TimeZoneId => Text(SettingKeys.TimeZone) ?? AgencyTimeZone.DefaultId;
}

/// <summary>Time zone helpers shared by every module that turns UTC instants into an agency's local dates and times (ADR-049).</summary>
public static class AgencyTimeZone
{
    /// <summary>Built-in default: Türkiye (UTC+3, no daylight saving).</summary>
    public const string DefaultId = "Europe/Istanbul";

    private static readonly TimeZoneInfo Fallback = TimeZoneInfo.CreateCustomTimeZone("TRT", TimeSpan.FromHours(3), "TRT", "TRT");
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, TimeZoneInfo> Cache = new(StringComparer.Ordinal);

    /// <summary>The zone for an IANA id; the Türkiye zone for null, unknown ids and servers without time zone data.</summary>
    public static TimeZoneInfo Resolve(string? id)
    {
        var key = string.IsNullOrWhiteSpace(id) ? DefaultId : id;
        return Cache.GetOrAdd(key, static k => Find(k) ?? Find(DefaultId) ?? Fallback);
    }

    public static DateTimeOffset ToLocal(DateTimeOffset utc, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(utc, zone);

    public static DateOnly Today(DateTimeOffset utc, TimeZoneInfo zone) => DateOnly.FromDateTime(ToLocal(utc, zone).DateTime);

    /// <summary>
    /// The UTC instant of a local date and time. A time that does not exist (spring-forward gap) moves to the first
    /// valid minute after the gap; an ambiguous time (autumn overlap) takes the first occurrence.
    /// </summary>
    public static DateTimeOffset LocalToUtc(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(day.ToDateTime(time), DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    /// <summary>"dd.MM.yyyy HH:mm" in the zone, e.g. for messages.</summary>
    public static string Format(DateTimeOffset utc, TimeZoneInfo zone) =>
        ToLocal(utc, zone).ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private static TimeZoneInfo? Find(string id) => TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : id == "Europe/Istanbul" && TimeZoneInfo.TryFindSystemTimeZoneById("Turkey Standard Time", out var windows) ? windows : null;
}

/// <summary>Read side of the settings for other modules. Inject as <c>IEnumerable&lt;ISettingsReader&gt;</c>.</summary>
public interface ISettingsReader
{
    /// <summary>Settings of the CURRENT agency (tenant scope must be set), platform bounds applied.</summary>
    Task<EffectiveSettings> GetAsync(CancellationToken cancellationToken);

    /// <summary>Platform-wide settings (no tenant needed), e.g. retention periods of background cleanups.</summary>
    Task<EffectiveSettings> GetPlatformAsync(CancellationToken cancellationToken);
}
