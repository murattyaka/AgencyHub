namespace AgencyHub.Modules.Identity.Contracts;

/// <summary>Role of a user inside one agency. Stored as string; do not renumber.</summary>
public enum AgencyRole
{
    Owner = 1,
    Admin = 2,
    Member = 3,
    Viewer = 4,
}

/// <summary>Claim types issued in access tokens. Consumers must use these constants, never literals.</summary>
public static class IdentityClaimTypes
{
    public const string UserId = "sub";
    public const string AgencyId = "agency_id";
    public const string Role = "role";
}

/// <summary>Authorization policy names. Every business endpoint requires at least <see cref="AgencyMember"/> (fallback policy).</summary>
public static class AuthorizationPolicies
{
    /// <summary>Authenticated and bound to an agency (token carries agency_id).</summary>
    public const string AgencyMember = "AgencyMember";

    /// <summary>May create and edit agency data: Owner, Admin or Member (not Viewer).</summary>
    public const string AgencyEditor = "AgencyEditor";

    /// <summary>Owner or Admin of the current agency: settings, deletions, user management.</summary>
    public const string AgencyAdmin = "AgencyAdmin";
}

public sealed record AgencyMemberContact(Guid UserId, string Email, string DisplayName, AgencyRole Role);

/// <summary>Read-only member queries for other modules (e.g. notification recipients). Tenant-scoped.</summary>
public interface IAgencyMemberDirectory
{
    /// <summary>Active Owner and Admin members of the current agency.</summary>
    Task<IReadOnlyList<AgencyMemberContact>> GetAdministratorsAsync(CancellationToken cancellationToken);

    /// <summary>All active members of the current agency (e.g. task assignees).</summary>
    Task<IReadOnlyList<AgencyMemberContact>> GetActiveMembersAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Name of the current agency, for texts such as invitation e-mails. Implemented by the Agency module
/// (dependency inversion: Identity must not reference Agency, which already depends on Identity contracts).
/// </summary>
/// <summary>
/// Platform-level list of active agencies for Worker jobs that run per agency (implemented by the Agency module).
/// Returns ids only; callers set the tenant before touching agency data.
/// </summary>
public interface IActiveAgencyDirectory
{
    Task<IReadOnlyList<Guid>> ListActiveAgencyIdsAsync(CancellationToken cancellationToken);
}

public interface IAgencyNameProvider
{
    Task<string?> GetCurrentAgencyNameAsync(CancellationToken cancellationToken);
}

public sealed record CreateAgencyUserRequest(string Email, string DisplayName, string Password, AgencyRole Role);

/// <summary>
/// Used by other modules (e.g. Agency registration, user invitations) to create users.
/// Must be called inside a scope whose tenant is set; the membership is created for that tenant.
/// </summary>
public interface IIdentityProvisioning
{
    /// <returns>The new user's id.</returns>
    /// <remarks>
    /// Throws FluentValidation.ValidationException for invalid input (email, display name, weak password)
    /// and <see cref="SharedKernel.Errors.ConflictException"/> when a user with the same email already exists.
    /// </remarks>
    Task<Guid> CreateUserWithMembershipAsync(CreateAgencyUserRequest request, CancellationToken cancellationToken);
}
