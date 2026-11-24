using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Automation.Domain;

internal enum TriggerKind
{
    Event = 1,
    Schedule = 2,
    Manual = 3,

    /// <summary>Started by an authenticated HTTP call from an external system (ADR-045).</summary>
    Webhook = 4,
}

internal enum RunStatus
{
    Running = 1,
    Succeeded = 2,
    Failed = 3,
    ConditionsNotMet = 4,
    RateLimited = 5,

    /// <summary>Paused at a wait step; continues at <see cref="WorkflowRun.ResumeAtUtc"/>.</summary>
    Waiting = 6,

    /// <summary>Paused at an approval step until someone decides or the request expires.</summary>
    AwaitingApproval = 7,

    /// <summary>Ended on purpose: approval rejected or expired, or the workflow was switched off while paused.</summary>
    Stopped = 8,
}

internal enum ApprovalStatus
{
    Pending = 1,
    Approved = 2,
    Rejected = 3,
    Expired = 4,
}

/// <summary>
/// A user-defined workflow (ADR-044). Edits go to the draft; publishing freezes the draft into an immutable
/// <see cref="WorkflowVersion"/>. The published trigger is copied into columns so the engine can find workflows cheaply.
/// </summary>
internal sealed class Workflow : Entity, ITenantOwned, IAuditableEntity
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 500;
    public const int EventTypeMaxLength = 50;

    private Workflow()
    {
    }

    public Workflow(string name, string? description, string draftJson)
    {
        UpdateDraft(name, description, draftJson);
    }

    public Guid AgencyId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    /// <summary>Definition being edited (JSON, validated on save).</summary>
    public string DraftJson { get; private set; } = string.Empty;

    /// <summary>Live and allowed to run. Only a published workflow can be enabled.</summary>
    public bool IsEnabled { get; private set; }

    /// <summary>0 = never published.</summary>
    public int PublishedVersion { get; private set; }

    public TriggerKind? TriggerKind { get; private set; }

    public string? EventType { get; private set; }

    /// <summary>Next scheduled run (schedule trigger only).</summary>
    public DateTimeOffset? NextRunAtUtc { get; private set; }

    /// <summary>IANA zone the next run was planned in; null = Türkiye (rows from before time zones). A different agency zone triggers re-planning.</summary>
    public string? ScheduleZoneId { get; private set; }

    public DateTimeOffset? LastRunAtUtc { get; private set; }

    public RunStatus? LastRunStatus { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    /// <summary>Data Protection-encrypted token external systems send to start this workflow (webhook trigger).</summary>
    public string? TriggerTokenProtected { get; private set; }

    /// <summary>Data Protection-encrypted HMAC key that signs outgoing webhook calls of this workflow.</summary>
    public string? SigningSecretProtected { get; private set; }

    public bool IsPublished => PublishedVersion > 0;

    public void SetWebhookSecrets(string triggerTokenProtected, string signingSecretProtected)
    {
        TriggerTokenProtected = triggerTokenProtected;
        SigningSecretProtected = signingSecretProtected;
    }

    public void UpdateDraft(string name, string? description, string draftJson)
    {
        Name = name.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        DraftJson = draftJson;
    }

    public void Publish(int version, TriggerKind kind, string? eventType, DateTimeOffset? nextRunAtUtc, string? zoneId = null)
    {
        PublishedVersion = version;
        TriggerKind = kind;
        EventType = eventType;
        NextRunAtUtc = nextRunAtUtc;
        ScheduleZoneId = nextRunAtUtc is null ? null : zoneId;
        IsEnabled = true;
    }

    public void Enable(DateTimeOffset? nextRunAtUtc, string? zoneId = null)
    {
        if (!IsPublished)
        {
            throw new InvalidOperationException("Publish the workflow before enabling it.");
        }

        IsEnabled = true;
        NextRunAtUtc = nextRunAtUtc;
        ScheduleZoneId = nextRunAtUtc is null ? null : zoneId;
    }

    public void Disable() => IsEnabled = false;

    public void ScheduleNext(DateTimeOffset? nextRunAtUtc, string? zoneId = null)
    {
        NextRunAtUtc = nextRunAtUtc;
        ScheduleZoneId = nextRunAtUtc is null ? null : zoneId;
    }

    public void RecordRun(RunStatus status, DateTimeOffset atUtc)
    {
        LastRunStatus = status;
        LastRunAtUtc = atUtc;
    }
}

/// <summary>Immutable published snapshot of a workflow definition.</summary>
internal sealed class WorkflowVersion : Entity, ITenantOwned
{
    private WorkflowVersion()
    {
    }

