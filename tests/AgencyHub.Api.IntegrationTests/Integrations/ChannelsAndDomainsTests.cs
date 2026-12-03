using System.Net;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure.NameResolution;
using AgencyHub.Modules.Actions.Domain;
using AgencyHub.Modules.Actions.Infrastructure;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Domains.Application;
using AgencyHub.Modules.Domains.Domain;
using AgencyHub.Modules.Domains.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Integrations.Application;
using AgencyHub.Modules.Integrations.Contracts;
using AgencyHub.Modules.Integrations.Domain;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgencyHub.Api.IntegrationTests.Integrations;

public sealed class ChannelsApiTests : IClassFixture<ApiFactory>
{
    private const string BotToken = "123456789:AAHdqTcvCH1vGWJxfSeofSAs0K5PALDsaw";
    private readonly ApiFactory _factory;

    public ChannelsApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Secrets_are_write_only_and_stored_encrypted()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();

        using var created = await owner.Http.PostJsonAsync("/api/v1/integrations/channels", new
        {
            name = "Operasyon",
            kind = "Telegram",
            events = "SiteDown, SiteRecovered",
            isEnabled = true,
            botToken = BotToken,
            chatId = "-1001234567890",
        });
        var body = await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.DoesNotContain("AAHdqTcvCH1vGWJxfSeofSAs0K5PALDsaw", body, StringComparison.Ordinal);
        Assert.Contains("bot 123456789", body, StringComparison.Ordinal);

        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(owner.User.AgencyId);
        var stored = await scope.ServiceProvider.GetRequiredService<AgencyHub.Modules.Integrations.Infrastructure.IntegrationsModuleDbContext>()
            .Channels.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("AAHdq", stored.SettingsProtected, StringComparison.Ordinal);
        Assert.Equal(BotToken, scope.ServiceProvider.GetRequiredService<ChannelSecrets>().Unprotect(stored.SettingsProtected)!.BotToken);

        // Updating without secrets keeps them.
        var updated = await (await owner.Http.PutJsonAsync($"/api/v1/integrations/channels/{stored.Id}", new
        {
            name = "Operasyon 2",
            kind = "Telegram",
            events = "SiteDown",
            isEnabled = false,
        })).ReadAsync<ChannelResponse>();
        Assert.Equal(("Operasyon 2", AgencyNotificationKind.SiteDown, false), (updated.Name, updated.Events, updated.IsEnabled));
        Assert.Equal(stored.Target, updated.Target);
    }

    [Fact]
    public async Task Webhook_urls_outside_the_allow_list_are_rejected()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();

        foreach (var url in new[] { "https://169.254.169.254/latest", "http://contoso.webhook.office.com/x", "https://intranet.local/hook", "https://api.telegram.org/bot1:x/sendMessage" })
        {
            using var response = await owner.Http.PostJsonAsync("/api/v1/integrations/channels", new { name = "Teams", kind = "Teams", events = "SiteDown", isEnabled = true, webhookUrl = url });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }

        using var ok = await owner.Http.PostJsonAsync("/api/v1/integrations/channels", new
        {
            name = "Teams", kind = "Teams", events = "SiteDown", isEnabled = true, webhookUrl = "https://contoso.webhook.office.com/webhookb2/abc/IncomingWebhook/def",
        });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.DoesNotContain("IncomingWebhook", await ok.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_admins_manage_channels_and_only_their_own()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);
        using var foreign = await _factory.CreateAgencyUserClientAsync();
        var id = await owner.Http.CreateAndReadIdAsync("/api/v1/integrations/channels", new
        {
            name = "Ops", kind = "Telegram", events = "SiteDown", isEnabled = true, botToken = BotToken, chatId = "@agencyops",
        });

        using var memberList = await member.Http.GetPathAsync("/api/v1/integrations/channels");
        using var foreignDelete = await foreign.Http.DeletePathAsync($"/api/v1/integrations/channels/{id}");
        var foreignList = await (await foreign.Http.GetPathAsync("/api/v1/integrations/channels")).ReadAsync<List<ChannelResponse>>();

        Assert.Equal(HttpStatusCode.Forbidden, memberList.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignDelete.StatusCode);
        Assert.Empty(foreignList);
    }
}

/// <summary>Domain checks with deterministic RDAP/DNS fakes: findings, NS change detection, unknown ≠ missing.</summary>
public sealed class DomainCheckFlowTests : IDisposable
{
    private readonly FakeDns _dns = new();
    private readonly List<AutomationEvent> _published = [];
    private readonly ApiFactory _factory;

