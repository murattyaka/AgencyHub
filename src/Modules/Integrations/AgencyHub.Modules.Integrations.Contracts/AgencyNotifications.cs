namespace AgencyHub.Modules.Integrations.Contracts;

/// <summary>Events that can be routed to chat channels (Teams, Telegram). Stored as flags; do not renumber.</summary>
[Flags]
public enum AgencyNotificationKind
{
    None = 0,
    SiteDown = 1,
    SiteRecovered = 2,
    CriticalFinding = 4,
    Report = 8,

    /// <summary>Messages sent by user-defined workflows (Akış Stüdyosu).</summary>
    Automation = 16,
}

public sealed record NotificationFact(string Label, string Value);

/// <param name="Kind">Exactly one event kind.</param>
/// <param name="Title">Short headline (plain text, user-facing Turkish).</param>
/// <param name="Facts">Label/value lines.</param>
/// <param name="Link">Optional deep link into the web client.</param>
public sealed record AgencyNotification(AgencyNotificationKind Kind, string Title, IReadOnlyList<NotificationFact> Facts, string? Link = null);

/// <summary>
/// Delivers a notification to the current agency's chat channels that subscribed to its kind. Must be called
/// inside a tenant scope. Never throws for delivery problems (they are recorded on the channel).
/// </summary>
public interface IAgencyNotifier
{
    Task NotifyAsync(AgencyNotification notification, CancellationToken cancellationToken);
}
