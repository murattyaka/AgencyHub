namespace AgencyHub.Modules.Work.Contracts;

/// <summary>Read access to tasks for other modules (custom field values, ADR-046). Current tenant only.</summary>
public interface IWorkItemDirectory
{
    Task<bool> ExistsAsync(Guid taskId, CancellationToken cancellationToken);
}
