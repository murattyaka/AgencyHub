using System.Globalization;
using AgencyHub.Infrastructure;
using AgencyHub.Modules.Actions;
using AgencyHub.Modules.Agency;
using AgencyHub.Modules.Automation;
using AgencyHub.Modules.Customization;
using AgencyHub.Modules.Settings;
using AgencyHub.Modules.Client;
using AgencyHub.Modules.Domains;
using AgencyHub.Modules.Crm;
using AgencyHub.Modules.Finance;
using AgencyHub.Modules.Sales;
using AgencyHub.Modules.Identity;
using AgencyHub.Modules.Insights;
using AgencyHub.Modules.Integrations;
using AgencyHub.Modules.Monitoring;
using AgencyHub.Modules.Performance;
using AgencyHub.Modules.Security;
using AgencyHub.Modules.Seo;
using AgencyHub.Modules.Project;
using AgencyHub.Modules.Traffic;
using AgencyHub.Modules.Website;
using AgencyHub.Modules.Work;
using AgencyHub.SharedKernel.Security;
using Microsoft.AspNetCore.DataProtection;
using Serilog;

// The Worker hosts scheduled and long-running work (uptime/SSL monitoring, SEO crawler, PageSpeed Insights).
// It runs as a Windows Service, NOT inside IIS, so app pool recycling cannot kill jobs. See ADR-003, ADR-022.
Log.Logger = new LoggerConfiguration().WriteTo.Console(formatProvider: CultureInfo.InvariantCulture).CreateLogger();

try
{
    var builder = Host.CreateApplicationBuilder(args);

    builder.Services.AddWindowsService(options => options.ServiceName = "AgencyHub Worker");
    builder.Services.AddSerilog(
        (services, logger) => logger
            .ReadFrom.Configuration(services.GetRequiredService<IConfiguration>())
            .ReadFrom.Services(services)
            .Enrich.FromLogContext(),
        preserveStaticLogger: true);

    // Shared infrastructure. Background work has no user: audit columns record "system".
    builder.Services.AddPersistenceCore();
    builder.Services.AddScoped<ICurrentUser, SystemCurrentUser>();
    builder.Services.AddOutboundAccess();
    builder.Services.AddEmail();

    // Same key ring and application name as the API: secrets encrypted there (chat channels, Google tokens)
    // must be readable here. Production: DataProtection__KeysDirectory on BOTH hosts (DEPLOYMENT_GUIDE §3).
    var dataProtection = builder.Services.AddDataProtection().SetApplicationName("AgencyHub");
    var keysDirectory = builder.Configuration["DataProtection:KeysDirectory"];
    if (!string.IsNullOrWhiteSpace(keysDirectory))
    {
        dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysDirectory));
        if (OperatingSystem.IsWindows())
        {
            dataProtection.ProtectKeysWithDpapi(protectToLocalMachine: true);
        }
    }

    // Modules (data services only; no HTTP endpoints in the Worker).
    builder.Services.AddIdentityModule();
    builder.Services.AddAgencyModule();
    builder.Services.AddClientModule();
    builder.Services.AddProjectModule();
    builder.Services.AddWebsiteModule();
    builder.Services.AddActionsModule();
    builder.Services.AddMonitoringModule();
    builder.Services.AddMonitoringEngine();
    builder.Services.AddSeoModule();
    builder.Services.AddSeoEngine();
    builder.Services.AddPerformanceModule();
    builder.Services.AddPerformanceEngine();
    builder.Services.AddSecurityModule();
    builder.Services.AddSecurityEngine();
    builder.Services.AddIntegrationsModule();
    builder.Services.AddDomainsModule();
    builder.Services.AddDomainsEngine();
    builder.Services.AddInsightsModule();
    builder.Services.AddInsightsEngine();
    builder.Services.AddTrafficModule();
    builder.Services.AddTrafficEngine();
    // Finance automation needs CRM (follow-up tasks) and Sales (expiring quotes) data services; no endpoints here.
    builder.Services.AddCrmModule();
    builder.Services.AddSalesModule();
    builder.Services.AddFinanceEngine(); // TCMB rates, e-documents, subscriptions, reminders
    // Akış Stüdyosu: workflows may create tasks (Work) and CRM follow-ups; monitoring publishes site events here.
    builder.Services.AddWorkModule();
    builder.Services.AddSettingsReaders(); // agency/platform parameters read by the engines
    builder.Services.AddCustomizationReaders(); // workflows read custom field values and forms
    builder.Services.AddAutomationModule();
    builder.Services.AddAutomationEngine();

    using var host = builder.Build();
    await host.RunAsync();
    return 0;
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "AgencyHub.Worker terminated unexpectedly");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}
