using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Identity.Domain;
using AgencyHub.Modules.Identity.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Security;
using AgencyHub.SharedKernel.Tenancy;
using FluentValidation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AgencyHub.SharedKernel;

namespace AgencyHub.Modules.Identity.Application;

internal sealed record MemberResponse(
    Guid UserId,
    string Email,
    string DisplayName,
    AgencyRole Role,
    bool IsActive,
    bool MfaEnabled,
    DateTimeOffset JoinedAtUtc,
    bool IsCurrentUser);

internal sealed record InvitationResponse(Guid Id, string Email, AgencyRole Role, DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc);

internal sealed record InviteMemberRequest(string Email, AgencyRole Role);

internal sealed record ChangeRoleRequest(AgencyRole Role);

internal sealed record InvitationTokenRequest(string Token);

internal sealed record InvitationPreviewResponse(string AgencyName, string Email, AgencyRole Role, bool HasAccount, DateTimeOffset ExpiresAtUtc);

/// <param name="Token">The token from the e-mailed link.</param>
/// <param name="DisplayName">Required for a new account; ignored when the e-mail already has an account.</param>
/// <param name="Password">New account: the new password. Existing account: its current password (proves ownership).</param>
internal sealed record AcceptInvitationRequest(string Token, string? DisplayName, string Password);


internal sealed class InviteMemberRequestValidator : AbstractValidator<InviteMemberRequest>
{
    public InviteMemberRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(User.EmailMaxLength);
        RuleFor(x => x.Role).IsInEnum();
    }
}

/// <summary>Agency member administration (Owner/Admin) and the invitation flow.</summary>
internal sealed partial class MemberService
{
    private const int MaxTokenLength = 128;

    private readonly IdentityModuleDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly ITenantContext _tenantContext;
    private readonly ITenantContextSetter _tenantContextSetter;
    private readonly IAgencyNameProvider _agencyNames;
    private readonly IEmailSender _email;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly IValidator<InviteMemberRequest> _inviteValidator;
    private readonly IValidator<CreateAgencyUserRequest> _newUserValidator;
    private readonly IOptions<WebClientOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MemberService> _logger;

    public MemberService(
        IdentityModuleDbContext db,
        ICurrentUser currentUser,
        ITenantContext tenantContext,
        ITenantContextSetter tenantContextSetter,
        IAgencyNameProvider agencyNames,
        IEmailSender email,
        IPasswordHasher<User> passwordHasher,
        IValidator<InviteMemberRequest> inviteValidator,
        IValidator<CreateAgencyUserRequest> newUserValidator,
        IOptions<WebClientOptions> options,
        TimeProvider timeProvider,
        ILogger<MemberService> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _tenantContext = tenantContext;
        _tenantContextSetter = tenantContextSetter;
        _agencyNames = agencyNames;
        _email = email;
        _passwordHasher = passwordHasher;
        _inviteValidator = inviteValidator;
        _newUserValidator = newUserValidator;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    // ---- Members ----------------------------------------------------------------------------------

    public async Task<IReadOnlyList<MemberResponse>> ListMembersAsync(CancellationToken cancellationToken)
    {
        var me = _currentUser.UserId;

        // Memberships are tenant-filtered; Users are global and joined by id only.
        var rows = await _db.Memberships.AsNoTracking()
            .Join(_db.Users.AsNoTracking(), m => m.UserId, u => u.Id, (m, u) => new { m, u })
            .OrderBy(x => x.u.DisplayName)
            .Select(x => new { x.u.Id, x.u.Email, x.u.DisplayName, x.m.Role, Active = x.m.IsActive && x.u.IsActive, x.u.MfaEnabled, x.m.CreatedAtUtc })
            .ToListAsync(cancellationToken);

        return rows.Select(r => new MemberResponse(r.Id, r.Email, r.DisplayName, r.Role, r.Active, r.MfaEnabled, r.CreatedAtUtc, r.Id == me)).ToList();
    }

    public async Task ChangeRoleAsync(Guid userId, ChangeRoleRequest request, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(request.Role))
        {
            throw new BusinessRuleException("Unknown role.");
        }

        var (actor, target, owners) = await LoadForChangeAsync(userId, cancellationToken);
        if (target.Role == request.Role)
        {
            return;
        }

        EnsureAllowed(MembershipPolicy.CheckChange(actor.UserId, actor.Role, target, request.Role, deactivate: false, owners));

        target.ChangeRole(request.Role);
        await RevokeAgencySessionsAsync(target.UserId, target.AgencyId, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        LogRoleChanged(_logger, target.UserId, target.AgencyId, request.Role, actor.UserId);
    }

    public async Task SetActiveAsync(Guid userId, bool active, CancellationToken cancellationToken)
    {
        var (actor, target, owners) = await LoadForChangeAsync(userId, cancellationToken);
        if (target.IsActive == active)
        {
            return;
        }

        if (active)
        {
            EnsureAllowed(MembershipPolicy.CheckChange(actor.UserId, actor.Role, target, newRole: null, deactivate: false, owners));
            target.Activate();
        }
        else
        {
            EnsureAllowed(MembershipPolicy.CheckChange(actor.UserId, actor.Role, target, newRole: null, deactivate: true, owners));
            target.Deactivate();
            await RevokeAgencySessionsAsync(target.UserId, target.AgencyId, cancellationToken);
        }

        await _db.SaveChangesAsync(cancellationToken);
        LogMembershipActiveChanged(_logger, target.UserId, target.AgencyId, active, actor.UserId);
    }

    // ---- Invitations (admin side) -----------------------------------------------------------------

    public async Task<IReadOnlyList<InvitationResponse>> ListInvitationsAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        return await _db.Invitations.AsNoTracking()
            .Where(i => i.AcceptedAtUtc == null && i.RevokedAtUtc == null && i.ExpiresAtUtc > now)
            .OrderByDescending(i => i.CreatedAtUtc)
            .Select(i => new InvitationResponse(i.Id, i.Email, i.Role, i.CreatedAtUtc, i.ExpiresAtUtc))
            .ToListAsync(cancellationToken);
    }

