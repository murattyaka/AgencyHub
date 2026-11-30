using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Modules.Actions;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Actions.Domain;
using AgencyHub.Modules.Actions.Infrastructure;
using AgencyHub.Modules.Automation;
using AgencyHub.Modules.Automation.Application;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Automation.Domain;
using AgencyHub.Modules.Automation.Infrastructure;
using AgencyHub.Modules.Identity;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Monitoring;
using AgencyHub.Modules.Monitoring.Application;
using AgencyHub.Modules.Monitoring.Domain;
using AgencyHub.Modules.Monitoring.Infrastructure;
using AgencyHub.Modules.Website;
using AgencyHub.SharedKernel.Security;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Api.IntegrationTests.Monitoring;

/// <summary>
/// The Worker's check pipeline composed with the real modules and SQL Server, against a local HTTP server:
/// outage → incident + probable cause + Action Center item + e-mail; recovery → everything resolved.
/// </summary>
public sealed class MonitoringFlowTests : IAsyncLifetime
{
    private readonly SqlServerTestDatabase _database;
    private readonly string _mailDirectory = Path.Combine(Path.GetTempPath(), "agencyhub-mail-" + Guid.NewGuid().ToString("N"));
    private readonly string _adminEmail = $"admin-{Guid.NewGuid():N}@test.local";
    private LocalSiteServer _server = null!;
    private ServiceProvider _services = null!;

    public MonitoringFlowTests(SqlServerTestDatabase database)
    {
        _database = database;
    }

