using AgencyHub.Modules.Identity.Application;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace AgencyHub.Modules.Identity.Endpoints;

/// <summary>Self-service account security of the signed-in user (any role, Viewer included).</summary>
internal static class AccountEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var account = endpoints.MapGroup("/api/v1/account")
            .WithTags("Account")
            .RequireAuthorization(AuthorizationPolicies.AgencyMember);

        account.MapPut("/profile", UpdateProfileAsync).WithName("UpdateProfile");
        account.MapPost("/password", ChangePasswordAsync)
            .RequireRateLimiting(IdentityModule.AuthenticationRateLimitPolicy)
            .WithName("ChangePassword");

        account.MapGet("/mfa", GetMfaAsync).WithName("GetMfaStatus");
        account.MapPost("/mfa/setup", SetupMfaAsync).WithName("BeginMfaSetup");
        account.MapPost("/mfa/enable", EnableMfaAsync)
            .RequireRateLimiting(IdentityModule.AuthenticationRateLimitPolicy)
            .WithName("EnableMfa");
        account.MapPost("/mfa/disable", DisableMfaAsync)
            .RequireRateLimiting(IdentityModule.AuthenticationRateLimitPolicy)
            .WithName("DisableMfa");
        account.MapPost("/mfa/recovery-codes", RegenerateRecoveryCodesAsync)
            .RequireRateLimiting(IdentityModule.AuthenticationRateLimitPolicy)
            .WithName("RegenerateRecoveryCodes");
    }

    private static Guid Me(ICurrentUser user) => user.UserId ?? throw new AuthenticationFailedException();

    private static async Task<NoContent> UpdateProfileAsync(UpdateProfileRequest request, AccountService service, ICurrentUser user, CancellationToken ct)
    {
        await service.UpdateProfileAsync(Me(user), request, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> ChangePasswordAsync(ChangePasswordRequest request, AccountService service, ICurrentUser user, CancellationToken ct)
    {
        await service.ChangePasswordAsync(Me(user), request, ct);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<MfaStatusResponse>> GetMfaAsync(AccountService service, ICurrentUser user, CancellationToken ct) =>
        TypedResults.Ok(await service.GetMfaStatusAsync(Me(user), ct));

    private static async Task<Ok<MfaSetupResponse>> SetupMfaAsync(AccountService service, ICurrentUser user, CancellationToken ct) =>
        TypedResults.Ok(await service.BeginMfaSetupAsync(Me(user), ct));

    private static async Task<Ok<RecoveryCodesResponse>> EnableMfaAsync(MfaCodeRequest request, AccountService service, ICurrentUser user, CancellationToken ct) =>
        TypedResults.Ok(await service.EnableMfaAsync(Me(user), request, ct));

    private static async Task<NoContent> DisableMfaAsync(DisableMfaRequest request, AccountService service, ICurrentUser user, CancellationToken ct)
    {
        await service.DisableMfaAsync(Me(user), request, ct);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<RecoveryCodesResponse>> RegenerateRecoveryCodesAsync(MfaCodeRequest request, AccountService service, ICurrentUser user, CancellationToken ct) =>
        TypedResults.Ok(await service.RegenerateRecoveryCodesAsync(Me(user), request, ct));
}

/// <summary>Agency member administration (Owner/Admin) and the anonymous invitation endpoints.</summary>
internal static class MemberEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var users = endpoints.MapGroup("/api/v1/users")
            .WithTags("Users")
            .RequireAuthorization(AuthorizationPolicies.AgencyAdmin);

        users.MapGet("/", (MemberService s, CancellationToken ct) => s.ListMembersAsync(ct)).WithName("ListMembers");
        users.MapPut("/{userId:guid}/role", ChangeRoleAsync).WithName("ChangeMemberRole");
        users.MapPost("/{userId:guid}/deactivate", (Guid userId, MemberService s, CancellationToken ct) => SetActiveAsync(userId, false, s, ct)).WithName("DeactivateMember");
        users.MapPost("/{userId:guid}/activate", (Guid userId, MemberService s, CancellationToken ct) => SetActiveAsync(userId, true, s, ct)).WithName("ActivateMember");

        users.MapGet("/invitations", (MemberService s, CancellationToken ct) => s.ListInvitationsAsync(ct)).WithName("ListInvitations");
        users.MapPost("/invitations", InviteAsync).WithName("InviteMember");
        users.MapDelete("/invitations/{invitationId:guid}", RevokeInvitationAsync).WithName("RevokeInvitation");

        // Anonymous: the e-mailed token is the credential. POST keeps the token out of URLs and logs.
        var invitations = endpoints.MapGroup("/api/v1/invitations").WithTags("Users");
        invitations.MapPost("/preview", PreviewAsync)
            .AllowAnonymous()
            .RequireRateLimiting(IdentityModule.AuthenticationRateLimitPolicy)
            .WithName("PreviewInvitation");
        invitations.MapPost("/accept", AcceptAsync)
            .AllowAnonymous()
            .RequireRateLimiting(IdentityModule.AuthenticationRateLimitPolicy)
            .WithName("AcceptInvitation");
    }

    private static async Task<NoContent> ChangeRoleAsync(Guid userId, ChangeRoleRequest request, MemberService service, CancellationToken ct)
    {
        await service.ChangeRoleAsync(userId, request, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> SetActiveAsync(Guid userId, bool active, MemberService service, CancellationToken ct)
    {
        await service.SetActiveAsync(userId, active, ct);
        return TypedResults.NoContent();
    }

    private static async Task<Created<InvitationResponse>> InviteAsync(InviteMemberRequest request, MemberService service, CancellationToken ct)
    {
        var invitation = await service.InviteAsync(request, ct);
        return TypedResults.Created($"/api/v1/users/invitations/{invitation.Id}", invitation);
    }

    private static async Task<NoContent> RevokeInvitationAsync(Guid invitationId, MemberService service, CancellationToken ct)
    {
        await service.RevokeInvitationAsync(invitationId, ct);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<InvitationPreviewResponse>> PreviewAsync(InvitationTokenRequest request, MemberService service, CancellationToken ct) =>
        TypedResults.Ok(await service.PreviewInvitationAsync(request, ct));

    private static async Task<NoContent> AcceptAsync(AcceptInvitationRequest request, MemberService service, CancellationToken ct)
    {
        await service.AcceptInvitationAsync(request, ct);
        return TypedResults.NoContent();
    }
}
