using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Identity.Domain;

/// <summary>
/// An e-mail invitation to join an agency. Only the SHA-256 hash of the token is stored; the token travels
/// once, in the e-mail link (URL fragment, so it never reaches server logs).
/// </summary>
internal sealed class Invitation : Entity, ITenantOwned, IAuditableEntity
{
    public const int AgencyNameMaxLength = 200;
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private Invitation()
    {
    }

    public Invitation(string email, AgencyRole role, string agencyName, string tokenHash, Guid invitedByUserId, DateTimeOffset now)
    {
        Email = email.Trim();
        NormalizedEmail = User.NormalizeEmail(email);
        Role = role;
        AgencyName = agencyName.Length > AgencyNameMaxLength ? agencyName[..AgencyNameMaxLength] : agencyName;
        TokenHash = tokenHash;
        InvitedByUserId = invitedByUserId;
        ExpiresAtUtc = now.Add(Lifetime);
    }

    public Guid AgencyId { get; private set; }

    public string Email { get; private set; } = string.Empty;

    public string NormalizedEmail { get; private set; } = string.Empty;

    public AgencyRole Role { get; private set; }

    /// <summary>Snapshot shown on the (anonymous) acceptance page, which cannot query the Agency module.</summary>
    public string AgencyName { get; private set; } = string.Empty;

    public string TokenHash { get; private set; } = string.Empty;

    public Guid InvitedByUserId { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    public DateTimeOffset? AcceptedAtUtc { get; private set; }

    public Guid? AcceptedUserId { get; private set; }

    public DateTimeOffset? RevokedAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public bool IsPending(DateTimeOffset now) => AcceptedAtUtc is null && RevokedAtUtc is null && ExpiresAtUtc > now;

    public void Revoke(DateTimeOffset now) => RevokedAtUtc ??= now;

    public void Accept(Guid userId, DateTimeOffset now)
    {
        if (!IsPending(now))
        {
            throw new InvalidOperationException("The invitation is no longer valid.");
        }

        AcceptedAtUtc = now;
        AcceptedUserId = userId;
    }
}
