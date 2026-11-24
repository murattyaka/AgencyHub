using System.Globalization;
using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Work.Domain;

internal enum WorkItemStatus
{
    Todo = 1,
    InProgress = 2,
    Review = 3,
    Done = 4,
    Cancelled = 5,
}

internal enum WorkItemPriority
{
    Low = 1,
    Medium = 2,
    High = 3,
    Urgent = 4,
}

internal enum WorkItemType
{
    Task = 1,
    Bug = 2,
    Improvement = 3,
    Maintenance = 4,
}

internal enum WorkItemEventKind
{
    Created = 1,
    StatusChanged = 2,
    Assigned = 3,
    DueDateChanged = 4,
    Edited = 5,
    Comment = 6,
    TimeLogged = 7,
    PriorityChanged = 8,
}

/// <summary>
/// A unit of agency work (development, bug fix, improvement, maintenance) linked to a project and/or website.
/// Every change is recorded as a <see cref="WorkItemEvent"/> (change history).
/// </summary>
internal sealed class WorkItem : Entity, ITenantOwned, IAuditableEntity
{
    public const int TitleMaxLength = 200;
    public const int DescriptionMaxLength = 4000;

    private WorkItem()
    {
    }

    public WorkItem(string title, WorkItemType type, WorkItemPriority priority)
    {
        Title = title.Trim();
        Type = type;
        Priority = priority;
        Status = WorkItemStatus.Todo;
    }

    public Guid AgencyId { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public WorkItemType Type { get; private set; }

    public WorkItemStatus Status { get; private set; }

    public WorkItemPriority Priority { get; private set; }

    /// <summary>Identity user id; validated as an active member of the agency when set.</summary>
    public Guid? AssigneeUserId { get; private set; }

    public DateOnly? DueDate { get; private set; }

    public Guid? ProjectId { get; private set; }

    public Guid? WebsiteId { get; private set; }

    /// <summary>Action Center item this task was created from (one open task per action).</summary>
    public Guid? SourceActionId { get; private set; }

    public decimal? EstimatedHours { get; private set; }

    public decimal SpentHours { get; private set; }

    /// <summary>Cost in the agency's currency (maintenance / project cost tracking).</summary>
    public decimal? Cost { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public bool IsClosed => Status is WorkItemStatus.Done or WorkItemStatus.Cancelled;

    public bool IsOverdue(DateOnly today) => !IsClosed && DueDate is { } due && due < today;

    public void LinkToAction(Guid actionId) => SourceActionId = actionId;

    public void SetLinks(Guid? projectId, Guid? websiteId)
    {
        ProjectId = projectId;
        WebsiteId = websiteId;
    }

    /// <summary>Applies the editable fields and returns one history entry per changed aspect.</summary>
    public IReadOnlyList<WorkItemChange> Apply(WorkItemValues values, DateTimeOffset now)
    {
        var changes = new List<WorkItemChange>();

        var title = values.Title.Trim();
        var description = string.IsNullOrWhiteSpace(values.Description) ? null : values.Description.Trim();
        if (title != Title || description != Description || values.Type != Type
            || values.EstimatedHours != EstimatedHours || values.Cost != Cost)
        {
            changes.Add(new WorkItemChange(WorkItemEventKind.Edited, null, null));
            Title = title;
            Description = description;
            Type = values.Type;
            EstimatedHours = values.EstimatedHours;
            Cost = values.Cost;
        }

        if (values.Priority != Priority)
        {
            changes.Add(new WorkItemChange(WorkItemEventKind.PriorityChanged, Priority.ToString(), values.Priority.ToString()));
            Priority = values.Priority;
        }

        if (values.Status != Status)
        {
            changes.Add(new WorkItemChange(WorkItemEventKind.StatusChanged, Status.ToString(), values.Status.ToString()));
            Status = values.Status;
            CompletedAtUtc = values.Status == WorkItemStatus.Done ? now : null;
        }

        if (values.AssigneeUserId != AssigneeUserId)
        {
            changes.Add(new WorkItemChange(WorkItemEventKind.Assigned, AssigneeUserId?.ToString(), values.AssigneeUserId?.ToString()));
            AssigneeUserId = values.AssigneeUserId;
        }

        if (values.DueDate != DueDate)
        {
            changes.Add(new WorkItemChange(WorkItemEventKind.DueDateChanged, Format(DueDate), Format(values.DueDate)));
            DueDate = values.DueDate;
        }

        return changes;
    }

    public void LogTime(decimal hours) => SpentHours += hours;

    private static string? Format(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

internal sealed record WorkItemValues(
    string Title,
    string? Description,
    WorkItemType Type,
    WorkItemStatus Status,
    WorkItemPriority Priority,
    Guid? AssigneeUserId,
    DateOnly? DueDate,
    decimal? EstimatedHours,
    decimal? Cost);

internal sealed record WorkItemChange(WorkItemEventKind Kind, string? OldValue, string? NewValue);

/// <summary>Immutable change-history / comment entry of a work item.</summary>
internal sealed class WorkItemEvent : Entity, ITenantOwned
{
    public const int ValueMaxLength = 100;
    public const int CommentMaxLength = 2000;

    private WorkItemEvent()
    {
    }

    public WorkItemEvent(Guid workItemId, WorkItemEventKind kind, Guid? actorUserId, DateTimeOffset atUtc, string? oldValue = null, string? newValue = null, string? comment = null, decimal? hours = null)
    {
        WorkItemId = workItemId;
        Kind = kind;
        ActorUserId = actorUserId;
        AtUtc = atUtc;
        OldValue = oldValue;
        NewValue = newValue;
        Comment = comment;
        Hours = hours;
    }

    public Guid AgencyId { get; private set; }

    public Guid WorkItemId { get; private set; }

    public WorkItemEventKind Kind { get; private set; }

    public Guid? ActorUserId { get; private set; }

    public DateTimeOffset AtUtc { get; private set; }

    public string? OldValue { get; private set; }

    public string? NewValue { get; private set; }

    public string? Comment { get; private set; }

    public decimal? Hours { get; private set; }
}
