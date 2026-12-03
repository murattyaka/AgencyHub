using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Domains.Application;
using AgencyHub.Modules.Domains.Domain;

namespace AgencyHub.UnitTests.Domains;

public sealed class DomainExpiryEventTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static DomainProfile Profile(DateTimeOffset? expires)
    {
        var profile = new DomainProfile(Guid.NewGuid(), "www.ornek-ajans.com.tr");
        profile.RecordRegistration(RdapStatus.Ok, expires, null, "Test Registrar");
        return profile;
    }

    [Fact]
    public void An_expiry_inside_the_window_publishes_once_per_expiry_date()
    {
        var profile = Profile(Now.AddDays(10.5));

        var first = DomainExpiryEvent.Build(profile, Now);
        var later = DomainExpiryEvent.Build(profile, Now.AddDays(3)); // checked again a few days later

        Assert.NotNull(first);
        Assert.Equal(AutomationEventTypes.DomainExpiring, first.Type);
        Assert.Equal("10", first.Data["daysLeft"]);
        Assert.Equal("ornek-ajans.com.tr", first.Data["domain"]);
        Assert.Equal("11.12.2026", first.Data["expiresOn"]);
        Assert.Equal("Test Registrar", first.Data["registrar"]);
        Assert.Equal(first.SourceKey, later!.SourceKey); // the same expiry date is the same event
    }

    [Fact]
    public void A_renewal_moves_the_date_and_re_arms_the_event()
    {
        var profile = Profile(Now.AddDays(10));
        var before = DomainExpiryEvent.Build(profile, Now)!.SourceKey;

        profile.RecordRegistration(RdapStatus.Ok, Now.AddDays(375), null, "Test Registrar"); // renewed for a year
        Assert.Null(DomainExpiryEvent.Build(profile, Now)); // far away again

        var nextYear = DomainExpiryEvent.Build(profile, Now.AddDays(360))!.SourceKey;
        Assert.NotEqual(before, nextYear);
    }

    [Theory]
    [InlineData(-1, 30, false)] // already expired: the finding covers it
    [InlineData(0, 30, true)]
    [InlineData(30, 30, true)]
    [InlineData(31, 30, false)]
    [InlineData(45, 60, true)] // the agency widened the window
    [InlineData(10, 7, false)] // ...or narrowed it
    public void The_window_follows_the_agency_setting(int daysFromNow, int warningDays, bool expected) =>
        Assert.Equal(expected, DomainExpiryEvent.Build(Profile(Now.AddDays(daysFromNow).AddHours(1)), Now, warningDays) is not null);

    [Fact]
    public void An_unknown_expiry_publishes_nothing() => Assert.Null(DomainExpiryEvent.Build(Profile(null), Now));
}
