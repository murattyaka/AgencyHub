using System.Security.Cryptography;
using AgencyHub.Modules.Identity.Domain;
using AgencyHub.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Identity.Application;

/// <summary>Encrypts TOTP secrets and verifies second-factor codes (authenticator code or recovery code).</summary>
internal sealed class SecondFactor
{
    private const string SecretPurpose = "AgencyHub.Identity.TotpSecret.v1";

    private readonly IDataProtector _protector;
    private readonly IdentityModuleDbContext _db;

    public SecondFactor(IDataProtectionProvider dataProtection, IdentityModuleDbContext db)
    {
        _protector = dataProtection.CreateProtector(SecretPurpose);
        _db = db;
    }

    public string Protect(byte[] secret) => _protector.Protect(Convert.ToBase64String(secret));

    public byte[]? Unprotect(string? protectedSecret)
    {
        if (string.IsNullOrEmpty(protectedSecret))
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(_protector.Unprotect(protectedSecret));
        }
        catch (CryptographicException)
        {
            // Key ring lost or rotated out: the user must use a recovery code.
            return null;
        }
    }

    /// <summary>
    /// Checks an authenticator code first, then a recovery code. A successful check updates the user
    /// (replay step) or marks the recovery code as used; the caller saves the changes.
    /// </summary>
    public async Task<bool> VerifyAsync(User user, string? code, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!user.MfaEnabled)
        {
            return false;
        }

        var secret = Unprotect(user.MfaSecretProtected);
        if (secret is not null && Totp.TryVerify(secret, code, now, user.MfaLastUsedStep, out var step))
        {
            user.RecordMfaStep(step);
            return true;
        }

        var recovery = RecoveryCodes.Normalize(code);
        if (recovery is null)
        {
            return false;
        }

        var hash = RecoveryCodes.Hash(recovery);
        var stored = await _db.RecoveryCodes
            .SingleOrDefaultAsync(c => c.UserId == user.Id && c.CodeHash == hash && c.UsedAtUtc == null, cancellationToken);
        if (stored is null)
        {
            return false;
        }

        stored.MarkUsed(now);
        return true;
    }

    /// <summary>Replaces all recovery codes of the user; returns the plain codes (shown once).</summary>
    public async Task<IReadOnlyList<string>> ReplaceRecoveryCodesAsync(Guid userId, CancellationToken cancellationToken)
    {
        await RemoveRecoveryCodesAsync(userId, cancellationToken);

        var codes = RecoveryCodes.Generate();
        foreach (var code in codes)
        {
            _db.RecoveryCodes.Add(new UserRecoveryCode(userId, RecoveryCodes.Hash(RecoveryCodes.Normalize(code)!)));
        }

        return codes;
    }

    /// <summary>
    /// Tracked removal (not ExecuteDelete): it is saved atomically with the caller's other changes, and a code
    /// that was just marked as used in the same unit of work is deleted instead of updated.
    /// </summary>
    public async Task RemoveRecoveryCodesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var existing = await _db.RecoveryCodes.Where(c => c.UserId == userId).ToListAsync(cancellationToken);
        _db.RecoveryCodes.RemoveRange(existing);
    }
}