    public DomainCheckFlowTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(database.ConnectionString, configureTestServices: services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IDnsRecordResolver>(_dns));
            services.AddSingleton<IRdapClient>(new FixedRdap(DateTimeOffset.UtcNow.AddDays(10)));
            services.AddSingleton<IAutomationEventPublisher>(new CapturingPublisher(_published));
            services.AddScoped<DomainChecker>();
        });
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Check_reports_expiry_and_email_findings_and_detects_name_server_changes()
    {
        var ct = TestContext.Current.CancellationToken;
        var agencyId = Guid.NewGuid();
        var websiteId = Guid.NewGuid();
        Guid profileId;
        using (var scope = Scope(agencyId))
        {
            var db = scope.ServiceProvider.GetRequiredService<DomainsModuleDbContext>();
            var profile = new DomainProfile(websiteId, "www.ornek-ajans.com.tr");
            db.Profiles.Add(profile);
            await db.SaveChangesAsync(ct);
            profileId = profile.Id;
        }

        _dns.Ns = ["ns1.old.example"];
        await CheckAsync(agencyId, profileId);
        _dns.Ns = ["ns1.attacker.example"];
        _dns.Txt["ornek-ajans.com.tr"] = ["v=spf1 include:spf.protection.outlook.com -all"];
        await CheckAsync(agencyId, profileId);

        using (var scope = Scope(agencyId))
        {
            var profile = await scope.ServiceProvider.GetRequiredService<DomainsModuleDbContext>().Profiles.AsNoTracking().SingleAsync(ct);
            Assert.Equal("ornek-ajans.com.tr", profile.Domain);
            Assert.Equal("ns1.old.example", profile.PreviousNameServers);
            Assert.StartsWith("v=spf1", profile.SpfRecord, StringComparison.Ordinal);

            var rules = await scope.ServiceProvider.GetRequiredService<ActionsModuleDbContext>().Actions.AsNoTracking()
                .Where(a => a.WebsiteId == websiteId && a.Status == ActionStatus.Open).Select(a => a.RuleKey).OrderBy(r => r).ToListAsync(ct);
            Assert.Equal(["domain.expiring", "domain.nameservers-changed", "email.dmarc-missing"], rules); // SPF fixed in 2nd check
        }

        // The registration ends in 10 days (< 30): workflows get "domain.expiring" with the domain and the registrar;
        // the key carries the expiry date, so the repeated check publishes the same key (stored once by the inbox).
        var expiring = _published.Where(e => e.Type == AutomationEventTypes.DomainExpiring).ToList();
        Assert.Equal(2, expiring.Count);
        Assert.Single(expiring.Select(e => e.SourceKey).Distinct());
        Assert.Equal("ornek-ajans.com.tr", expiring[0].Data["domain"]);
        Assert.Equal("Test Registrar", expiring[0].Data["registrar"]);
        Assert.Equal(websiteId.ToString(), expiring[0].Data["websiteId"]);
        // A DNS outage must not resolve (or invent) e-mail findings.
        _dns.Fail = true;
        await CheckAsync(agencyId, profileId);
        using (var scope = Scope(agencyId))
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<ActionsModuleDbContext>().Actions
                .AnyAsync(a => a.RuleKey == "email.dmarc-missing" && a.Status == ActionStatus.Open, ct));
        }
    }

    private async Task CheckAsync(Guid agencyId, Guid profileId)
    {
        using var scope = Scope(agencyId);
        await scope.ServiceProvider.GetRequiredService<DomainChecker>().CheckAsync(profileId, TestContext.Current.CancellationToken);
    }

    private IServiceScope Scope(Guid agencyId)
    {
        var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        return scope;
    }

    private sealed class CapturingPublisher(List<AutomationEvent> sink) : IAutomationEventPublisher
    {
        public Task PublishAsync(AutomationEvent automationEvent, CancellationToken cancellationToken)
        {
            sink.Add(automationEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedRdap(DateTimeOffset expires) : IRdapClient
    {
        public Task<RdapResult> LookupAsync(string domain, CancellationToken cancellationToken) =>
            Task.FromResult(new RdapResult(RdapStatus.Ok, expires, null, "Test Registrar"));
    }

    private sealed class FakeDns : IDnsRecordResolver
    {
        public Dictionary<string, string[]> Txt { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string[] Ns { get; set; } = [];

        public bool Fail { get; set; }

        public Task<DnsQueryResult> GetTxtAsync(string name, CancellationToken cancellationToken) =>
            Task.FromResult(Fail ? new DnsQueryResult(DnsQueryStatus.Failed, [], "timeout")
                : Txt.TryGetValue(name, out var records) ? new DnsQueryResult(DnsQueryStatus.Ok, records) : DnsQueryResult.NotFound);

        public Task<(DnsQueryStatus Status, IReadOnlyList<MxRecord> Records)> GetMxAsync(string name, CancellationToken cancellationToken) =>
            Task.FromResult<(DnsQueryStatus, IReadOnlyList<MxRecord>)>(Fail ? (DnsQueryStatus.Failed, []) : (DnsQueryStatus.Ok, [new MxRecord(10, "mx.example")]));

        public Task<DnsQueryResult> GetNsAsync(string name, CancellationToken cancellationToken) =>
            Task.FromResult(Fail ? new DnsQueryResult(DnsQueryStatus.Failed, []) : new DnsQueryResult(DnsQueryStatus.Ok, Ns));
    }
}
