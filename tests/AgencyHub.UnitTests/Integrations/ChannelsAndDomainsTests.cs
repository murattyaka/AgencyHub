using System.Text.Json;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Domains.Application;
using AgencyHub.Modules.Domains.Domain;
using AgencyHub.Modules.Integrations.Application;
using AgencyHub.Modules.Integrations.Contracts;

namespace AgencyHub.UnitTests.Integrations;

public sealed class WebhookAndPayloadTests
{
    private static readonly string[] Suffixes = new WebhookOptions().AllowedHostSuffixes;

    [Theory]
    [InlineData("https://contoso.webhook.office.com/webhookb2/abc", true)]
    [InlineData("https://prod-12.westeurope.logic.azure.com:443/workflows/x/triggers/manual/paths/invoke?sig=y", true)]
    [InlineData("https://api.telegram.org/bot1:abc/sendMessage", true)]
    [InlineData("http://contoso.webhook.office.com/x", false)]               // not HTTPS
    [InlineData("https://contoso.webhook.office.com:8443/x", false)]         // other port
    [InlineData("https://evilwebhook.office.com/x", false)]                  // suffix without a dot boundary
    [InlineData("https://webhook.office.com.evil.example/x", false)]         // allowed name as a prefix
    [InlineData("https://user:pass@contoso.webhook.office.com/x", false)]    // credentials in URL
    [InlineData("https://169.254.169.254/latest/meta-data", false)]
    public void Only_https_443_on_allow_listed_hosts_is_accepted(string url, bool allowed)
    {
        Assert.Equal(allowed, WebhookClient.IsAllowed(new Uri(url), Suffixes));
    }

    [Fact]
    public void Teams_payload_is_an_adaptive_card_with_facts_and_link()
    {
        var json = ChannelDelivery.TeamsPayload(new AgencyNotification(
            AgencyNotificationKind.SiteDown, "Site çöktü", [new NotificationFact("Site", "https://a.example")], "https://app.example/uptime"));

        using var doc = JsonDocument.Parse(json);
        var attachment = doc.RootElement.GetProperty("attachments")[0];
        Assert.Equal("application/vnd.microsoft.card.adaptive", attachment.GetProperty("contentType").GetString());
        var card = attachment.GetProperty("content");
        Assert.Equal("AdaptiveCard", card.GetProperty("type").GetString());
        Assert.Equal("Site", card.GetProperty("body")[1].GetProperty("facts")[0].GetProperty("title").GetString());
        Assert.Equal("https://app.example/uptime", card.GetProperty("actions")[0].GetProperty("url").GetString());
    }

    [Fact]
    public void Telegram_payload_is_plain_text_so_names_cannot_inject_markup()
    {
        var json = ChannelDelivery.TelegramPayload("-100123", new AgencyNotification(
            AgencyNotificationKind.SiteRecovered, "<b>site</b> geri döndü", [new NotificationFact("Süre", "5 dk")]));

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("-100123", doc.RootElement.GetProperty("chat_id").GetString());
        Assert.Equal("<b>site</b> geri döndü\nSüre: 5 dk", doc.RootElement.GetProperty("text").GetString());
        Assert.False(doc.RootElement.TryGetProperty("parse_mode", out _));
    }

    [Theory]
    [InlineData("123456789:AAHdqTcvCH1vGWJxfSeofSAs0K5PALDsaw", true)]
    [InlineData("123:short", false)]
    [InlineData("abc:AAHdqTcvCH1vGWJxfSeofSAs0K5PALDsaw", false)]
    public void Telegram_bot_token_format_is_validated(string token, bool valid)
    {
        Assert.Equal(valid, ChannelRequestValidator.BotTokenPattern().IsMatch(token));
    }
}

