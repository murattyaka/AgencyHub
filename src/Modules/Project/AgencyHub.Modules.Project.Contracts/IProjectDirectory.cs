namespace AgencyHub.Modules.Project.Contracts;

/// <summary>Read-only queries other modules may run against projects. Always scoped to the current tenant.</summary>
public interface IProjectDirectory
{
    /// <summary>False for unknown ids and for projects of other agencies.</summary>
    Task<bool> ExistsAsync(Guid projectId, CancellationToken cancellationToken);

    Task<bool> AnyForClientAsync(Guid clientId, CancellationToken cancellationToken);

    /// <summary>Names of the given projects of the current agency; unknown/foreign ids are skipped.</summary>
    Task<IReadOnlyDictionary<Guid, string>> GetNamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>Projects of one client of the current agency.</summary>
    Task<IReadOnlyList<ProjectSummary>> ListForClientAsync(Guid clientId, CancellationToken cancellationToken);
}

/// <summary>Project status is "Active", "Completed" or "Archived".</summary>
public sealed record ProjectSummary(Guid Id, string Name, string Status, DateTimeOffset CreatedAtUtc);