    public async Task<InvitationResponse> InviteAsync(InviteMemberRequest request, CancellationToken cancellationToken)
    {
        await _inviteValidator.ValidateAndThrowAsync(request, cancellationToken);
        var actor = await LoadActorAsync(cancellationToken);
        if (!MembershipPolicy.CanInvite(actor.Role, request.Role))
        {
            throw new ForbiddenAccessException("Only an owner can invite owners.");
        }

        var normalizedEmail = User.NormalizeEmail(request.Email);
        var alreadyMember = await _db.Memberships.AsNoTracking()
            .Join(_db.Users.AsNoTracking(), m => m.UserId, u => u.Id, (m, u) => new { m, u })
            .AnyAsync(x => x.u.NormalizedEmail == normalizedEmail && x.m.IsActive, cancellationToken);
        if (alreadyMember)
        {
            throw new ConflictException("This person is already a member of the agency.");
        }

        var now = _timeProvider.GetUtcNow();

        // Re-inviting replaces the previous pending invitation (its link stops working).
        var previous = await _db.Invitations
            .Where(i => i.NormalizedEmail == normalizedEmail && i.AcceptedAtUtc == null && i.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);
        foreach (var invitation in previous)
        {
            invitation.Revoke(now);
        }

        var agencyName = await _agencyNames.GetCurrentAgencyNameAsync(cancellationToken) ?? ProductInfo.Name;
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var created = new Invitation(request.Email, request.Role, agencyName, TokenService.HashRefreshToken(token), actor.UserId, now);
        _db.Invitations.Add(created);
        await _db.SaveChangesAsync(cancellationToken);

        await SendInvitationEmailAsync(created, token, cancellationToken);
        LogInvited(_logger, created.Id, created.AgencyId, actor.UserId);
        return new InvitationResponse(created.Id, created.Email, created.Role, created.CreatedAtUtc, created.ExpiresAtUtc);
    }

    public async Task RevokeInvitationAsync(Guid invitationId, CancellationToken cancellationToken)
    {
        var invitation = await _db.Invitations.SingleOrDefaultAsync(i => i.Id == invitationId, cancellationToken)
            ?? throw new NotFoundException("Invitation", invitationId);
        invitation.Revoke(_timeProvider.GetUtcNow());
        await _db.SaveChangesAsync(cancellationToken);
    }