    public WorkflowVersion(Guid workflowId, int version, string definitionJson, DateTimeOffset publishedAtUtc, Guid? publishedBy)
    {
        WorkflowId = workflowId;
        Version = version;
        DefinitionJson = definitionJson;
        PublishedAtUtc = publishedAtUtc;
        PublishedBy = publishedBy;
    }

    public Guid AgencyId { get; private set; }

    public Guid WorkflowId { get; private set; }

    public int Version { get; private set; }

    public string DefinitionJson { get; private set; } = string.Empty;

    public DateTimeOffset PublishedAtUtc { get; private set; }

    public Guid? PublishedBy { get; private set; }
}

/// <summary>
/// Inbox of business events (and manual / scheduled starts) waiting for the Worker. One row per (type, source key).
/// </summary>
internal sealed class InboxEvent : Entity, ITenantOwned
{
    public const string ManualType = "manual";
    public const string ScheduleType = "schedule";
    public const string WebhookType = "webhook";
    public const int SourceKeyMaxLength = 150;
    public const int DataMaxLength = 8000;
    public const int ErrorMaxLength = 500;

    private InboxEvent()
    {
    }

    public InboxEvent(string type, string sourceKey, string dataJson, DateTimeOffset occurredAtUtc, Guid? targetWorkflowId = null)
    {
        Type = type;
        SourceKey = sourceKey.Length <= SourceKeyMaxLength ? sourceKey : sourceKey[..SourceKeyMaxLength];
        DataJson = dataJson;
        OccurredAtUtc = occurredAtUtc;
        TargetWorkflowId = targetWorkflowId;
    }

    public Guid AgencyId { get; private set; }

    public string Type { get; private set; } = string.Empty;

    public string SourceKey { get; private set; } = string.Empty;

    public string DataJson { get; private set; } = "{}";

    public DateTimeOffset OccurredAtUtc { get; private set; }

    /// <summary>Manual and scheduled starts address exactly one workflow.</summary>
    public Guid? TargetWorkflowId { get; private set; }

    public DateTimeOffset? ProcessedAtUtc { get; private set; }

    public int Attempts { get; private set; }

    public string? LastError { get; private set; }

    public void MarkProcessed(DateTimeOffset atUtc) => ProcessedAtUtc = atUtc;

    /// <summary>Unexpected failure while dispatching; after <paramref name="maxAttempts"/> the event is given up.</summary>
    public void RecordFailure(string error, DateTimeOffset atUtc, int maxAttempts)
    {
        Attempts++;
        LastError = error.Length <= ErrorMaxLength ? error : error[..ErrorMaxLength];
        if (Attempts >= maxAttempts)
        {
            ProcessedAtUtc = atUtc;
        }
    }
}

/// <summary>One execution of a published workflow version for one event; steps are stored as JSON.</summary>
internal sealed class WorkflowRun : Entity, ITenantOwned
{
    public const int TriggerMaxLength = 100;
    public const int MessageMaxLength = 500;

    private WorkflowRun()
    {
    }

    public WorkflowRun(Guid workflowId, int version, Guid eventId, string trigger, string dataJson, DateTimeOffset startedAtUtc, RunStatus status = RunStatus.Running)
    {
        WorkflowId = workflowId;
        Version = version;
        EventId = eventId;
        Trigger = trigger.Length <= TriggerMaxLength ? trigger : trigger[..TriggerMaxLength];
        DataJson = dataJson;
        StartedAtUtc = startedAtUtc;
        HeartbeatAtUtc = startedAtUtc;
        Status = status;
        if (status != RunStatus.Running)
        {
            FinishedAtUtc = startedAtUtc;
        }
    }

    public static readonly RunStatus[] PausedStatuses = [RunStatus.Waiting, RunStatus.AwaitingApproval];

    public static readonly RunStatus[] ActiveStatuses = [RunStatus.Running, RunStatus.Waiting, RunStatus.AwaitingApproval];

    public Guid AgencyId { get; private set; }

    public Guid WorkflowId { get; private set; }

    public int Version { get; private set; }

    public Guid EventId { get; private set; }

    /// <summary>Human-readable trigger, e.g. "Site erişilemiyor" or "Elle çalıştırıldı".</summary>
    public string Trigger { get; private set; } = string.Empty;

    public string DataJson { get; private set; } = "{}";

    public RunStatus Status { get; private set; }

    public DateTimeOffset StartedAtUtc { get; private set; }

    public DateTimeOffset? FinishedAtUtc { get; private set; }

    public string StepsJson { get; private set; } = "[]";

    public string? Message { get; private set; }

    /// <summary>Index of the next instruction of the compiled program (see WorkflowProgram) when the run continues.</summary>
    public int NextStep { get; private set; }

