namespace AgencyHub.Modules.Website.Contracts;

/// <summary>Read-only queries other modules may run against websites. Always scoped to the current tenant.</summary>
public interface IWebsiteDirectory
{
    Task<bool> AnyForProjectAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>Websites of the current agency. <paramref name="ids"/> null = all; unknown/foreign ids are skipped.</summary>
    Task<IReadOnlyList<WebsiteSummary>> GetSummariesAsync(IReadOnlyCollection<Guid>? ids, CancellationToken cancellationToken);
}

public sealed record WebsiteSummary(Guid Id, string Name, string Url, Guid ProjectId);

public sealed record MonitoringTarget(Guid WebsiteId, Guid AgencyId, string Name, string Url, string Host);

/// <summary>
/// PLATFORM-LEVEL (cross-tenant) source of monitoring targets. Only the Worker's scheduler may use it;
/// every check it triggers then runs in a scope whose tenant is the target's AgencyId.
/// </summary>
public interface IWebsiteMonitoringTargets
{
    /// <summary>All active websites of all agencies.</summary>
    Task<IReadOnlyList<MonitoringTarget>> ListActiveAsync(CancellationToken cancellationToken);
}
