using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Actions.Domain;
using AgencyHub.Modules.Actions.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Actions.Application;

internal sealed class FindingSink : IFindingSink
{
    private readonly ActionsModuleDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly TimeProvider _timeProvider;

    public FindingSink(ActionsModuleDbContext db, ITenantContext tenantContext, TimeProvider timeProvider)
    {
        _db = db;
        _tenantContext = tenantContext;
        _timeProvider = timeProvider;
    }

    public async Task SyncAsync(Guid websiteId, string source, IReadOnlyCollection<Finding> currentFindings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(currentFindings);
        if (!_tenantContext.HasTenant)
        {
            throw new TenantIsolationException("Findings can only be reported inside a tenant scope.");
        }

        var now = _timeProvider.GetUtcNow();
        var existing = await _db.Actions
            .Where(a => a.WebsiteId == websiteId && a.Source == source && a.Status != ActionStatus.Resolved)
            .ToListAsync(cancellationToken);

        var byRule = existing.ToDictionary(a => a.RuleKey, StringComparer.Ordinal);
        var currentRules = new HashSet<string>(StringComparer.Ordinal);

        foreach (var finding in currentFindings)
        {
            if (!currentRules.Add(finding.RuleKey))
            {
                continue; // one action per rule and website
            }

            if (byRule.TryGetValue(finding.RuleKey, out var action))
            {
                action.Refresh(finding, now);
            }
            else
            {
                _db.Actions.Add(new ActionItem(websiteId, source, finding, now));
            }
        }

        foreach (var action in existing.Where(a => !currentRules.Contains(a.RuleKey)))
        {
            action.ResolveAutomatically(now);
        }

        await _db.SaveChangesAsync(cancellationToken);
    }
}
