using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Actions.Domain;

/// <summary>A finding turned into work: severity, evidence, recommendation, status and history.</summary>
internal sealed class ActionItem : Entity, ITenantOwned, IAuditableEntity
{
    public const int SourceMaxLength = 50;
    public const int RuleKeyMaxLength = 100;
    public const int TitleMaxLength = 200;
    public const int TextMaxLength = 1000;
    public const int EffortMaxLength = 50;

    private ActionItem()
    {
    }

    public ActionItem(Guid websiteId, string source, Finding finding, DateTimeOffset now)
    {
        WebsiteId = websiteId;
        Source = source;
        RuleKey = finding.RuleKey;
        Status = ActionStatus.Open;
        FirstDetectedAtUtc = now;
        Refresh(finding, now);
    }

    public Guid AgencyId { get; private set; }

    public Guid WebsiteId { get; private set; }

    public string Source { get; private set; } = string.Empty;

    public string RuleKey { get; private set; } = string.Empty;

    public FindingSeverity Severity { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string Evidence { get; private set; } = string.Empty;

    public string Recommendation { get; private set; } = string.Empty;

    public string? EstimatedEffort { get; private set; }

    public ActionStatus Status { get; private set; }

    public bool ResolvedAutomatically { get; private set; }

    public DateTimeOffset FirstDetectedAtUtc { get; private set; }

    public DateTimeOffset LastDetectedAtUtc { get; private set; }

    public DateTimeOffset? ResolvedAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public bool IsClosed => Status == ActionStatus.Resolved;

    /// <summary>The finding was detected again: keep texts and severity current.</summary>
    public void Refresh(Finding finding, DateTimeOffset now)
    {
        Severity = finding.Severity;
        Title = Truncate(finding.Title, TitleMaxLength);
        Evidence = Truncate(finding.Evidence, TextMaxLength);
        Recommendation = Truncate(finding.Recommendation, TextMaxLength);
        EstimatedEffort = finding.EstimatedEffort is null ? null : Truncate(finding.EstimatedEffort, EffortMaxLength);
        LastDetectedAtUtc = now;
    }

    /// <summary>The finding is no longer detected: the problem was fixed (re-analysis).</summary>
    public void ResolveAutomatically(DateTimeOffset now)
    {
        Status = ActionStatus.Resolved;
        ResolvedAutomatically = true;
        ResolvedAtUtc = now;
    }

    public void ChangeStatus(ActionStatus status, DateTimeOffset now)
    {
        Status = status;
        ResolvedAutomatically = false;
        ResolvedAtUtc = status == ActionStatus.Resolved ? now : null;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}

internal enum ActionStatus
{
    Open = 1,
    InProgress = 2,
    Resolved = 3,
    Dismissed = 4,
}
