using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Work.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Work.Application;

/// <summary>Live task values for workflows that continue after a wait or an approval (e.g. the task was reopened meanwhile).</summary>
internal sealed class TaskAutomationRefresher : IAutomationDataRefresher
{
    private readonly WorkModuleDbContext _db;

    public TaskAutomationRefresher(WorkModuleDbContext db) => _db = db;

    public string EventType => AutomationEventTypes.TaskCompleted;

    public async Task<IReadOnlyDictionary<string, string?>?> RefreshAsync(IReadOnlyDictionary<string, string?> data, CancellationToken cancellationToken)
    {
        if (!data.TryGetValue("taskId", out var raw) || !Guid.TryParse(raw, out var taskId))
        {
            return null;
        }

        var task = await _db.Items.AsNoTracking().SingleOrDefaultAsync(i => i.Id == taskId, cancellationToken);
        return task is null
            ? null
            : new Dictionary<string, string?>
            {
                ["taskStatus"] = task.Status.ToString(),
                ["priority"] = task.Priority.ToString(),
                ["taskTitle"] = task.Title,
            };
    }
}
