using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Actions.Domain;
using AgencyHub.Modules.Actions.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Actions.Application;

/// <summary>Tenant-scoped (query filter) read/transition access for other modules.</summary>
internal sealed class ActionDirectory : IActionDirectory
{
    private readonly ActionsModuleDbContext _db;
    private readonly TimeProvider _timeProvider;

    public ActionDirectory(ActionsModuleDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    public Task<ActionReference?> FindAsync(Guid actionId, CancellationToken cancellationToken) =>
        _db.Actions.AsNoTracking()
            .Where(a => a.Id == actionId)
            .Select(a => new ActionReference(a.Id, a.WebsiteId, a.Source, a.Severity, a.Title, a.Evidence, a.Recommendation, a.EstimatedEffort))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task MarkInProgressAsync(Guid actionId, CancellationToken cancellationToken)
    {
        var action = await _db.Actions.SingleOrDefaultAsync(a => a.Id == actionId, cancellationToken);
        if (action is { Status: ActionStatus.Open })
        {
            action.ChangeStatus(ActionStatus.InProgress, _timeProvider.GetUtcNow());
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<IReadOnlyList<ActionReference>> ListOpenAsync(int max, CancellationToken cancellationToken) =>
        await _db.Actions.AsNoTracking()
            .Where(a => a.Status == ActionStatus.Open || a.Status == ActionStatus.InProgress)
            .OrderBy(a => a.Severity == FindingSeverity.Critical ? 1
                : a.Severity == FindingSeverity.High ? 2
                : a.Severity == FindingSeverity.Medium ? 3
                : 4)
            .ThenByDescending(a => a.LastDetectedAtUtc)
            .Take(Math.Clamp(max, 1, 500))
            .Select(a => new ActionReference(a.Id, a.WebsiteId, a.Source, a.Severity, a.Title, a.Evidence, a.Recommendation, a.EstimatedEffort))
            .ToListAsync(cancellationToken);
}