    // ---- Invitations (anonymous side: the token is the credential) --------------------------------

    public async Task<InvitationPreviewResponse> PreviewInvitationAsync(InvitationTokenRequest request, CancellationToken cancellationToken)
    {
        var invitation = await FindPendingByTokenAsync(request.Token, tracking: false, cancellationToken);
        var hasAccount = await _db.Users.AnyAsync(u => u.NormalizedEmail == invitation.NormalizedEmail, cancellationToken);
        return new InvitationPreviewResponse(invitation.AgencyName, invitation.Email, invitation.Role, hasAccount, invitation.ExpiresAtUtc);
    }

    public async Task AcceptInvitationAsync(AcceptInvitationRequest request, CancellationToken cancellationToken)
    {
        var invitation = await FindPendingByTokenAsync(request.Token, tracking: true, cancellationToken);
        var now = _timeProvider.GetUtcNow();

        // From here on the unit of work belongs to the inviting agency (memberships are tenant-owned).
        _tenantContextSetter.SetTenant(invitation.AgencyId);

        var user = await _db.Users.SingleOrDefaultAsync(u => u.NormalizedEmail == invitation.NormalizedEmail, cancellationToken);
        if (user is null)
        {
            var newUser = new CreateAgencyUserRequest(invitation.Email, request.DisplayName ?? string.Empty, request.Password ?? string.Empty, invitation.Role);
            await _newUserValidator.ValidateAndThrowAsync(newUser, cancellationToken);
            user = new User(invitation.Email, newUser.DisplayName);
            user.SetPasswordHash(_passwordHasher.HashPassword(user, newUser.Password));
            _db.Users.Add(user);
            _db.Memberships.Add(new AgencyMembership(user.Id, invitation.Role));
        }
        else
        {
            // Existing account: the invitation proves access to the mailbox, the password proves the account.
            if (!user.CanSignIn(now))
            {
                throw new AuthenticationFailedException();
            }

            if (string.IsNullOrEmpty(request.Password) || request.Password.Length > PasswordPolicy.MaximumLength
                || _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password) == PasswordVerificationResult.Failed)
            {
                user.RegisterFailedSignIn(now, AuthService.MaxFailedSignInAttempts, AuthService.LockoutDuration);
                await _db.SaveChangesAsync(cancellationToken);
                throw new AuthenticationFailedException();
            }

            var membership = await _db.Memberships.SingleOrDefaultAsync(m => m.UserId == user.Id, cancellationToken);
            if (membership is null)
            {
                _db.Memberships.Add(new AgencyMembership(user.Id, invitation.Role));
            }
            else if (membership.IsActive)
            {
                throw new ConflictException("You are already a member of this agency.");
            }
            else
            {
                membership.ChangeRole(invitation.Role);
                membership.Activate();
            }
        }

        invitation.Accept(user.Id, now);
        await _db.SaveChangesAsync(cancellationToken);
        LogInvitationAccepted(_logger, invitation.Id, invitation.AgencyId, user.Id);
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    /// <summary>
    /// SECURITY REVIEWED: the tenant filter is bypassed because the caller is anonymous. The lookup is by the
    /// SHA-256 hash of a 256-bit random token, so only the holder of the e-mailed link can reach the row.
    /// </summary>
    private async Task<Invitation> FindPendingByTokenAsync(string? token, bool tracking, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > MaxTokenLength)
        {
            throw new NotFoundException("Invitation", "token");
        }

