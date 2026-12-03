using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Settings.Domain;

/// <summary>One value an agency set (one row per agency and key). No row = the default applies.</summary>
internal sealed class AgencySettingValue : Entity, ITenantOwned
{
    public const int KeyMaxLength = 60;
    public const int ValueMaxLength = 200;

    private AgencySettingValue()
    {
    }

    public AgencySettingValue(string key, string value, DateTimeOffset atUtc, Guid? userId)
    {
        Key = key;
        Set(value, atUtc, userId);
    }

    public Guid AgencyId { get; private set; }

    public string Key { get; private set; } = string.Empty;

    public string Value { get; private set; } = string.Empty;

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Set(string value, DateTimeOffset atUtc, Guid? userId)
    {
        Value = value;
        UpdatedAtUtc = atUtc;
        UpdatedBy = userId;
    }
}

/// <summary>
/// Who changed which agency setting, when, from what to what (append-only). A change back to the default is
/// recorded with a null new value. Values are short parameters (numbers, choices, colors), never secrets.
/// </summary>
internal sealed class SettingAuditEntry : Entity, ITenantOwned
{
    private SettingAuditEntry()
    {
    }

    public SettingAuditEntry(string key, string? oldValue, string? newValue, DateTimeOffset atUtc, Guid? userId)
    {
        Key = key;
        OldValue = oldValue;
        NewValue = newValue;
        ChangedAtUtc = atUtc;
        ChangedBy = userId;
    }

    public Guid AgencyId { get; private set; }

    public string Key { get; private set; } = string.Empty;

    /// <summary>The agency's own value before; null = it used the default.</summary>
    public string? OldValue { get; private set; }

    /// <summary>The agency's own value after; null = back to the default.</summary>
    public string? NewValue { get; private set; }

    public DateTimeOffset ChangedAtUtc { get; private set; }

    public Guid? ChangedBy { get; private set; }
}

/// <summary>
/// Who changed a platform-wide default or bound, when, from what to what (global, append-only; no AgencyId).
/// Values are short texts like "varsayılan 200 · alt 30 · üst 300"; null = no platform value.
/// </summary>
internal sealed class PlatformSettingAuditEntry : Entity
{
    private PlatformSettingAuditEntry()
    {
    }

    public PlatformSettingAuditEntry(string key, string? oldValue, string? newValue, DateTimeOffset atUtc, Guid? userId)
    {
        Key = key;
        OldValue = oldValue;
        NewValue = newValue;
        ChangedAtUtc = atUtc;
        ChangedBy = userId;
    }

    public string Key { get; private set; } = string.Empty;

    public string? OldValue { get; private set; }

    public string? NewValue { get; private set; }

    public DateTimeOffset ChangedAtUtc { get; private set; }

    public Guid? ChangedBy { get; private set; }
}

/// <summary>
/// The platform administrator's say on one key (global, not tenant-owned): a new default for agencies that set
/// nothing and tighter bounds than the code's own. Platform-only keys use only <see cref="DefaultValue"/>.
/// </summary>
internal sealed class PlatformSettingOverride : Entity
{
    private PlatformSettingOverride()
    {
    }

    public PlatformSettingOverride(string key) => Key = key;

    public string Key { get; private set; } = string.Empty;

    public string? DefaultValue { get; private set; }

    public int? MinValue { get; private set; }

    public int? MaxValue { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public bool IsEmpty => DefaultValue is null && MinValue is null && MaxValue is null;

    public void Set(string? defaultValue, int? min, int? max, DateTimeOffset atUtc, Guid? userId)
    {
        DefaultValue = defaultValue;
        MinValue = min;
        MaxValue = max;
        UpdatedAtUtc = atUtc;
        UpdatedBy = userId;
    }
}
