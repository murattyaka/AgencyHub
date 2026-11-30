using System.Globalization;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Crm.Domain;
using AgencyHub.Modules.Crm.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Crm.Application;

/// <summary>Lead fields shared by the "lead created" event and the live refresh after a wait or an approval.</summary>
internal static class LeadAutomationData
{
    /// <summary>The lead as it is right now: status, estimated value and owner can all change while a run waits.</summary>
    public static Dictionary<string, string?> Live(Lead lead) => new()
    {
        ["leadStatus"] = lead.Status.ToString(),
        ["estimatedValue"] = lead.EstimatedValue?.ToString("0.##", CultureInfo.InvariantCulture),
        ["ownerUserId"] = lead.OwnerUserId?.ToString(),
    };
}

/// <summary>Live lead values for workflows that continue after a wait or an approval ("still not contacted after 2 days").</summary>
internal sealed class LeadAutomationRefresher : IAutomationDataRefresher
{
    private readonly CrmModuleDbContext _db;

    public LeadAutomationRefresher(CrmModuleDbContext db) => _db = db;

    public string EventType => AutomationEventTypes.LeadCreated;

    public async Task<IReadOnlyDictionary<string, string?>?> RefreshAsync(IReadOnlyDictionary<string, string?> data, CancellationToken cancellationToken)
    {
        if (!data.TryGetValue("leadId", out var raw) || !Guid.TryParse(raw, out var leadId))
        {
            return null;
        }

        var lead = await _db.Leads.AsNoTracking().SingleOrDefaultAsync(l => l.Id == leadId, cancellationToken);
        return lead is null ? null : LeadAutomationData.Live(lead);
    }
}
