using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Monitoring.Application;
using AgencyHub.Modules.Monitoring.Domain;

namespace AgencyHub.UnitTests.Monitoring;

public sealed class MonitoringDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);
    private static readonly CheckOutcome Up = new(true, 200, 120, CheckFailure.None);
    private static readonly CheckOutcome Down = new(false, null, 10_000, CheckFailure.Timeout);

    private static MonitoredSite Site(string url = "https://ornek.example") =>
        new(Guid.NewGuid(), "Örnek", url, new Uri(url).Host, intervalSeconds: 300, Now);

    [Fact]
    public void A_single_failure_does_not_declare_the_site_down_but_shortens_the_interval()
    {
        var site = Site();
        site.RecordCheck(Up, Now);

        var transition = site.RecordCheck(Down, Now.AddMinutes(5));

        Assert.Equal(StateTransition.None, transition);
        Assert.Equal(SiteState.Up, site.State);
        Assert.Equal(Now.AddMinutes(5).Add(MonitoredSite.DownRecheckInterval), site.NextCheckAtUtc);
    }

    [Fact]
    public void Consecutive_failures_go_down_once_and_success_recovers()
    {
        var site = Site();
        site.RecordCheck(Up, Now);

        Assert.Equal(StateTransition.None, site.RecordCheck(Down, Now.AddMinutes(1)));
        Assert.Equal(StateTransition.WentDown, site.RecordCheck(Down, Now.AddMinutes(2)));
        Assert.Equal(StateTransition.None, site.RecordCheck(Down, Now.AddMinutes(3))); // no repeated alarm
        Assert.Equal(SiteState.Down, site.State);

        Assert.Equal(StateTransition.Recovered, site.RecordCheck(Up, Now.AddMinutes(4)));
        Assert.Equal(SiteState.Up, site.State);
        Assert.Equal(0, site.ConsecutiveFailures);
        Assert.Equal(Now.AddMinutes(4).AddSeconds(300), site.NextCheckAtUtc);
    }

    [Fact]
    public void A_new_site_that_never_answered_is_declared_down_after_the_threshold()
    {
        var site = Site();

        site.RecordCheck(Down, Now);
        var transition = site.RecordCheck(Down, Now.AddMinutes(1));

        Assert.Equal(StateTransition.WentDown, transition);
    }

    [Theory]
    [InlineData((int)CheckFailure.DnsFailure, null, "DNS")]
    [InlineData((int)CheckFailure.ConnectionRefused, null, "reddetti")]
    [InlineData((int)CheckFailure.Timeout, null, "zamanında")]
    [InlineData((int)CheckFailure.TlsError, null, "SSL")]
    [InlineData((int)CheckFailure.TooManyRedirects, null, "yönlendirme")]
    [InlineData((int)CheckFailure.BlockedAddress, null, "iç ağ")]
    [InlineData((int)CheckFailure.HttpError, 403, "WAF")]
    [InlineData((int)CheckFailure.HttpError, 404, "404")]
    [InlineData((int)CheckFailure.HttpError, 500, "Uygulama hatası")]
    [InlineData((int)CheckFailure.HttpError, 502, "Ağ geçidi")]
    [InlineData((int)CheckFailure.HttpError, 503, "uygulama havuzu")]
    public void Probable_cause_names_the_likely_reason_and_a_next_step(int failure, int? status, string expected)
    {
        var cause = ProbableCauseAnalyzer.Analyze((CheckFailure)failure, status);

        Assert.Contains(expected, cause.Cause + " " + cause.Recommendation, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(cause.Recommendation));
    }

    [Fact]
    public void Every_failure_kind_has_a_cause()
    {
        foreach (var failure in Enum.GetValues<CheckFailure>().Where(f => f != CheckFailure.None))
        {
            var cause = ProbableCauseAnalyzer.Analyze(failure, failure == CheckFailure.HttpError ? 500 : null);
            Assert.False(string.IsNullOrWhiteSpace(cause.Cause));
        }
    }

    [Theory]
    [InlineData(-1, "ssl.expired", FindingSeverity.Critical)]
    [InlineData(5, "ssl.expiring", FindingSeverity.Critical)]
    [InlineData(20, "ssl.expiring", FindingSeverity.High)]
    public void Certificate_expiry_creates_findings_with_severity(int daysLeft, string rule, FindingSeverity severity)
    {
        var site = Site();
        site.RecordCertificate(true, daysLeft >= 0, Now.AddDays(daysLeft).AddHours(1), "R11", "Tls13", null, Now);

        var finding = Assert.Single(FindingRules.Ssl(site, Now), f => f.RuleKey == rule);
        Assert.Equal(severity, finding.Severity);
    }

    [Fact]
    public void A_healthy_certificate_produces_no_findings()
    {
        var site = Site();
        site.RecordCertificate(true, true, Now.AddDays(80), "R11", "Tls13", null, Now);

        Assert.Empty(FindingRules.Ssl(site, Now));
    }

    [Fact]
    public void Plain_http_sites_get_a_no_https_finding()
    {
        var finding = Assert.Single(FindingRules.Ssl(Site("http://ornek.example"), Now));
        Assert.Equal("ssl.no-https", finding.RuleKey);
    }

    [Fact]
    public void Missing_security_headers_are_reported_and_present_ones_are_not()
    {
        var site = Site();
        var missing = FindingRules.SecurityHeaders(site, new Dictionary<string, string> { ["Server"] = "Microsoft-IIS/10.0" })
            .Select(f => f.RuleKey).ToHashSet();
        var complete = FindingRules.SecurityHeaders(site, new Dictionary<string, string>
        {
            ["Strict-Transport-Security"] = "max-age=31536000",
            ["Content-Security-Policy"] = "default-src 'self'; frame-ancestors 'none'",
            ["X-Content-Type-Options"] = "nosniff",
            ["Referrer-Policy"] = "no-referrer",
            ["Server"] = "nginx",
        });

        Assert.Equal(
            new HashSet<string> { "headers.hsts", "headers.csp", "headers.nosniff", "headers.framing", "headers.referrer", "headers.version-disclosure" },
            missing);
        Assert.Empty(complete);
    }

    [Fact]
    public void Down_site_gets_a_critical_uptime_finding_with_the_cause()
    {
        var site = Site();
        site.RecordCheck(Down, Now);
        site.RecordCheck(Down, Now.AddMinutes(1));
        var cause = ProbableCauseAnalyzer.Analyze(CheckFailure.Timeout, null);

        var finding = Assert.Single(FindingRules.Uptime(site, cause));

        Assert.Equal("uptime.down", finding.RuleKey);
        Assert.Equal(FindingSeverity.Critical, finding.Severity);
        Assert.Contains(cause.Cause, finding.Evidence, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(200, true, (int)CheckFailure.None)]
    [InlineData(301, true, (int)CheckFailure.None)]
    [InlineData(404, false, (int)CheckFailure.HttpError)]
    [InlineData(503, false, (int)CheckFailure.HttpError)]
    public void Http_status_maps_to_up_or_down(int status, bool up, int failure)
    {
        var outcome = SiteCheckRunner.ToOutcome(new OutboundResponse(true, status, 50, new Uri("https://x.example"), 0, new Dictionary<string, string>(), OutboundFailureKind.None, null));

        Assert.Equal(up, outcome.IsUp);
        Assert.Equal((CheckFailure)failure, outcome.Failure);
    }

    [Fact]
    public void Transport_failures_keep_their_kind()
    {
        var outcome = SiteCheckRunner.ToOutcome(new OutboundResponse(false, null, 50, new Uri("https://x.example"), 0, new Dictionary<string, string>(), OutboundFailureKind.DnsFailure, "x"));

        Assert.False(outcome.IsUp);
        Assert.Equal(CheckFailure.DnsFailure, outcome.Failure);
    }
}
