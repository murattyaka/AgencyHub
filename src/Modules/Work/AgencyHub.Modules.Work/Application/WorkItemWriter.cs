using AgencyHub.Modules.Work.Contracts;

namespace AgencyHub.Modules.Work.Application;

/// <summary>Contract adapter: other modules create tasks through the same rules as the API.</summary>
internal sealed class WorkItemWriter : IWorkItemWriter
{
    private readonly WorkService _service;

    public WorkItemWriter(WorkService service) => _service = service;

    public Task<Guid> CreateAsync(AutomatedTask task, CancellationToken cancellationToken) =>
        _service.CreateAutomatedAsync(task, cancellationToken);
}

/// <summary>Contract adapter: task existence for custom field values (tenant filter applies).</summary>
internal sealed class WorkItemDirectory : IWorkItemDirectory
{
    private readonly Infrastructure.WorkModuleDbContext _db;

    public WorkItemDirectory(Infrastructure.WorkModuleDbContext db) => _db = db;

    public Task<bool> ExistsAsync(Guid taskId, CancellationToken cancellationToken) =>
        Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(_db.Items, i => i.Id == taskId, cancellationToken);
}
