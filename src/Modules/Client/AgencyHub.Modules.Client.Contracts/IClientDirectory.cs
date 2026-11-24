namespace AgencyHub.Modules.Client.Contracts;

/// <summary>Read-only queries other modules may run against clients. Always scoped to the current tenant.</summary>
public interface IClientDirectory
{
    /// <summary>False for unknown ids and for clients of other agencies (indistinguishable by design).</summary>
    Task<bool> ExistsAsync(Guid clientId, CancellationToken cancellationToken);

    /// <summary>Clients of the current agency. <paramref name="ids"/> null = all; unknown/foreign ids are skipped.</summary>
    Task<IReadOnlyList<ClientSummary>> GetSummariesAsync(IReadOnlyCollection<Guid>? ids, CancellationToken cancellationToken);
}

public sealed record ClientSummary(Guid Id, string Name, string? ContactName, string? ContactEmail, string? Notes, bool IsActive, DateTimeOffset CreatedAtUtc);

/// <summary>Creates clients on behalf of other modules (e.g. a CRM lead that was won). Tenant-scoped.</summary>
public interface IClientProvisioning
{
    /// <returns>The new client's id. Throws FluentValidation.ValidationException for invalid input.</returns>
    Task<Guid> CreateAsync(string name, string? contactName, string? contactEmail, string? notes, CancellationToken cancellationToken);
}

/// <summary>
/// Implemented by modules that reference clients (e.g. CRM). Deleting a client is refused while any implementation
/// reports a blocking reference, so no module is left with orphaned data.
/// </summary>
public interface IClientReferenceCheck
{
    /// <returns>Null when nothing blocks deletion, otherwise a short reason.</returns>
    Task<string?> FindBlockingReferenceAsync(Guid clientId, CancellationToken cancellationToken);
}
