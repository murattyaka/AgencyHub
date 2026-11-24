using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Seo.Application;
using AgencyHub.Modules.Seo.Domain;
using AgencyHub.Modules.Seo.Infrastructure;
using AgencyHub.SharedKernel.Pagination;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Seo;

public static class SeoModule
{
    /// <summary>Data and read services (API and Worker).</summary>
    public static IServiceCollection AddSeoModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<SeoModuleDbContext>(SeoModuleDbContext.Schema);
        services.AddOptions<SeoOptions>().BindConfiguration(SeoOptions.SectionName);
        services.AddScoped<SeoQueries>();
        services.AddScoped<AgencyHub.Modules.Insights.Contracts.ISiteMetricsProvider, SeoMetrics>();
        return services;
    }

    /// <summary>Crawler and scheduler. Worker host only: requires AddOutboundAccess() and the Website and Actions modules.</summary>
    public static IServiceCollection AddSeoEngine(this IServiceCollection services)
    {
        services.AddScoped<SeoCrawler>();
        services.AddScoped<SeoCrawlRunner>();
        services.AddSingleton<SeoScheduler>();
        services.AddHostedService(sp => sp.GetRequiredService<SeoScheduler>());
        return services;
    }

    public static IEndpointRouteBuilder MapSeoEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/seo").WithTags("SEO").RequireAuthorization(AuthorizationPolicies.AgencyMember);

        group.MapGet("/overview", async (SeoQueries q, CancellationToken ct) => TypedResults.Ok(await q.OverviewAsync(ct)))
            .WithName("SeoOverview");
        group.MapGet("/sites", async (SeoQueries q, CancellationToken ct) => TypedResults.Ok(await q.SitesAsync(ct)))
            .WithName("SeoSites");
        group.MapGet("/sites/{websiteId:guid}/issues", IssuesAsync).WithName("SeoIssues");
        group.MapGet("/sites/{websiteId:guid}/pages", PagesAsync).WithName("SeoPages");
        group.MapPost("/sites/{websiteId:guid}/crawl-now", CrawlNowAsync)
            .RequireAuthorization(AuthorizationPolicies.AgencyEditor)
            .WithName("SeoCrawlNow");

        return endpoints;
    }

    private static async Task<Ok<IReadOnlyList<SeoIssueResponse>>> IssuesAsync(
        Guid websiteId, string? category, SeoQueries queries, CancellationToken cancellationToken)
    {
        IssueCategory? parsed = Enum.TryParse<IssueCategory>(category, ignoreCase: true, out var c) && Enum.IsDefined(c) ? c : null;
        return TypedResults.Ok(await queries.IssuesAsync(websiteId, parsed, cancellationToken));
    }

    private static async Task<Ok<PagedResult<SeoPageResponse>>> PagesAsync(
        Guid websiteId, [AsParameters] SeoPageQuery query, SeoQueries queries, CancellationToken cancellationToken) =>
        TypedResults.Ok(await queries.PagesAsync(websiteId, query, cancellationToken));

    private static async Task<Accepted> CrawlNowAsync(Guid websiteId, SeoQueries queries, CancellationToken cancellationToken)
    {
        await queries.RequestCrawlAsync(websiteId, cancellationToken);
        return TypedResults.Accepted((string?)null);
    }
}
