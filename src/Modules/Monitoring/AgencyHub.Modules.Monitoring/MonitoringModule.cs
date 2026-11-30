using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Monitoring.Application;
using AgencyHub.Modules.Monitoring.Infrastructure;
using AgencyHub.SharedKernel.Pagination;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Monitoring;

public static class MonitoringModule
{
    /// <summary>Data and read services (API and Worker).</summary>
    public static IServiceCollection AddMonitoringModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<MonitoringModuleDbContext>(MonitoringModuleDbContext.Schema);
        services.AddOptions<MonitoringOptions>().BindConfiguration(MonitoringOptions.SectionName);
        services.AddScoped<MonitoringQueries>();
        services.AddScoped<AgencyHub.Modules.Insights.Contracts.ISiteMetricsProvider, MonitoringMetrics>();
        services.AddScoped<AgencyHub.Modules.Automation.Contracts.IAutomationDataRefresher>(sp => new SiteAutomationRefresher(sp.GetRequiredService<MonitoringModuleDbContext>(), AgencyHub.Modules.Automation.Contracts.AutomationEventTypes.WebsiteDown));
        services.AddScoped<AgencyHub.Modules.Automation.Contracts.IAutomationDataRefresher>(sp => new SiteAutomationRefresher(sp.GetRequiredService<MonitoringModuleDbContext>(), AgencyHub.Modules.Automation.Contracts.AutomationEventTypes.WebsiteRecovered));
        return services;
    }

    /// <summary>
    /// Check engine and scheduler. Worker host only: requires AddOutboundAccess(), AddEmail(),
    /// and the Website, Identity and Actions modules.
    /// </summary>
    public static IServiceCollection AddMonitoringEngine(this IServiceCollection services)
    {
        services.AddScoped<SiteCheckRunner>();
        services.AddScoped<MonitoringNotifier>();
        services.AddSingleton<NetworkCanary>();
        services.AddHostedService<MonitoringScheduler>();
        return services;
    }

    public static IEndpointRouteBuilder MapMonitoringEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/monitoring").WithTags("Monitoring").RequireAuthorization(AuthorizationPolicies.AgencyMember);

        group.MapGet("/overview", async (MonitoringQueries q, CancellationToken ct) => TypedResults.Ok(await q.OverviewAsync(ct)))
            .WithName("MonitoringOverview");
        group.MapGet("/sites", async (MonitoringQueries q, CancellationToken ct) => TypedResults.Ok(await q.SitesAsync(ct)))
            .WithName("MonitoredSites");
        group.MapGet("/sites/{websiteId:guid}/checks", ChecksAsync).WithName("MonitoringChecks");
        group.MapGet("/incidents", IncidentsAsync).WithName("MonitoringIncidents");
        group.MapPost("/sites/{websiteId:guid}/check-now", CheckNowAsync)
            .RequireAuthorization(AuthorizationPolicies.AgencyEditor)
            .WithName("MonitoringCheckNow");

        return endpoints;
    }

    private static async Task<Ok<IReadOnlyList<CheckPoint>>> ChecksAsync(
        Guid websiteId, int? hours, MonitoringQueries queries, CancellationToken cancellationToken) =>
        TypedResults.Ok(await queries.ChecksAsync(websiteId, hours ?? 24, cancellationToken));

    private static async Task<Ok<PagedResult<IncidentResponse>>> IncidentsAsync(
        [AsParameters] IncidentQuery query, MonitoringQueries queries, CancellationToken cancellationToken) =>
        TypedResults.Ok(await queries.IncidentsAsync(query, cancellationToken));

    private static async Task<Accepted> CheckNowAsync(Guid websiteId, MonitoringQueries queries, CancellationToken cancellationToken)
    {
        await queries.RequestCheckAsync(websiteId, cancellationToken);
        return TypedResults.Accepted((string?)null);
    }
}
