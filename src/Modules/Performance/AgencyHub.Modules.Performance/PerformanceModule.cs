using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Performance.Application;
using AgencyHub.Modules.Performance.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Performance;

public static class PerformanceModule
{
    /// <summary>Data and read services (API and Worker).</summary>
    public static IServiceCollection AddPerformanceModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<PerformanceModuleDbContext>(PerformanceModuleDbContext.Schema);
        services.AddOptions<PerformanceOptions>().BindConfiguration(PerformanceOptions.SectionName);
        services.AddScoped<PerformanceQueries>();
        services.AddScoped<AgencyHub.Modules.Insights.Contracts.ISiteMetricsProvider, PerformanceMetrics>();
        return services;
    }

    /// <summary>PageSpeed Insights runner and scheduler. Worker host only: requires AddOutboundAccess() and the Website and Actions modules.</summary>
    public static IServiceCollection AddPerformanceEngine(this IServiceCollection services)
    {
        services.AddScoped<PageSpeedClient>();
        services.AddScoped<PerformanceTestRunner>();
        services.AddHostedService<PerformanceScheduler>();
        return services;
    }

    public static IEndpointRouteBuilder MapPerformanceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/performance").WithTags("Performance").RequireAuthorization(AuthorizationPolicies.AgencyMember);

        group.MapGet("/overview", async (PerformanceQueries q, CancellationToken ct) => TypedResults.Ok(await q.OverviewAsync(ct)))
            .WithName("PerformanceOverview");
        group.MapGet("/sites", async (PerformanceQueries q, CancellationToken ct) => TypedResults.Ok(await q.SitesAsync(ct)))
            .WithName("PerformanceSites");
        group.MapGet("/sites/{websiteId:guid}/history", HistoryAsync).WithName("PerformanceHistory");
        group.MapPost("/sites/{websiteId:guid}/run-now", RunNowAsync)
            .RequireAuthorization(AuthorizationPolicies.AgencyEditor)
            .WithName("PerformanceRunNow");

        return endpoints;
    }

    private static async Task<Ok<IReadOnlyList<ScorePoint>>> HistoryAsync(
        Guid websiteId, int? days, PerformanceQueries queries, CancellationToken cancellationToken) =>
        TypedResults.Ok(await queries.HistoryAsync(websiteId, days ?? 30, cancellationToken));

    private static async Task<Accepted> RunNowAsync(Guid websiteId, PerformanceQueries queries, CancellationToken cancellationToken)
    {
        await queries.RequestRunAsync(websiteId, cancellationToken);
        return TypedResults.Accepted((string?)null);
    }
}
