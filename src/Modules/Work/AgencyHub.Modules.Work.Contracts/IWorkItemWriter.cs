namespace AgencyHub.Modules.Work.Contracts;

public enum AutomatedTaskPriority
{
    Low = 1,
    Medium = 2,
    High = 3,
    Urgent = 4,
}

/// <param name="Title">Task title (trimmed and cut to the task title limit).</param>
/// <param name="Description">Optional details (cut to the description limit).</param>
/// <param name="Priority">Task priority.</param>
/// <param name="AssigneeUserId">Active non-viewer member of the agency, or null.</param>
/// <param name="DueDate">Optional due date.</param>
/// <param name="WebsiteId">Optional website link; ignored when the website no longer exists.</param>
/// <param name="Origin">Plain-text note written to the task history, e.g. "Akış: Site çökünce görev aç".</param>
public sealed record AutomatedTask(
    string Title,
    string? Description,
    AutomatedTaskPriority Priority,
    Guid? AssigneeUserId,
    DateOnly? DueDate,
    Guid? WebsiteId,
    string Origin);

/// <summary>Creates tasks on behalf of other modules. Tenant-scoped; the assignee is notified by e-mail.</summary>
public interface IWorkItemWriter
{
    /// <returns>Id of the new task. An assignee who is no longer an active member raises a business-rule error.</returns>
    Task<Guid> CreateAsync(AutomatedTask task, CancellationToken cancellationToken);
}
