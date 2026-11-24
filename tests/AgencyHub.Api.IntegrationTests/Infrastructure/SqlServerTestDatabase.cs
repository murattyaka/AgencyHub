using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.Modules.Actions.Infrastructure;
using AgencyHub.Modules.Agency.Infrastructure;
using AgencyHub.Modules.Monitoring.Infrastructure;
using AgencyHub.Modules.Performance.Infrastructure;
using AgencyHub.Modules.Security.Infrastructure;
using AgencyHub.Modules.Seo.Infrastructure;
using AgencyHub.Modules.Client.Infrastructure;
using AgencyHub.Modules.Crm.Infrastructure;
using AgencyHub.Modules.Domains.Infrastructure;
using AgencyHub.Modules.Identity.Infrastructure;
using AgencyHub.Modules.Insights.Infrastructure;
using AgencyHub.Modules.Integrations.Infrastructure;
using AgencyHub.Modules.Project.Infrastructure;
using AgencyHub.Modules.Sales.Infrastructure;
using AgencyHub.Modules.Finance.Infrastructure;
using AgencyHub.Modules.Traffic.Infrastructure;
using AgencyHub.Modules.Website.Infrastructure;
using AgencyHub.Modules.Work.Infrastructure;
using AgencyHub.Modules.Automation.Infrastructure;
using AgencyHub.Modules.Customization.Infrastructure;
using AgencyHub.Modules.Settings.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

[assembly: AssemblyFixture(typeof(AgencyHub.Api.IntegrationTests.Infrastructure.SqlServerTestDatabase))]

namespace AgencyHub.Api.IntegrationTests.Infrastructure;

/// <summary>
/// One real SQL Server database per test run, created from every module's migrations and dropped afterwards.
/// Server: AGENCYHUB_TEST_SQLSERVER environment variable, default <c>.\SQLEXPRESS</c> (Windows authentication).
/// Only databases named AgencyHub_Test_* are ever created or dropped.
/// </summary>
public sealed class SqlServerTestDatabase : IAsyncLifetime
{
    public SqlServerTestDatabase()
    {
        var server = Environment.GetEnvironmentVariable("AGENCYHUB_TEST_SQLSERVER") ?? @".\SQLEXPRESS";
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = server,
            InitialCatalog = $"AgencyHub_Test_{Guid.NewGuid():N}",
            TrustServerCertificate = true,
        };

        // CI (Linux container) has no Windows authentication: AGENCYHUB_TEST_SQLUSER / AGENCYHUB_TEST_SQLPASSWORD.
        var user = Environment.GetEnvironmentVariable("AGENCYHUB_TEST_SQLUSER");
        if (string.IsNullOrEmpty(user))
        {
            builder.IntegratedSecurity = true;
        }
        else
        {
            builder.UserID = user;
            builder.Password = Environment.GetEnvironmentVariable("AGENCYHUB_TEST_SQLPASSWORD");
        }

        ConnectionString = builder.ConnectionString;
    }

    public string ConnectionString { get; }

    public async ValueTask InitializeAsync()
    {
        await MigrateAsync<IdentityModuleDbContext>(o => new IdentityModuleDbContext(o, new TenantContext()), IdentityModuleDbContext.Schema);
        await MigrateAsync<AgencyModuleDbContext>(o => new AgencyModuleDbContext(o, new TenantContext()), AgencyModuleDbContext.Schema);
        await MigrateAsync<ClientModuleDbContext>(o => new ClientModuleDbContext(o, new TenantContext()), ClientModuleDbContext.Schema);
        await MigrateAsync<ProjectModuleDbContext>(o => new ProjectModuleDbContext(o, new TenantContext()), ProjectModuleDbContext.Schema);
        await MigrateAsync<WebsiteModuleDbContext>(o => new WebsiteModuleDbContext(o, new TenantContext()), WebsiteModuleDbContext.Schema);
        await MigrateAsync<ActionsModuleDbContext>(o => new ActionsModuleDbContext(o, new TenantContext()), ActionsModuleDbContext.Schema);
        await MigrateAsync<MonitoringModuleDbContext>(o => new MonitoringModuleDbContext(o, new TenantContext()), MonitoringModuleDbContext.Schema);
        await MigrateAsync<SeoModuleDbContext>(o => new SeoModuleDbContext(o, new TenantContext()), SeoModuleDbContext.Schema);
        await MigrateAsync<PerformanceModuleDbContext>(o => new PerformanceModuleDbContext(o, new TenantContext()), PerformanceModuleDbContext.Schema);
        await MigrateAsync<WorkModuleDbContext>(o => new WorkModuleDbContext(o, new TenantContext()), WorkModuleDbContext.Schema);
        await MigrateAsync<AutomationModuleDbContext>(o => new AutomationModuleDbContext(o, new TenantContext()), AutomationModuleDbContext.Schema);
        await MigrateAsync<CustomizationModuleDbContext>(o => new CustomizationModuleDbContext(o, new TenantContext()), CustomizationModuleDbContext.Schema);
        await MigrateAsync<SettingsModuleDbContext>(o => new SettingsModuleDbContext(o, new TenantContext()), SettingsModuleDbContext.Schema);
        await MigrateAsync<SecurityModuleDbContext>(o => new SecurityModuleDbContext(o, new TenantContext()), SecurityModuleDbContext.Schema);
        await MigrateAsync<IntegrationsModuleDbContext>(o => new IntegrationsModuleDbContext(o, new TenantContext()), IntegrationsModuleDbContext.Schema);
        await MigrateAsync<DomainsModuleDbContext>(o => new DomainsModuleDbContext(o, new TenantContext()), DomainsModuleDbContext.Schema);
        await MigrateAsync<InsightsModuleDbContext>(o => new InsightsModuleDbContext(o, new TenantContext()), InsightsModuleDbContext.Schema);
        await MigrateAsync<TrafficModuleDbContext>(o => new TrafficModuleDbContext(o, new TenantContext()), TrafficModuleDbContext.Schema);
        await MigrateAsync<CrmModuleDbContext>(o => new CrmModuleDbContext(o, new TenantContext()), CrmModuleDbContext.Schema);
        await MigrateAsync<SalesModuleDbContext>(o => new SalesModuleDbContext(o, new TenantContext()), SalesModuleDbContext.Schema);
        await MigrateAsync<FinanceModuleDbContext>(o => new FinanceModuleDbContext(o, new TenantContext()), FinanceModuleDbContext.Schema);
    }

    public async ValueTask DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        await using var context = Create<IdentityModuleDbContext>(o => new IdentityModuleDbContext(o, new TenantContext()), IdentityModuleDbContext.Schema);
        await context.Database.EnsureDeletedAsync();
    }

    private async Task MigrateAsync<TContext>(Func<DbContextOptions<TContext>, TContext> factory, string schema)
        where TContext : TenantAwareDbContext
    {
        await using var context = Create(factory, schema);
        await context.Database.MigrateAsync();
    }

    private TContext Create<TContext>(Func<DbContextOptions<TContext>, TContext> factory, string schema)
        where TContext : TenantAwareDbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        builder.UseModuleSqlServer(ConnectionString, schema);
        return factory(builder.Options);
    }
}
