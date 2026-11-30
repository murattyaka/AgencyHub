using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Monitoring.Domain;
using AgencyHub.Modules.Monitoring.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Monitoring.Application;

/// <summary>Akış Stüdyosu field "siteStatus": the site's state as workflows see it.</summary>
internal static class SiteAutomationData
{
    public const string Up = "Up";
    public const string Down = "Down";

    /// <returns>"Up" / "Down", or null while the state is still unknown.</returns>
    public static string? Status(SiteState state) => state switch
    {
        SiteState.Up => Up,
        SiteState.Down => Down,
        _ => null,
    };
}

/// <summary>
/// Live site state for workflows that continue after a wait or an approval, so "10 dakika sonra hâlâ erişilemiyorsa"
/// checks the site's state now, not at the time of the outage.
/// </summary>
internal sealed class SiteAutomationRefresher : IAutomationDataRefresher
{
    private readonly MonitoringModuleDbContext _db;

    public SiteAutomationRefresher(MonitoringModuleDbContext db, string eventType)
    {
        _db = db;
        EventType = eventType;
    }

    public string EventType { get; }

    public async Task<IReadOnlyDictionary<string, string?>?> RefreshAsync(IReadOnlyDictionary<string, string?> data, CancellationToken cancellationToken)
    {
        if (!data.TryGetValue("websiteId", out var raw) || !Guid.TryParse(raw, out var websiteId))
        {
            return null;
        }

        var state = await _db.Sites.AsNoTracking().Where(s => s.WebsiteId == websiteId).Select(s => (SiteState?)s.State).SingleOrDefaultAsync(cancellationToken);
        if (state is null)
        {
            return null; // no longer monitored
        }

        return SiteAutomationData.Status(state.Value) is { } status
            ? new Dictionary<string, string?> { ["siteStatus"] = status }
            : new Dictionary<string, string?>();
    }
}
