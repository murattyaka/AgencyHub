using System.Globalization;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Modules.Actions;
using AgencyHub.Modules.Identity;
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
/// Network-level failures only count when the Worker can reach its canary: an outage of the Worker's own
/// connection must not turn every customer site "down" (P-12).
/// </summary>
public sealed class CanaryTests : IAsyncLifetime
{
    private readonly SqlServerTestDatabase _database;
    private LocalSiteServer _server = null!;

    public CanaryTests(SqlServerTestDatabase database)
    {
        _database = database;
    }

    public async ValueTask InitializeAsync() => _server = await LocalSiteServer.StartAsync();

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Dns_failures_are_ignored_while_the_canary_is_down_and_counted_when_it_is_up()
    {
        var port = _server.Port.ToString(CultureInfo.InvariantCulture);
        var unreachableSite = new Uri($"http://agencyhub-test-does-not-exist.invalid:{port}/");

        // Canary on 127.0.0.2 is blocked by the test address policy → "network down".
        await using (var down = Build($"http://127.0.0.2:{port}/ok"))
        {
            var agencyId = Guid.NewGuid();
            var siteId = await CreateSiteAsync(down, agencyId, unreachableSite);
            await RunCheckAsync(down, agencyId, siteId);
            await RunCheckAsync(down, agencyId, siteId);

            using var scope = Scope(down, agencyId);
            var db = scope.ServiceProvider.GetRequiredService<MonitoringModuleDbContext>();
            Assert.NotEqual(SiteState.Down, (await db.Sites.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).State);
            Assert.Equal(0, await db.Checks.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await db.Incidents.CountAsync(TestContext.Current.CancellationToken));
        }

        // Canary reachable → the same failures are real and the site goes down.
        await using (var up = Build(_server.Url("/ok").ToString()))
        {
            var agencyId = Guid.NewGuid();
            var siteId = await CreateSiteAsync(up, agencyId, unreachableSite);
            await RunCheckAsync(up, agencyId, siteId);
            await RunCheckAsync(up, agencyId, siteId);

            using var scope = Scope(up, agencyId);
            var site = await scope.ServiceProvider.GetRequiredService<MonitoringModuleDbContext>().Sites.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(SiteState.Down, site.State);
        }
    }

    private ServiceProvider Build(string canaryUrl)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _database.ConnectionString,
            ["Email:PickupDirectory"] = Path.Combine(Path.GetTempPath(), "agencyhub-mail-" + Guid.NewGuid().ToString("N")),
            ["Outbound:AllowedPorts:0"] = _server.Port.ToString(CultureInfo.InvariantCulture),
            ["Outbound:RequestTimeout"] = "00:00:05",
            ["Monitoring:CanaryUrls:0"] = canaryUrl,
        }).Build();

        return new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConfiguration>(configuration)
            .AddSingleton<IOutboundAddressPolicy, LoopbackOnlyPolicy>()
            .AddPersistenceCore()
            .AddScoped<ICurrentUser, SystemCurrentUser>()
            .AddOutboundAccess()
            .AddEmail()
            .AddIdentityModule()
            .AddWebsiteModule()
            .AddActionsModule()
            .AddMonitoringModule()
            .AddMonitoringEngine()
            .BuildServiceProvider();
    }

    private static IServiceScope Scope(ServiceProvider services, Guid agencyId)
    {
        var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        return scope;
    }

    private static async Task<Guid> CreateSiteAsync(ServiceProvider services, Guid agencyId, Uri url)
    {
        using var scope = Scope(services, agencyId);
        var db = scope.ServiceProvider.GetRequiredService<MonitoringModuleDbContext>();
        var site = new MonitoredSite(Guid.NewGuid(), "Canary test", url.ToString(), url.Host, 60, DateTimeOffset.UtcNow);
        db.Sites.Add(site);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return site.Id;
    }

    private static async Task RunCheckAsync(ServiceProvider services, Guid agencyId, Guid siteId)
    {
        using var scope = Scope(services, agencyId);
        await scope.ServiceProvider.GetRequiredService<SiteCheckRunner>().RunAsync(siteId, TestContext.Current.CancellationToken);
    }
}
