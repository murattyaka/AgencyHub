using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Monitoring.Application;
using AgencyHub.Modules.Monitoring.Domain;

namespace AgencyHub.UnitTests.Monitoring;

public sealed class SslExpiryEventTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);

    private static MonitoredSite Site(string url = "https://ornek.example", int? daysLeft = null, bool valid = true)
    {
        var site = new MonitoredSite(Guid.NewGuid(), "Örnek", url, new Uri(url).Host, intervalSeconds: 300, Now);
        if (daysLeft is { } days)
        {
            site.RecordCertificate(true, valid, Now.AddDays(days).AddHours(1), "R11", "Tls13", null, Now);
        }

        return site;
    }

    [Fact]
    public void A_certificate_inside_the_warning_window_raises_one_event_per_certificate()
    {
        var site = Site(daysLeft: 12);

        var first = SslExpiryEvent.Build(site, Now);
        var later = SslExpiryEvent.Build(site, Now.AddDays(3));

        Assert.NotNull(first);
        Assert.Equal(AutomationEventTypes.SslExpiring, first.Type);
        Assert.Equal("12", first.Data["daysLeft"]);
        Assert.Equal(Now.AddDays(12).AddHours(1).ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture), first.Data["expiresOn"]);
        Assert.Equal(site.WebsiteId.ToString(), first.Data["websiteId"]);
        Assert.Equal(first.SourceKey, later!.SourceKey); // same certificate -> stored once
        Assert.True(first.SourceKey.Length <= 150);
    }

    [Fact]
    public void A_renewed_certificate_gets_a_new_key()
    {
        var site = Site(daysLeft: 10);
        var before = SslExpiryEvent.Build(site, Now)!.SourceKey;

        site.RecordCertificate(true, true, Now.AddDays(25), "R11", "Tls13", null, Now);

        Assert.NotEqual(before, SslExpiryEvent.Build(site, Now)!.SourceKey);
    }

    [Theory]
    [InlineData(31)]
    [InlineData(80)]
    [InlineData(-2)]
    public void Far_or_expired_certificates_raise_nothing(int daysLeft)
    {
        Assert.Null(SslExpiryEvent.Build(Site(daysLeft: daysLeft, valid: daysLeft >= 0), Now));
    }

    [Fact]
    public void The_agency_threshold_replaces_the_default()
    {
        var site = Site(daysLeft: 20);

        Assert.NotNull(SslExpiryEvent.Build(site, Now)); // default 30
        Assert.Null(SslExpiryEvent.Build(site, Now, warningDays: 14));
        Assert.NotNull(SslExpiryEvent.Build(site, Now, warningDays: 60));
    }

    [Fact]
    public void The_boundary_day_raises_and_unreadable_or_plain_http_sites_do_not()
    {
        Assert.NotNull(SslExpiryEvent.Build(Site(daysLeft: SslExpiryEvent.WarningDays), Now));
        Assert.Null(SslExpiryEvent.Build(Site(), Now)); // never probed
        Assert.Null(SslExpiryEvent.Build(Site(daysLeft: 5, valid: false), Now)); // invalid certificate
        Assert.Null(SslExpiryEvent.Build(Site("http://ornek.example"), Now));
    }
}