public sealed class DomainRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);

    private static DomainProfile Profile(DateTimeOffset? expires)
    {
        var p = new DomainProfile(Guid.NewGuid(), "www.ornek.com.tr");
        p.RecordRegistration(RdapStatus.Ok, expires, null, "Örnek Registrar");
        return p;
    }

    [Theory]
    [InlineData("www.ornek.com.tr", "ornek.com.tr")]
    [InlineData("shop.example.co.uk", "example.co.uk")]
    [InlineData("a.b.example.com", "example.com")]
    [InlineData("example.com", "example.com")]
    public void Registrable_domain_handles_second_level_suffixes(string host, string expected)
    {
        Assert.Equal(expected, RegistrableDomain.From(host));
    }

    [Theory]
    [InlineData(-1, "domain.expired", FindingSeverity.Critical)]
    [InlineData(5, "domain.expiring", FindingSeverity.Critical)]
    [InlineData(20, "domain.expiring", FindingSeverity.High)]
    [InlineData(90, null, null)]
    public void Expiry_thresholds(int daysLeft, string? rule, FindingSeverity? severity)
    {
        var finding = DomainRules.DomainFindings(Profile(Now.AddDays(daysLeft).AddHours(1)), Now).SingleOrDefault();

        Assert.Equal(rule, finding?.RuleKey);
        Assert.Equal(severity, finding?.Severity);
    }

    [Fact]
    public void Name_server_change_is_reported_for_seven_days()
    {
        var p = Profile(null);
        p.RecordNameServers(["ns1.old.example", "ns2.old.example"], Now.AddDays(-10));
        p.RecordNameServers(["ns1.old.example", "ns2.old.example"], Now.AddDays(-9));
        Assert.Empty(DomainRules.DomainFindings(p, Now)); // unchanged

        p.RecordNameServers(["ns1.new.example"], Now);
        var finding = Assert.Single(DomainRules.DomainFindings(p, Now.AddDays(1)));
        Assert.Contains("ns1.old.example ns2.old.example → ns1.new.example", finding.Evidence, StringComparison.Ordinal);
        Assert.Empty(DomainRules.DomainFindings(p, Now.AddDays(8)));
    }

    [Fact]
    public void Email_authentication_rules()
    {
        static string[] Rules(string[] spf, string[] dmarc, bool mx = true) =>
            DomainRules.EmailFindings(spf, dmarc, mx, "ornek.com").Select(f => f.RuleKey).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["email.dmarc-missing", "email.spf-missing"], Rules([], []));
        Assert.Equal(["email.spf-invalid"], Rules(["v=spf1 -all", "v=spf1 include:x ~all"], ["v=DMARC1; p=reject"]));
        Assert.Equal(["email.spf-permissive"], Rules(["v=spf1 include:x +all"], ["v=DMARC1; p=reject"]));
        Assert.Equal(["email.spf-permissive"], Rules(["v=spf1 all"], ["v=DMARC1; p=reject"]));
        Assert.Equal(["email.spf-weak"], Rules(["v=spf1 include:x"], ["v=DMARC1; p=quarantine"]));
        Assert.Equal(["email.dmarc-monitoring"], Rules(["v=spf1 include:x -all"], ["v=DMARC1; p = none; rua=mailto:a@b"]));
        Assert.Empty(Rules(["v=spf1 redirect=_spf.example.com"], ["v=DMARC1; p=reject"]));
        Assert.Equal(FindingSeverity.Low, DomainRules.EmailFindings([], ["v=DMARC1; p=reject"], hasMx: false, "ornek.com").Single().Severity);
    }

    [Fact]
    public void Rdap_response_yields_expiry_registration_and_registrar()
    {
        const string json = """
            {"objectClassName":"domain","ldhName":"EXAMPLE.COM",
             "events":[{"eventAction":"registration","eventDate":"1995-08-14T04:00:00Z"},
                       {"eventAction":"expiration","eventDate":"2027-08-13T04:00:00Z"}],
             "entities":[{"roles":["registrar"],"vcardArray":["vcard",[["version",{},"text","4.0"],["fn",{},"text","RESERVED-IANA"]]]}]}
            """;

        var result = RdapClient.Parse(json);

        Assert.Equal(RdapStatus.Ok, result.Status);
        Assert.Equal(new DateTimeOffset(2027, 8, 13, 4, 0, 0, TimeSpan.Zero), result.Expires);
        Assert.Equal("RESERVED-IANA", result.Registrar);
    }

    [Fact]
    public void Rdap_bootstrap_maps_tlds_to_https_servers()
    {
        const string json = """{"services":[[["com","net"],["https://rdap.verisign.com/com/v1/"]],[["xyz"],["http://only-http.example/"]]]}""";

        var map = RdapClient.ParseBootstrap(json);

        Assert.Equal("https://rdap.verisign.com/com/v1/", map["net"]);
        Assert.False(map.ContainsKey("xyz")); // plain HTTP servers are ignored
    }
}
