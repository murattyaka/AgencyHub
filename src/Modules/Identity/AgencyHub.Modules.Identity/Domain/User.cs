using AgencyHub.SharedKernel.Domain;

namespace AgencyHub.Modules.Identity.Domain;

/// <summary>A person who can sign in. Not tenant-owned: one user may belong to several agencies.</summary>
internal sealed class User : Entity, IAuditableEntity
{
    public const int EmailMaxLength = 256;
    public const int DisplayNameMaxLength = 100;

    private User()
    {
    }

    public User(string email, string displayName)
    {
        Email = email.Trim();
        NormalizedEmail = NormalizeEmail(email);
        DisplayName = displayName.Trim();
        IsActive = true;
    }

    public string Email { get; private set; } = string.Empty;

    public string NormalizedEmail { get; private set; } = string.Empty;

    public string DisplayName { get; private set; } = string.Empty;

    public string PasswordHash { get; private set; } = string.Empty;

    public bool IsActive { get; private set; }

    public int AccessFailedCount { get; private set; }

    public DateTimeOffset? LockoutEndUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public static string NormalizeEmail(string email) => email.Trim().ToUpperInvariant();

    public bool IsLockedOut(DateTimeOffset now) => LockoutEndUtc is { } end && end > now;

    public bool CanSignIn(DateTimeOffset now) => IsActive && !IsLockedOut(now);

    public void SetPasswordHash(string passwordHash) => PasswordHash = passwordHash;

    public void RegisterFailedSignIn(DateTimeOffset now, int maxFailedAttempts, TimeSpan lockoutDuration)
    {
        AccessFailedCount++;
        if (AccessFailedCount >= maxFailedAttempts)
        {
            LockoutEndUtc = now.Add(lockoutDuration);
            AccessFailedCount = 0;
        }
    }

    public void RegisterSuccessfulSignIn()
    {
        AccessFailedCount = 0;
        LockoutEndUtc = null;
    }

    // ---- Two-factor authentication (TOTP, RFC 6238) --------------------------------------------
    // Secrets are stored encrypted (ASP.NET Core Data Protection); only the protected form lives here.

    public const int ProtectedSecretMaxLength = 512;

    public bool MfaEnabled { get; private set; }

    public string? MfaSecretProtected { get; private set; }

    /// <summary>Secret created by "setup" and not yet confirmed with a code. Never used for sign-in.</summary>
    public string? PendingMfaSecretProtected { get; private set; }

    /// <summary>Last accepted TOTP time step: the same code cannot be used twice (replay protection).</summary>
    public long? MfaLastUsedStep { get; private set; }

    public void BeginMfaSetup(string protectedSecret)
    {
        if (MfaEnabled)
        {
            throw new InvalidOperationException("Two-factor authentication is already enabled.");
        }

        PendingMfaSecretProtected = protectedSecret;
    }

    public void EnableMfa(long confirmedStep)
    {
        MfaSecretProtected = PendingMfaSecretProtected ?? throw new InvalidOperationException("No pending two-factor setup.");
        PendingMfaSecretProtected = null;
        MfaEnabled = true;
        MfaLastUsedStep = confirmedStep;
    }

    public void DisableMfa()
    {
        MfaEnabled = false;
        MfaSecretProtected = null;
        PendingMfaSecretProtected = null;
        MfaLastUsedStep = null;
    }

    public void RecordMfaStep(long step) => MfaLastUsedStep = step;

    public void Rename(string displayName) => DisplayName = displayName.Trim();
}

/// <summary>Single-use backup code for two-factor sign-in. Only the SHA-256 hash is stored.</summary>
internal sealed class UserRecoveryCode : Entity
{
    public const int CodeHashLength = 64;

    private UserRecoveryCode()
    {
    }

    public UserRecoveryCode(Guid userId, string codeHash)
    {
        UserId = userId;
        CodeHash = codeHash;
    }

    public Guid UserId { get; private set; }

    public string CodeHash { get; private set; } = string.Empty;

    public DateTimeOffset? UsedAtUtc { get; private set; }

    public void MarkUsed(DateTimeOffset now) => UsedAtUtc = now;
}
