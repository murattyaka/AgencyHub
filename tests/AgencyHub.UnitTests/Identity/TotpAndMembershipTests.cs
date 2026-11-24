using System.Text;
using AgencyHub.Modules.Identity.Application;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Identity.Domain;
using AgencyHub.SharedKernel;

namespace AgencyHub.UnitTests.Identity;

public sealed class TotpTests
{
    private static readonly byte[] RfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");

    // RFC 6238 Appendix B (SHA-1). The RFC lists 8 digits; a 6-digit code is the last 6 of them.
    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    public void Matches_rfc_6238_test_vectors(long unixSeconds, string expected)
    {
        var step = Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(unixSeconds));

        Assert.Equal(expected, Totp.ComputeCode(RfcSecret, step));
    }

    [Fact]
    public void Accepts_one_step_of_clock_drift_but_not_two()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var step = Totp.StepAt(now);

        Assert.True(Totp.TryVerify(RfcSecret, Totp.ComputeCode(RfcSecret, step - 1), now, null, out _));
        Assert.True(Totp.TryVerify(RfcSecret, Totp.ComputeCode(RfcSecret, step + 1), now, null, out _));
        Assert.False(Totp.TryVerify(RfcSecret, Totp.ComputeCode(RfcSecret, step - 2), now, null, out _));
    }

    [Fact]
    public void A_used_code_cannot_be_replayed()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var code = Totp.ComputeCode(RfcSecret, Totp.StepAt(now));

        Assert.True(Totp.TryVerify(RfcSecret, code, now, null, out var used));
        Assert.False(Totp.TryVerify(RfcSecret, code, now, used, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12a456")]
    public void Rejects_malformed_codes(string? code)
    {
        Assert.False(Totp.TryVerify(RfcSecret, code, DateTimeOffset.UtcNow, null, out _));
    }

    [Fact]
    public void Base32_encodes_per_rfc_4648()
    {
        Assert.Equal("MZXW6YTBOI", Totp.ToBase32(Encoding.ASCII.GetBytes("foobar")));
    }

    [Fact]
    public void Otpauth_uri_contains_issuer_account_and_secret()
    {
        var uri = Totp.BuildUri("AgencyHub", "ali@ornek.com", RfcSecret);

        Assert.StartsWith("otpauth://totp/AgencyHub:ali%40ornek.com?secret=", uri, StringComparison.Ordinal);
        Assert.Contains("issuer=AgencyHub", uri, StringComparison.Ordinal);
    }

    [Fact]
    public void Otpauth_uri_percent_encodes_the_non_ascii_product_name()
    {
        Assert.Equal(ProductInfo.Name, AccountService.Issuer);

        var uri = Totp.BuildUri(AccountService.Issuer, "ali@ornek.com", RfcSecret);

        Assert.StartsWith("otpauth://totp/Yaka%20Yaz%C4%B1l%C4%B1m:ali%40ornek.com?secret=", uri, StringComparison.Ordinal);
        Assert.Contains("&issuer=Yaka%20Yaz%C4%B1l%C4%B1m&", uri, StringComparison.Ordinal);
    }

    [Fact]
    public void Recovery_codes_are_unique_and_normalize_loosely()
    {
        var codes = RecoveryCodes.Generate();

        Assert.Equal(RecoveryCodes.Count, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(codes, c => Assert.Matches("^[A-Z2-7]{5}-[A-Z2-7]{5}$", c));
        Assert.Equal(RecoveryCodes.Normalize(codes[0]), RecoveryCodes.Normalize(" " + codes[0].ToLowerInvariant().Replace("-", " ", StringComparison.Ordinal)));
        Assert.Null(RecoveryCodes.Normalize("123456"));
    }
}

public sealed class MembershipPolicyTests
{
    private static readonly Guid Actor = Guid.NewGuid();

    private static AgencyMembership Member(AgencyRole role, bool active = true)
    {
        var membership = new AgencyMembership(Guid.NewGuid(), role);
        if (!active)
        {
            membership.Deactivate();
        }

        return membership;
    }

    [Fact]
    public void Nobody_can_change_their_own_membership()
    {
        var self = new AgencyMembership(Actor, AgencyRole.Owner);

        Assert.NotNull(MembershipPolicy.CheckChange(Actor, AgencyRole.Owner, self, AgencyRole.Member, deactivate: false, activeOwnerCount: 3));
    }

    [Fact]
    public void Admins_cannot_touch_owners_or_create_owners()
    {
        Assert.NotNull(MembershipPolicy.CheckChange(Actor, AgencyRole.Admin, Member(AgencyRole.Owner), AgencyRole.Member, false, 2));
        Assert.NotNull(MembershipPolicy.CheckChange(Actor, AgencyRole.Admin, Member(AgencyRole.Owner), null, true, 2));
        Assert.NotNull(MembershipPolicy.CheckChange(Actor, AgencyRole.Admin, Member(AgencyRole.Member), AgencyRole.Owner, false, 2));
        Assert.Null(MembershipPolicy.CheckChange(Actor, AgencyRole.Admin, Member(AgencyRole.Member), AgencyRole.Viewer, false, 2));
    }

    [Fact]
    public void Members_and_viewers_cannot_manage_anyone()
    {
        Assert.NotNull(MembershipPolicy.CheckChange(Actor, AgencyRole.Member, Member(AgencyRole.Viewer), AgencyRole.Member, false, 1));
        Assert.NotNull(MembershipPolicy.CheckChange(Actor, AgencyRole.Viewer, Member(AgencyRole.Viewer), null, true, 1));
    }

    [Fact]
    public void The_last_active_owner_cannot_be_removed()
    {
        Assert.NotNull(MembershipPolicy.CheckChange(Actor, AgencyRole.Owner, Member(AgencyRole.Owner), AgencyRole.Admin, false, 1));
        Assert.NotNull(MembershipPolicy.CheckChange(Actor, AgencyRole.Owner, Member(AgencyRole.Owner), null, true, 1));
        Assert.Null(MembershipPolicy.CheckChange(Actor, AgencyRole.Owner, Member(AgencyRole.Owner), AgencyRole.Admin, false, 2));
    }

    [Theory]
    [InlineData(AgencyRole.Owner, AgencyRole.Owner, true)]
    [InlineData(AgencyRole.Admin, AgencyRole.Owner, false)]
    [InlineData(AgencyRole.Admin, AgencyRole.Admin, true)]
    [InlineData(AgencyRole.Member, AgencyRole.Viewer, false)]
    public void Invitation_rights_follow_role(AgencyRole actor, AgencyRole invited, bool allowed)
    {
        Assert.Equal(allowed, MembershipPolicy.CanInvite(actor, invited));
    }
}
