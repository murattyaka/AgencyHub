using AgencyHub.Modules.Identity.Domain;
using AgencyHub.Modules.Identity.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using FluentValidation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using AgencyHub.SharedKernel;

namespace AgencyHub.Modules.Identity.Application;

internal sealed record MfaStatusResponse(bool Enabled, int RecoveryCodesRemaining);

internal sealed record MfaSetupResponse(string Secret, string OtpauthUri);

internal sealed record MfaCodeRequest(string Code);

internal sealed record DisableMfaRequest(string Password, string Code);

internal sealed record RecoveryCodesResponse(IReadOnlyList<string> RecoveryCodes);

internal sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

internal sealed record UpdateProfileRequest(string DisplayName);

internal sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty().MaximumLength(PasswordPolicy.MaximumLength);
        RuleFor(x => x.NewPassword)
            .NotEmpty()
            .MinimumLength(PasswordPolicy.MinimumLength)
            .MaximumLength(PasswordPolicy.MaximumLength)
            .NotEqual(x => x.CurrentPassword).WithMessage("The new password must differ from the current one.");
    }
}

internal sealed class UpdateProfileRequestValidator : AbstractValidator<UpdateProfileRequest>
{
    public UpdateProfileRequestValidator()
    {
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(User.DisplayNameMaxLength);
    }
}

/// <summary>Self-service account security for the signed-in user: profile, password, two-factor authentication.</summary>
/// <remarks>
/// Every operation that could lock the owner out or weaken the account (password change, disabling 2FA,
/// new recovery codes) re-verifies a secret. Wrong secrets count towards the sign-in lockout.
/// </remarks>
internal sealed partial class AccountService
{
    public const string Issuer = ProductInfo.Name;

    private readonly IdentityModuleDbContext _db;
    private readonly SecondFactor _secondFactor;
    private readonly AuthService _auth;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly IValidator<ChangePasswordRequest> _passwordValidator;
    private readonly IValidator<UpdateProfileRequest> _profileValidator;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AccountService> _logger;

    public AccountService(
        IdentityModuleDbContext db,
        SecondFactor secondFactor,
        AuthService auth,
        IPasswordHasher<User> passwordHasher,
        IValidator<ChangePasswordRequest> passwordValidator,
        IValidator<UpdateProfileRequest> profileValidator,
        TimeProvider timeProvider,
        ILogger<AccountService> logger)
    {
        _db = db;
        _secondFactor = secondFactor;
        _auth = auth;
        _passwordHasher = passwordHasher;
        _passwordValidator = passwordValidator;
        _profileValidator = profileValidator;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<MfaStatusResponse> GetMfaStatusAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await FindUserAsync(userId, cancellationToken);
        var remaining = user.MfaEnabled
            ? await _db.RecoveryCodes.CountAsync(c => c.UserId == userId && c.UsedAtUtc == null, cancellationToken)
            : 0;
        return new MfaStatusResponse(user.MfaEnabled, remaining);
    }

    public async Task<MfaSetupResponse> BeginMfaSetupAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await FindUserAsync(userId, cancellationToken);
        if (user.MfaEnabled)
        {
            throw new ConflictException("Two-factor authentication is already enabled.");
        }

        var secret = Totp.GenerateSecret();
        user.BeginMfaSetup(_secondFactor.Protect(secret));
        await _db.SaveChangesAsync(cancellationToken);