        var hash = TokenService.HashRefreshToken(token);
        var query = _db.Invitations.IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName]);
        var invitation = await (tracking ? query : query.AsNoTracking()).SingleOrDefaultAsync(i => i.TokenHash == hash, cancellationToken);

        // Unknown, accepted, revoked and expired invitations are indistinguishable.
        if (invitation is null || !invitation.IsPending(_timeProvider.GetUtcNow()))
        {
            throw new NotFoundException("Invitation", "token");
        }

        return invitation;
    }

    private async Task<AgencyMembership> LoadActorAsync(CancellationToken cancellationToken)
    {
        var actorId = _currentUser.UserId ?? throw new AuthenticationFailedException();

        // The role is read from the database (not the token) so a just-demoted admin loses rights immediately.
        return await _db.Memberships.AsNoTracking().SingleOrDefaultAsync(m => m.UserId == actorId && m.IsActive, cancellationToken)
            ?? throw new ForbiddenAccessException();
    }

    private async Task<(AgencyMembership Actor, AgencyMembership Target, int ActiveOwners)> LoadForChangeAsync(Guid userId, CancellationToken cancellationToken)
    {
        var actor = await LoadActorAsync(cancellationToken);
        var target = await _db.Memberships.SingleOrDefaultAsync(m => m.UserId == userId, cancellationToken)
            ?? throw new NotFoundException("Member", userId);
        var owners = await _db.Memberships.CountAsync(m => m.Role == AgencyRole.Owner && m.IsActive, cancellationToken);
        return (actor, target, owners);
    }

    private static void EnsureAllowed(string? reason)
    {
        if (reason is not null)
        {
            throw new ForbiddenAccessException(reason);
        }
    }

    /// <summary>Signs the member out of this agency; sessions in other agencies are not affected.</summary>
    private async Task RevokeAgencySessionsAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var tokens = await _db.RefreshTokens
            .Where(t => t.UserId == userId && t.AgencyId == agencyId && t.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);
        foreach (var token in tokens)
        {
            token.Revoke(now, RefreshTokenRevocationReason.AccessRevoked);
        }
    }

    private async Task SendInvitationEmailAsync(Invitation invitation, string token, CancellationToken cancellationToken)
    {
        // The token is placed in the URL fragment (#), which browsers never send to servers or proxies.
        var link = _options.Value.Link($"accept-invite#token={token}");
        var agency = WebUtility.HtmlEncode(invitation.AgencyName);
        var role = RoleLabel(invitation.Role);
        var html = $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#1b2333">
              <h2 style="margin:0 0 12px">{agency} sizi {ProductInfo.Name}'a davet etti</h2>
              <p>Rolünüz: <strong>{role}</strong></p>
              <p><a href="{WebUtility.HtmlEncode(link)}" style="display:inline-block;padding:10px 18px;background:#2457e6;color:#fff;border-radius:6px;text-decoration:none">Daveti kabul et</a></p>
              <p style="color:#5b6b85;font-size:12px">Bağlantı 7 gün geçerlidir ve yalnızca bir kez kullanılabilir. Bu daveti beklemiyorsanız e-postayı yok sayın.</p>
            </div>
            """;
        var text = $"{invitation.AgencyName} sizi {ProductInfo.Name}'a davet etti ({role}).{Environment.NewLine}Daveti kabul etmek için: {link}{Environment.NewLine}Bağlantı 7 gün geçerlidir.";

        await _email.SendAsync(
            new EmailMessage([invitation.Email], $"[{ProductInfo.Name}] {invitation.AgencyName} davetiniz", html, text),
            cancellationToken);
    }

    private static string RoleLabel(AgencyRole role) => role switch
    {
        AgencyRole.Owner => "Sahip",
        AgencyRole.Admin => "Yönetici",
        AgencyRole.Member => "Üye",
        _ => "İzleyici",
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Invitation {InvitationId} created in agency {AgencyId} by {ActorId}")]
    private static partial void LogInvited(ILogger logger, Guid invitationId, Guid agencyId, Guid actorId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Invitation {InvitationId} accepted in agency {AgencyId} by user {UserId}")]
    private static partial void LogInvitationAccepted(ILogger logger, Guid invitationId, Guid agencyId, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "SECURITY: role of user {UserId} in agency {AgencyId} changed to {Role} by {ActorId}")]
    private static partial void LogRoleChanged(ILogger logger, Guid userId, Guid agencyId, AgencyRole role, Guid actorId);

    [LoggerMessage(Level = LogLevel.Information, Message = "SECURITY: membership of user {UserId} in agency {AgencyId} set active={Active} by {ActorId}")]
    private static partial void LogMembershipActiveChanged(ILogger logger, Guid userId, Guid agencyId, bool active, Guid actorId);
}
