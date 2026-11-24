namespace AgencyHub.Modules.Actions.Contracts;

public enum FindingSeverity
{
    Critical = 1,
    High = 2,
    Medium = 3,
    Low = 4,
}

/// <summary>
/// One problem detected by an analysis module. <see cref="RuleKey"/> identifies the rule (e.g. "ssl.expiring")
/// and is stable across runs, so repeated detections update the same action instead of creating duplicates.
/// Texts are user-facing (Turkish).
/// </summary>
public sealed record Finding(
    string RuleKey,
    FindingSeverity Severity,
    string Title,
    string Evidence,
    string Recommendation,
    string? EstimatedEffort = null);

public sealed record ActionReference(
    Guid Id,
    Guid WebsiteId,
    string Source,
    FindingSeverity Severity,
    string Title,
    string Evidence,
    string Recommendation,
    string? EstimatedEffort);

/// <summary>Tenant-scoped access to Action Center items for other modules (e.g. turning an action into a task).</summary>
public interface IActionDirectory
{
    /// <summary>Null for unknown ids and for actions of other agencies.</summary>
    Task<ActionReference?> FindAsync(Guid actionId, CancellationToken cancellationToken);

    /// <summary>Marks an open action as being worked on (no-op for other states).</summary>
    Task MarkInProgressAsync(Guid actionId, CancellationToken cancellationToken);

    /// <summary>Most urgent open actions, for reports and the AI advisor.</summary>
    Task<IReadOnlyList<ActionReference>> ListOpenAsync(int max, CancellationToken cancellationToken);
}

/// <summary>Receives findings from analysis modules. Must be called inside a tenant scope.</summary>
public interface IFindingSink
{
    /// <summary>
    /// Reports the complete current set of findings of one <paramref name="source"/> for one website:
    /// new findings open an action, known ones are refreshed, and actions whose finding is no longer
    /// present are resolved automatically (re-analysis after a fix).
    /// </summary>
    Task SyncAsync(Guid websiteId, string source, IReadOnlyCollection<Finding> currentFindings, CancellationToken cancellationToken);
}