    /// <summary>Paused runs: when the Worker should look at the run again (wait end, approval expiry, or "now" after a decision).</summary>
    public DateTimeOffset? ResumeAtUtc { get; private set; }

    /// <summary>Last time the engine started or continued the run; a running run without progress for long is stale.</summary>
    public DateTimeOffset HeartbeatAtUtc { get; private set; }

    public bool IsPaused => Status is RunStatus.Waiting or RunStatus.AwaitingApproval;

    public void Finish(RunStatus status, string stepsJson, string? message, DateTimeOffset atUtc)
    {
        Status = status;
        StepsJson = stepsJson;
        Message = Cut(message);
        FinishedAtUtc = atUtc;
        ResumeAtUtc = null;
    }

    public void Pause(RunStatus status, int nextStep, DateTimeOffset resumeAtUtc, string stepsJson, string dataJson, string? message)
    {
        if (status is not (RunStatus.Waiting or RunStatus.AwaitingApproval))
        {
            throw new InvalidOperationException("Only wait and approval steps pause a run.");
        }

        Status = status;
        NextStep = nextStep;
        ResumeAtUtc = resumeAtUtc;
        StepsJson = stepsJson;
        DataJson = dataJson;
        Message = Cut(message);
    }

    /// <summary>An approval was decided: the Worker continues the run on its next tick.</summary>
    public void WakeUp(DateTimeOffset atUtc)
    {
        if (Status == RunStatus.AwaitingApproval)
        {
            ResumeAtUtc = atUtc;
        }
    }

    private static string? Cut(string? message) =>
        message is null || message.Length <= MessageMaxLength ? message : message[..MessageMaxLength];
}

/// <summary>
/// A person must approve before a paused run continues (approval step, ADR-045). Approvers are the agency's
/// Owner/Admins or one named member; viewers cannot decide.
/// </summary>
internal sealed class ApprovalRequest : Entity, ITenantOwned
{
    public const int TitleMaxLength = 200;
    public const int MessageMaxLength = 2000;
    public const int CommentMaxLength = 500;
    public const int NameMaxLength = 200;

    private ApprovalRequest()
    {
    }

    public ApprovalRequest(Guid workflowId, Guid runId, int step, string workflowName, string title, string? message, Guid? approverUserId, DateTimeOffset requestedAtUtc, DateTimeOffset expiresAtUtc)
    {
        WorkflowId = workflowId;
        RunId = runId;
        Step = step;
        WorkflowName = workflowName.Length <= NameMaxLength ? workflowName : workflowName[..NameMaxLength];
        Title = title.Length <= TitleMaxLength ? title : title[..TitleMaxLength];
        Message = string.IsNullOrWhiteSpace(message) ? null : message.Length <= MessageMaxLength ? message : message[..MessageMaxLength];
        ApproverUserId = approverUserId;
        RequestedAtUtc = requestedAtUtc;
        ExpiresAtUtc = expiresAtUtc;
        Status = ApprovalStatus.Pending;
    }

    public Guid AgencyId { get; private set; }

    public Guid WorkflowId { get; private set; }

    public Guid RunId { get; private set; }

    /// <summary>Program instruction of the approval step (unique per run).</summary>
    public int Step { get; private set; }

    public string WorkflowName { get; private set; } = string.Empty;

    public string Title { get; private set; } = string.Empty;

    public string? Message { get; private set; }

    /// <summary>Null: any Owner/Admin may decide.</summary>
    public Guid? ApproverUserId { get; private set; }

    public ApprovalStatus Status { get; private set; }

    public DateTimeOffset RequestedAtUtc { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    public Guid? DecidedByUserId { get; private set; }

    public string? DecidedByName { get; private set; }

    public DateTimeOffset? DecidedAtUtc { get; private set; }

    public string? Comment { get; private set; }

    public byte[] Version { get; private set; } = [];

    public void Decide(bool approve, Guid userId, string userName, string? comment, DateTimeOffset atUtc)
    {
        if (Status != ApprovalStatus.Pending)
        {
            throw new InvalidOperationException("This approval request was already decided.");
        }

        if (atUtc >= ExpiresAtUtc)
        {
            throw new InvalidOperationException("This approval request has expired.");
        }

        Status = approve ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
        DecidedByUserId = userId;
        DecidedByName = userName.Length <= NameMaxLength ? userName : userName[..NameMaxLength];
        DecidedAtUtc = atUtc;
        Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim() is var c && c.Length <= CommentMaxLength ? c : c[..CommentMaxLength];
    }

    public void Expire(DateTimeOffset atUtc)
    {
        if (Status == ApprovalStatus.Pending)
        {
            Status = ApprovalStatus.Expired;
            DecidedAtUtc = atUtc;
        }
    }
}