        return new MfaSetupResponse(Totp.ToBase32(secret), Totp.BuildUri(Issuer, user.Email, secret));
    }

    public async Task<RecoveryCodesResponse> EnableMfaAsync(Guid userId, MfaCodeRequest request, CancellationToken cancellationToken)
    {
        var user = await FindUserAsync(userId, cancellationToken);
        if (user.MfaEnabled)
        {
            throw new ConflictException("Two-factor authentication is already enabled.");
        }

        var secret = _secondFactor.Unprotect(user.PendingMfaSecretProtected)
            ?? throw new BusinessRuleException("Start the two-factor setup first.");

        if (!Totp.TryVerify(secret, request.Code, _timeProvider.GetUtcNow(), lastUsedStep: null, out var step))
        {
            throw new BusinessRuleException("The code is not valid. Check the time on your phone and try again.");
        }

        user.EnableMfa(step);
        var codes = await _secondFactor.ReplaceRecoveryCodesAsync(userId, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        LogMfaEnabled(_logger, userId);
        return new RecoveryCodesResponse(codes);
    }

    public async Task DisableMfaAsync(Guid userId, DisableMfaRequest request, CancellationToken cancellationToken)
    {
        var user = await FindUserAsync(userId, cancellationToken);
        if (!user.MfaEnabled)
        {
            return;
        }

        await VerifyPasswordAsync(user, request.Password, cancellationToken);
        await VerifyCodeAsync(user, request.Code, cancellationToken);

        user.DisableMfa();
        await _secondFactor.RemoveRecoveryCodesAsync(userId, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        LogMfaDisabled(_logger, userId);
    }

    public async Task<RecoveryCodesResponse> RegenerateRecoveryCodesAsync(Guid userId, MfaCodeRequest request, CancellationToken cancellationToken)
    {
        var user = await FindUserAsync(userId, cancellationToken);
        if (!user.MfaEnabled)
        {
            throw new BusinessRuleException("Two-factor authentication is not enabled.");
        }

        await VerifyCodeAsync(user, request.Code, cancellationToken);
        var codes = await _secondFactor.ReplaceRecoveryCodesAsync(userId, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        return new RecoveryCodesResponse(codes);
    }

    /// <summary>Changes the password and signs the user out everywhere (all refresh tokens are revoked).</summary>
    public async Task ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        await _passwordValidator.ValidateAndThrowAsync(request, cancellationToken);
        var user = await FindUserAsync(userId, cancellationToken);
        if (string.Equals(request.NewPassword, user.Email, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException("Password must not be the same as the email address.");
        }

        await VerifyPasswordAsync(user, request.CurrentPassword, cancellationToken);

        user.SetPasswordHash(_passwordHasher.HashPassword(user, request.NewPassword));
        await _auth.RevokeAllSessionsAsync(userId, RefreshTokenRevocationReason.AccessRevoked, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        LogPasswordChanged(_logger, userId);
    }

    public async Task UpdateProfileAsync(Guid userId, UpdateProfileRequest request, CancellationToken cancellationToken)
    {
        await _profileValidator.ValidateAndThrowAsync(request, cancellationToken);
        var user = await FindUserAsync(userId, cancellationToken);
        user.Rename(request.DisplayName);
        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<User> FindUserAsync(Guid userId, CancellationToken cancellationToken) =>
        await _db.Users.SingleOrDefaultAsync(u => u.Id == userId && u.IsActive, cancellationToken)
        ?? throw new AuthenticationFailedException();

    private async Task VerifyPasswordAsync(User user, string? password, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        if (user.IsLockedOut(now))
        {
            throw new BusinessRuleException("Too many failed attempts. Try again later.");
        }

        if (string.IsNullOrEmpty(password) || password.Length > PasswordPolicy.MaximumLength
            || _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password) == PasswordVerificationResult.Failed)
        {
            user.RegisterFailedSignIn(now, AuthService.MaxFailedSignInAttempts, AuthService.LockoutDuration);
            await _db.SaveChangesAsync(cancellationToken);
            throw new BusinessRuleException("The current password is not correct.");
        }
    }

    private async Task VerifyCodeAsync(User user, string? code, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        if (user.IsLockedOut(now))
        {
            throw new BusinessRuleException("Too many failed attempts. Try again later.");
        }

        if (!await _secondFactor.VerifyAsync(user, code, now, cancellationToken))
        {
            user.RegisterFailedSignIn(now, AuthService.MaxFailedSignInAttempts, AuthService.LockoutDuration);
            await _db.SaveChangesAsync(cancellationToken);
            throw new BusinessRuleException("The code is not valid.");
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "SECURITY: two-factor authentication enabled for user {UserId}")]
    private static partial void LogMfaEnabled(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "SECURITY: two-factor authentication disabled for user {UserId}")]
    private static partial void LogMfaDisabled(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "SECURITY: password changed for user {UserId}; all sessions revoked")]
    private static partial void LogPasswordChanged(ILogger logger, Guid userId);
}