    public async ValueTask InitializeAsync()
    {
        _server = await LocalSiteServer.StartAsync();

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _database.ConnectionString,
            ["Email:PickupDirectory"] = _mailDirectory,
            ["Outbound:AllowedPorts:0"] = _server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Outbound:RequestTimeout"] = "00:00:05",
        }).Build();

        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConfiguration>(configuration)
            .AddSingleton<IOutboundAddressPolicy, LoopbackOnlyPolicy>() // registered before AddOutboundAccess (TryAdd)
            .AddPersistenceCore()
            .AddScoped<ICurrentUser, SystemCurrentUser>()
            .AddOutboundAccess()
            .AddEmail()
            .AddIdentityModule()
            .AddWebsiteModule()
            .AddActionsModule()
            .AddMonitoringModule()
            .AddMonitoringEngine()
            .AddAutomationModule(); // site down / recovery are workflow triggers

        _services = services.BuildServiceProvider();
    }

    [Fact]
    public async Task Outage_creates_incident_action_and_email_and_recovery_resolves_them()
    {
        var agencyId = Guid.NewGuid();
        await ProvisionAdminAsync(agencyId);
        var (siteId, websiteId) = await CreateSiteAsync(agencyId, _server.Url("/toggle"));
        await PublishDownWorkflowAsync(agencyId);

        // 1) Healthy.
        await RunCheckAsync(agencyId, siteId);

        // 2) Outage: first failure is tolerated, second declares the site down.
        _server.ToggleStatus = 503;
        await RunCheckAsync(agencyId, siteId);
        Assert.Equal(SiteState.Up, (await LoadSiteAsync(agencyId, siteId)).State);
        await RunCheckAsync(agencyId, siteId);

        var downSite = await LoadSiteAsync(agencyId, siteId);
        Assert.Equal(SiteState.Down, downSite.State);
        var incident = await SingleAsync<MonitoringModuleDbContext, Incident>(agencyId, db => db.Incidents);
        Assert.Null(incident.ResolvedAtUtc);
        Assert.Contains("503", incident.Cause, StringComparison.Ordinal);
        Assert.Contains("uygulama havuzu", incident.Recommendation, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(incident.DownNotifiedAtUtc);

        var downAction = await SingleAsync<ActionsModuleDbContext, ActionItem>(agencyId, db => db.Actions.Where(a => a.RuleKey == "uptime.down"));
        Assert.Equal(ActionStatus.Open, downAction.Status);
        Assert.Equal(FindingSeverity.Critical, downAction.Severity);
        Assert.Equal(websiteId, downAction.WebsiteId);

        // Akış Stüdyosu: the outage is queued once for the agency's "site down" workflow (no workflow for recovery).
        var queued = await SingleAsync<AutomationModuleDbContext, InboxEvent>(agencyId, db => db.Events);
        Assert.Equal((AutomationEventTypes.WebsiteDown, $"incident-down:{incident.Id}"), (queued.Type, queued.SourceKey));
        Assert.Equal(websiteId.ToString(), AutomationJson.ReadData(queued.DataJson)["websiteId"]);
        Assert.Equal("Down", AutomationJson.ReadData(queued.DataJson)["siteStatus"]);
        Assert.Equal("Down", (await RefreshAsync(agencyId, AutomationEventTypes.WebsiteDown, websiteId))?["siteStatus"]);
        Assert.Null(await RefreshAsync(agencyId, AutomationEventTypes.WebsiteDown, Guid.NewGuid())); // unknown site

        var downMail = Assert.Single(Directory.GetFiles(_mailDirectory, "*.eml"));
        Assert.Contains($"To: {_adminEmail}", await File.ReadAllTextAsync(downMail, TestContext.Current.CancellationToken), StringComparison.Ordinal);

        // 3) Recovery.
        _server.ToggleStatus = 200;
        await RunCheckAsync(agencyId, siteId);

        Assert.Equal(SiteState.Up, (await LoadSiteAsync(agencyId, siteId)).State);
        Assert.Equal("Up", (await RefreshAsync(agencyId, AutomationEventTypes.WebsiteDown, websiteId))?["siteStatus"]); // a waiting "site down" flow sees the recovery
        var resolved = await SingleAsync<MonitoringModuleDbContext, Incident>(agencyId, db => db.Incidents);
        Assert.NotNull(resolved.ResolvedAtUtc);
        Assert.NotNull(resolved.RecoveryNotifiedAtUtc);
        var resolvedAction = await SingleAsync<ActionsModuleDbContext, ActionItem>(agencyId, db => db.Actions.Where(a => a.RuleKey == "uptime.down"));
        Assert.Equal(ActionStatus.Resolved, resolvedAction.Status);
        Assert.True(resolvedAction.ResolvedAutomatically);
        Assert.Equal(2, Directory.GetFiles(_mailDirectory, "*.eml").Length);

        Assert.Equal(1, await CountAsync<AutomationModuleDbContext, InboxEvent>(agencyId, db => db.Events));

        // Every check is recorded.
        Assert.Equal(4, await CountAsync<MonitoringModuleDbContext, CheckResult>(agencyId, db => db.Checks));

        // 4) Another agency sees none of it.
        var other = Guid.NewGuid();
        Assert.Equal(0, await CountAsync<MonitoringModuleDbContext, Incident>(other, db => db.Incidents));
        Assert.Equal(0, await CountAsync<ActionsModuleDbContext, ActionItem>(other, db => db.Actions));
    }

    [Fact]
    public async Task Plain_http_site_without_security_headers_gets_actions()
    {
        var agencyId = Guid.NewGuid();
        var (siteId, _) = await CreateSiteAsync(agencyId, _server.Url("/redirect-ok"));

        await RunCheckAsync(agencyId, siteId);

        using var scope = TenantScope(agencyId);
        var rules = await scope.ServiceProvider.GetRequiredService<ActionsModuleDbContext>().Actions
            .Select(a => a.RuleKey).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Contains("ssl.no-https", rules);
        Assert.Contains("headers.csp", rules);
        Assert.DoesNotContain("headers.nosniff", rules); // /ok sends nosniff
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _server.DisposeAsync();
        if (Directory.Exists(_mailDirectory))
        {
            Directory.Delete(_mailDirectory, recursive: true);
        }
    }

    private async Task PublishDownWorkflowAsync(Guid agencyId)
    {
        var definition = new WorkflowDefinition(
            new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.WebsiteDown, null),
            null,
            [new ActionDefinition(AutomationCatalog.TaskAction, new Dictionary<string, string?> { ["title"] = "{{websiteName}} erişilemiyor", ["priority"] = "Urgent" })]);
        var json = AutomationJson.Serialize(definition);

        using var scope = TenantScope(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<AutomationModuleDbContext>();
        var workflow = new Workflow("Site çökünce görev", null, json);
        db.Workflows.Add(workflow);
        db.Versions.Add(new WorkflowVersion(workflow.Id, 1, json, DateTimeOffset.UtcNow, null));
        workflow.Publish(1, TriggerKind.Event, AutomationEventTypes.WebsiteDown, null);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private IServiceScope TenantScope(Guid agencyId)
    {
        var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        return scope;
    }

    private async Task ProvisionAdminAsync(Guid agencyId)
    {
        using var scope = TenantScope(agencyId);
        await scope.ServiceProvider.GetRequiredService<IIdentityProvisioning>().CreateUserWithMembershipAsync(
            new CreateAgencyUserRequest(_adminEmail, "Admin", TestUsers.DefaultPassword, AgencyRole.Owner),
            TestContext.Current.CancellationToken);
    }

    private async Task<(Guid SiteId, Guid WebsiteId)> CreateSiteAsync(Guid agencyId, Uri url)
    {
        using var scope = TenantScope(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<MonitoringModuleDbContext>();
        var websiteId = Guid.NewGuid();
        var site = new MonitoredSite(websiteId, "Yerel test sitesi", url.ToString(), url.Host, 60, DateTimeOffset.UtcNow);
        db.Sites.Add(site);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return (site.Id, websiteId);
    }

    private async Task<IReadOnlyDictionary<string, string?>?> RefreshAsync(Guid agencyId, string eventType, Guid websiteId)
    {
        using var scope = TenantScope(agencyId);
        var refresher = scope.ServiceProvider.GetServices<IAutomationDataRefresher>().Single(r => r.EventType == eventType);
        return await refresher.RefreshAsync(new Dictionary<string, string?> { ["websiteId"] = websiteId.ToString() }, TestContext.Current.CancellationToken);
    }

    private async Task RunCheckAsync(Guid agencyId, Guid siteId)
    {
        using var scope = TenantScope(agencyId);
        await scope.ServiceProvider.GetRequiredService<SiteCheckRunner>().RunAsync(siteId, TestContext.Current.CancellationToken);
    }

    private async Task<MonitoredSite> LoadSiteAsync(Guid agencyId, Guid siteId) =>
        await SingleAsync<MonitoringModuleDbContext, MonitoredSite>(agencyId, db => db.Sites.Where(s => s.Id == siteId));

    private async Task<TEntity> SingleAsync<TContext, TEntity>(Guid agencyId, Func<TContext, IQueryable<TEntity>> query)
        where TContext : DbContext
        where TEntity : class
    {
        using var scope = TenantScope(agencyId);
        return await query(scope.ServiceProvider.GetRequiredService<TContext>()).AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
    }

    private async Task<int> CountAsync<TContext, TEntity>(Guid agencyId, Func<TContext, IQueryable<TEntity>> query)
        where TContext : DbContext
    {
        using var scope = TenantScope(agencyId);
        return await query(scope.ServiceProvider.GetRequiredService<TContext>()).CountAsync(TestContext.Current.CancellationToken);
    }
}
