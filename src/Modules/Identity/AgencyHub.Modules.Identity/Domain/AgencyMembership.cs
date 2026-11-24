using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Identity.Domain;

/// <summary>Links a user to an agency with a role. Tenant-owned: AgencyId is assigned by the persistence layer.</summary>
internal sealed class AgencyMembership : Entity, ITenantOwned, IAuditableEntity
{
    private AgencyMembership()
    {
    }

    public AgencyMembership(Guid userId, AgencyRole role)
    {
        UserId = userId;
        Role = role;
        IsActive = true;
    }

    public Guid AgencyId { get; private set; }

    public Guid UserId { get; private set; }

    public AgencyRole Role { get; private set; }

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;

    public void ChangeRole(AgencyRole role) => Role = role;
}

/// <summary>Authorization rules for changing another member of the same agency. Pure; unit tested.</summary>
internal static class MembershipPolicy
{
    /// <summary>Returns null when allowed, otherwise the reason (shown to the client).</summary>
    public static string? CheckChange(
        Guid actorUserId,
        AgencyRole actorRole,
        AgencyMembership target,
        AgencyRole? newRole,
        bool deactivate,
        int activeOwnerCount)
    {
        if (actorRole is not (AgencyRole.Owner or AgencyRole.Admin))
        {
            return "Only owners and admins can manage members.";
        }

        if (target.UserId == actorUserId)
        {
            return "You cannot change your own role or deactivate yourself.";
        }

        if (actorRole == AgencyRole.Admin && (target.Role == AgencyRole.Owner || newRole == AgencyRole.Owner))
        {
            return "Only an owner can manage owners.";
        }

        var removesOwner = target.Role == AgencyRole.Owner && target.IsActive
            && (deactivate || (newRole is { } role && role != AgencyRole.Owner));
        if (removesOwner && activeOwnerCount <= 1)
        {
            return "The agency must keep at least one active owner.";
        }

        return null;
    }

    /// <summary>Admins may invite anyone except owners; owners may invite any role.</summary>
    public static bool CanInvite(AgencyRole actorRole, AgencyRole invitedRole) =>
        actorRole == AgencyRole.Owner || (actorRole == AgencyRole.Admin && invitedRole != AgencyRole.Owner);
}
