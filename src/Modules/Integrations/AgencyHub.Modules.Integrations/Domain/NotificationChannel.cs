using AgencyHub.Modules.Integrations.Contracts;
using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Integrations.Domain;

internal enum ChannelKind
{
    Teams = 1,
    Telegram = 2,
}

/// <summary>
/// A chat destination of the agency. The secret part (webhook URL, bot token) is stored only encrypted
/// (<see cref="SettingsProtected"/>); <see cref="Target"/> is a harmless description for the UI.
/// </summary>
internal sealed class NotificationChannel : Entity, ITenantOwned, IAuditableEntity
{
    public const int NameMaxLength = 100;
    public const int ProtectedMaxLength = 4000;
    public const int TargetMaxLength = 200;
    public const int ErrorMaxLength = 300;

    private NotificationChannel()
    {
    }

    public NotificationChannel(string name, ChannelKind kind, string settingsProtected, string target, AgencyNotificationKind events)
    {
        Name = name.Trim();
        Kind = kind;
        SettingsProtected = settingsProtected;
        Target = target;
        Events = events;
        IsEnabled = true;
    }

    public Guid AgencyId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public ChannelKind Kind { get; private set; }

    public string SettingsProtected { get; private set; } = string.Empty;

    public string Target { get; private set; } = string.Empty;

    public AgencyNotificationKind Events { get; private set; }

    public bool IsEnabled { get; private set; }

    public DateTimeOffset? LastSentAtUtc { get; private set; }

    public string? LastError { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Update(string name, AgencyNotificationKind events, bool enabled)
    {
        Name = name.Trim();
        Events = events;
        IsEnabled = enabled;
    }

    public void ReplaceSettings(string settingsProtected, string target)
    {
        SettingsProtected = settingsProtected;
        Target = target;
        LastError = null;
    }

    public bool Wants(AgencyNotificationKind kind) => IsEnabled && (Events & kind) != 0;

    public void RecordDelivery(DateTimeOffset now, string? error)
    {
        if (error is null)
        {
            LastSentAtUtc = now;
            LastError = null;
        }
        else
        {
            LastError = error.Length <= ErrorMaxLength ? error : error[..ErrorMaxLength];
        }
    }
}
