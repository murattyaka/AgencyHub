using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Modules.Identity.Application;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Identity.Endpoints;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgencyHub.Api.IntegrationTests.Auth;

internal sealed partial class CapturingEmailSender : IEmailSender
{
    public ConcurrentQueue<EmailMessage> Sent { get; } = new();

    /// <summary>When set, every send throws this (simulates an unreachable SMTP server or unwritable pickup folder).</summary>
    public Exception? FailWith { get; set; }

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        if (FailWith is not null)
        {
            throw FailWith;
        }

        Sent.Enqueue(message);
        return Task.CompletedTask;
    }

    public string TokenFor(string email)
    {
        var message = Sent.Last(m => m.To.Contains(email, StringComparer.OrdinalIgnoreCase));
        return TokenPattern().Match(message.TextBody).Groups[1].Value;
    }

    [GeneratedRegex("#token=([A-Za-z0-9_-]+)")]
    private static partial Regex TokenPattern();
}

public sealed class MembersAndMfaTests : IDisposable
{
    private readonly CapturingEmailSender _mail = new();
    private readonly ApiFactory _factory;

    public MembersAndMfaTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(
            database.ConnectionString,
            configureTestServices: services => services.Replace(ServiceDescriptor.Singleton<IEmailSender>(_mail)));
    }

    public void Dispose() => _factory.Dispose();

    // ---- Invitations ----------------------------------------------------------------------------

    [Fact]
    public async Task Invited_person_creates_an_account_and_signs_in_with_the_invited_role()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync(AgencyRole.Owner);
        var email = NewEmail();

        using var invite = await owner.Http.PostJsonAsync("/api/v1/users/invitations", new { email, role = "Member" });
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        var body = await invite.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var token = _mail.TokenFor(email);
        Assert.False(string.IsNullOrEmpty(token));
        Assert.DoesNotContain(token, body, StringComparison.Ordinal); // the token only travels by e-mail

        using var anonymous = _factory.CreateHttpsClient();
        var preview = await (await anonymous.PostJsonAsync("/api/v1/invitations/preview", new { token })).ReadAsync<InvitationPreviewResponse>();
        Assert.Equal(email, preview.Email);
        Assert.False(preview.HasAccount);

        using var accept = await anonymous.PostJsonAsync("/api/v1/invitations/accept", new { token, displayName = "Yeni Üye", password = TestUsers.DefaultPassword });
        Assert.Equal(HttpStatusCode.NoContent, accept.StatusCode);

        var login = await anonymous.LoginAsync(email, TestUsers.DefaultPassword);
        Assert.Equal("Member", login.Body!.Role);
        Assert.Equal(owner.User.AgencyId, login.Body.AgencyId);

        // Single use.
        using var again = await anonymous.PostJsonAsync("/api/v1/invitations/accept", new { token, displayName = "X", password = TestUsers.DefaultPassword });
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task Existing_account_joins_a_second_agency_only_with_its_password()
    {
        var existing = await _factory.CreateUserAsync(role: AgencyRole.Member);
        using var otherOwner = await _factory.CreateAgencyUserClientAsync(AgencyRole.Owner);
        (await otherOwner.Http.PostJsonAsync("/api/v1/users/invitations", new { email = existing.Email, role = "Viewer" })).EnsureSuccessStatusCode();
        var token = _mail.TokenFor(existing.Email);
        using var anonymous = _factory.CreateHttpsClient();

        using var wrong = await anonymous.PostJsonAsync("/api/v1/invitations/accept", new { token, password = "Wrong-Password-123" });
        using var right = await anonymous.PostJsonAsync("/api/v1/invitations/accept", new { token, password = existing.Password });

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, right.StatusCode);
        var login = await anonymous.LoginAsync(existing.Email, existing.Password, otherOwner.User.AgencyId);
        Assert.Equal("Viewer", login.Body!.Role);
    }

    [Fact]
    public async Task Revoked_invitations_stop_working_and_reinviting_replaces_the_link()
    {
        using var admin = await _factory.CreateAgencyUserClientAsync(AgencyRole.Admin);
        var email = NewEmail();
        (await admin.Http.PostJsonAsync("/api/v1/users/invitations", new { email, role = "Member" })).EnsureSuccessStatusCode();
        var firstToken = _mail.TokenFor(email);
        var created = await (await admin.Http.PostJsonAsync("/api/v1/users/invitations", new { email, role = "Viewer" })).ReadAsync<InvitationResponse>();
        var secondToken = _mail.TokenFor(email);
        using var anonymous = _factory.CreateHttpsClient();

        using var first = await anonymous.PostJsonAsync("/api/v1/invitations/preview", new { token = firstToken });
        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);

        var pending = await (await admin.Http.GetPathAsync("/api/v1/users/invitations")).ReadAsync<List<InvitationResponse>>();
        Assert.Equal(created.Id, Assert.Single(pending).Id);

        (await admin.Http.DeletePathAsync($"/api/v1/users/invitations/{created.Id}")).EnsureSuccessStatusCode();
        using var second = await anonymous.PostJsonAsync("/api/v1/invitations/preview", new { token = secondToken });
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
    }

    [Fact]
    public async Task Admins_cannot_invite_owners_and_members_cannot_manage_users()
    {
        using var admin = await _factory.CreateAgencyUserClientAsync(AgencyRole.Admin);
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, admin.User.AgencyId);

        using var ownerInvite = await admin.Http.PostJsonAsync("/api/v1/users/invitations", new { email = NewEmail(), role = "Owner" });
        using var memberList = await member.Http.GetPathAsync("/api/v1/users");
        using var memberInvite = await member.Http.PostJsonAsync("/api/v1/users/invitations", new { email = NewEmail(), role = "Viewer" });

        Assert.Equal(HttpStatusCode.Forbidden, ownerInvite.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, memberList.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, memberInvite.StatusCode);
    }

    // ---- Roles and deactivation ------------------------------------------------------------------

    [Fact]
    public async Task Role_change_signs_the_member_out_of_this_agency_and_applies_on_next_login()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync(AgencyRole.Owner);
        var member = await _factory.CreateUserAsync(owner.User.AgencyId, AgencyRole.Member);
        using var memberClient = _factory.CreateHttpsClient();
        var session = await memberClient.LoginAsync(member);

        using var change = await owner.Http.PutJsonAsync($"/api/v1/users/{member.UserId}/role", new { role = "Viewer" });
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        var refresh = await memberClient.RefreshAsync(session.RefreshCookie);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.Response.StatusCode);
        Assert.Equal("Viewer", (await memberClient.LoginAsync(member)).Body!.Role);

        var members = await (await owner.Http.GetPathAsync("/api/v1/users")).ReadAsync<List<MemberResponse>>();
        Assert.Equal(AgencyRole.Viewer, members.Single(m => m.UserId == member.UserId).Role);
        Assert.True(members.Single(m => m.UserId == owner.User.UserId).IsCurrentUser);
    }

    [Fact]
    public async Task Deactivated_member_cannot_sign_in_until_reactivated()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync(AgencyRole.Owner);
        var member = await _factory.CreateUserAsync(owner.User.AgencyId, AgencyRole.Member);
        using var client = _factory.CreateHttpsClient();

        (await owner.Http.PostJsonAsync($"/api/v1/users/{member.UserId}/deactivate", new { })).EnsureSuccessStatusCode();
        var blocked = await client.LoginAsync(member);
        (await owner.Http.PostJsonAsync($"/api/v1/users/{member.UserId}/activate", new { })).EnsureSuccessStatusCode();
        var allowed = await client.LoginAsync(member);

        Assert.Equal(HttpStatusCode.Forbidden, blocked.Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.Response.StatusCode);
    }

    [Fact]
    public async Task Self_changes_admin_on_owner_and_foreign_members_are_rejected()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync(AgencyRole.Owner);
        using var admin = await _factory.CreateAgencyUserClientAsync(AgencyRole.Admin, owner.User.AgencyId);
        using var foreignOwner = await _factory.CreateAgencyUserClientAsync(AgencyRole.Owner);

        using var self = await owner.Http.PostJsonAsync($"/api/v1/users/{owner.User.UserId}/deactivate", new { });
        using var adminOnOwner = await admin.Http.PutJsonAsync($"/api/v1/users/{owner.User.UserId}/role", new { role = "Member" });
        using var foreign = await foreignOwner.Http.PutJsonAsync($"/api/v1/users/{admin.User.UserId}/role", new { role = "Viewer" });

        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, adminOnOwner.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode); // other tenants' members do not exist
    }

    // ---- Two-factor authentication ---------------------------------------------------------------

    [Fact]
    public async Task Mfa_login_requires_a_valid_code_and_codes_cannot_be_replayed()
    {
        using var user = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member);
        var (secret, recoveryCodes) = await EnableMfaAsync(user.Http);
        using var client = _factory.CreateHttpsClient();

        // Password step: a challenge, no tokens and no cookie.
        var (challenge, firstResponse) = await PasswordStepAsync(client, user.User);
        Assert.Null(TestUsers.ReadRefreshCookie(firstResponse));

        using var wrong = await client.PostJsonAsync("/api/v1/auth/login/mfa", new { mfaToken = challenge, code = "000000" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        var code = Totp.ComputeCode(secret, Totp.StepAt(DateTimeOffset.UtcNow) + 1); // next step: enabling used the current one
        using var ok = await client.PostJsonAsync("/api/v1/auth/login/mfa", new { mfaToken = challenge, code });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.NotNull(TestUsers.ReadRefreshCookie(ok));

        var (challenge2, _) = await PasswordStepAsync(client, user.User);
        using var replay = await client.PostJsonAsync("/api/v1/auth/login/mfa", new { mfaToken = challenge2, code });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        // Recovery codes work exactly once.
        using var recovery = await client.PostJsonAsync("/api/v1/auth/login/mfa", new { mfaToken = challenge2, code = recoveryCodes[0] });
        var (challenge3, _) = await PasswordStepAsync(client, user.User);
        using var recoveryAgain = await client.PostJsonAsync("/api/v1/auth/login/mfa", new { mfaToken = challenge3, code = recoveryCodes[0] });
        Assert.Equal(HttpStatusCode.OK, recovery.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, recoveryAgain.StatusCode);

        var status = await (await user.Http.GetPathAsync("/api/v1/account/mfa")).ReadAsync<MfaStatusResponse>();
        Assert.True(status.Enabled);
        Assert.Equal(RecoveryCodes.Count - 1, status.RecoveryCodesRemaining);
    }

    [Fact]
    public async Task Tampered_challenge_is_rejected_and_wrong_codes_lock_the_account()
    {
        using var user = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member);
        var (secret, _) = await EnableMfaAsync(user.Http);
        using var client = _factory.CreateHttpsClient();
        var (challenge, _) = await PasswordStepAsync(client, user.User);

        using var tampered = await client.PostJsonAsync("/api/v1/auth/login/mfa", new { mfaToken = challenge[..^4] + "AAAA", code = "123456" });
        Assert.Equal(HttpStatusCode.Unauthorized, tampered.StatusCode);

        for (var i = 0; i < AuthService.MaxFailedSignInAttempts; i++)
        {
            (await client.PostJsonAsync("/api/v1/auth/login/mfa", new { mfaToken = challenge, code = "000000" })).Dispose();
        }

        var valid = Totp.ComputeCode(secret, Totp.StepAt(DateTimeOffset.UtcNow) + 1);
        using var locked = await client.PostJsonAsync("/api/v1/auth/login/mfa", new { mfaToken = challenge, code = valid });
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
    }

    [Fact]
    public async Task Disabling_mfa_needs_password_and_code()
    {
        using var user = await _factory.CreateAgencyUserClientAsync(AgencyRole.Viewer);
        var (_, recoveryCodes) = await EnableMfaAsync(user.Http);

        using var noCode = await user.Http.PostJsonAsync("/api/v1/account/mfa/disable", new { password = user.User.Password, code = "000000" });
        using var badPassword = await user.Http.PostJsonAsync("/api/v1/account/mfa/disable", new { password = "Wrong-Password-123", code = recoveryCodes[0] });
        using var ok = await user.Http.PostJsonAsync("/api/v1/account/mfa/disable", new { password = user.User.Password, code = recoveryCodes[1] });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, noCode.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badPassword.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        using var client = _factory.CreateHttpsClient();
        Assert.Equal(HttpStatusCode.OK, (await client.LoginAsync(user.User)).Response.StatusCode);
    }

    [Fact]
    public async Task Recovery_codes_can_be_regenerated_with_a_recovery_code()
    {
        using var user = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member);
        var (_, oldCodes) = await EnableMfaAsync(user.Http);

        var renewed = await (await user.Http.PostJsonAsync("/api/v1/account/mfa/recovery-codes", new { code = oldCodes[0] })).ReadAsync<RecoveryCodesResponse>();
        using var oldStillValid = await user.Http.PostJsonAsync("/api/v1/account/mfa/recovery-codes", new { code = oldCodes[1] });

        Assert.Equal(RecoveryCodes.Count, renewed.RecoveryCodes.Count);
        Assert.Empty(renewed.RecoveryCodes.Intersect(oldCodes));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, oldStillValid.StatusCode);
    }

    [Fact]
    public async Task Changing_the_password_revokes_every_session()
    {
        var user = await _factory.CreateUserAsync(role: AgencyRole.Member);
        using var client = _factory.CreateHttpsClient();
        var login = await client.LoginAsync(user);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Body!.AccessToken);
        const string newPassword = "Another-Strong-Pass-42";

        using var wrongCurrent = await client.PostJsonAsync("/api/v1/account/password", new { currentPassword = "nope-nope-nope", newPassword });
        using var change = await client.PostJsonAsync("/api/v1/account/password", new { currentPassword = user.Password, newPassword });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongCurrent.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.RefreshAsync(login.RefreshCookie)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.LoginAsync(user.Email, newPassword)).Response.StatusCode);
    }

    // ---- Helpers --------------------------------------------------------------------------------

    private static string NewEmail() => $"invitee-{Guid.NewGuid():N}@test.local";

    private static async Task<(byte[] Secret, IReadOnlyList<string> RecoveryCodes)> EnableMfaAsync(HttpClient http)
    {
        var setup = await (await http.PostJsonAsync("/api/v1/account/mfa/setup", new { })).ReadAsync<MfaSetupResponse>();
        var secret = FromBase32(setup.Secret);
        var code = Totp.ComputeCode(secret, Totp.StepAt(DateTimeOffset.UtcNow));
        var enabled = await (await http.PostJsonAsync("/api/v1/account/mfa/enable", new { code })).ReadAsync<RecoveryCodesResponse>();
        return (secret, enabled.RecoveryCodes);
    }

    private static async Task<(string Challenge, HttpResponseMessage Response)> PasswordStepAsync(HttpClient client, TestUser user)
    {
        var response = await client.PostJsonAsync("/api/v1/auth/login", new { email = user.Email, password = user.Password });
        var challenge = await response.ReadAsync<MfaChallengeResponse>();
        Assert.True(challenge.MfaRequired);
        return (challenge.MfaToken, response);
    }

    private static byte[] FromBase32(string value)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in value)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c, StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }

        return [.. bytes];
    }
}
