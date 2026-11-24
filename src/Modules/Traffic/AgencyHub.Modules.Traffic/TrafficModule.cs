using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Insights.Contracts;
using AgencyHub.Modules.Traffic.Application;
using AgencyHub.Modules.Traffic.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgencyHub.Modules.Traffic;

/// <summary>Traffic and behaviour (V4): Google Analytics 4, Search Console and Microsoft Clarity.</summary>
public static class TrafficModule
{
    /// <summary>Both hosts. Uses TrustedApiClient (Google/Clarity hosts are allow-listed) and Data Protection.</summary>
    public static IServiceCollection AddTrafficModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<TrafficModuleDbContext>(TrafficModuleDbContext.Schema);
        services.AddOutboundAccess();
        services.AddDataProtection();
        services.AddOptions<GoogleOAuthOptions>().BindConfiguration(GoogleOAuthOptions.SectionName);
        services.AddOptions<WebClientOptions>().BindConfiguration(WebClientOptions.SectionName);
        services.TryAddScoped<IGoogleApi, GoogleApi>();
        services.TryAddScoped<IClarityApi, ClarityApi>();
        services.AddScoped<TrafficSecrets>();
        services.AddScoped<TrafficService>();
        services.AddScoped<ISiteMetricsProvider, TrafficMetrics>();
        return services;
    }

    /// <summary>Worker only: daily collection.</summary>
    public static IServiceCollection AddTrafficEngine(this IServiceCollection services)
    {
        services.AddHostedService<TrafficScheduler>();
        return services;
    }

    public static IEndpointRouteBuilder MapTrafficEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/traffic").WithTags("Traffic").RequireAuthorization(AuthorizationPolicies.AgencyMember);

        group.MapGet("/status", async (TrafficService s, CancellationToken ct) => TypedResults.Ok(await s.StatusAsync(ct))).WithName("TrafficStatus");
        group.MapGet("/sites", async (TrafficService s, CancellationToken ct) => TypedResults.Ok(await s.SitesAsync(ct))).WithName("TrafficSites");
        group.MapPost("/sites/{websiteId:guid}/refresh", RefreshAsync).RequireAuthorization(AuthorizationPolicies.AgencyEditor).WithName("TrafficRefresh");

        // Connecting accounts and mapping sources is agency configuration: Owner/Admin.
        group.MapPost("/google/connect", (TrafficService s) => TypedResults.Ok(s.ConnectUrl())).RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("GoogleConnect");
        group.MapDelete("/google", DisconnectAsync).RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("GoogleDisconnect");
        group.MapGet("/google/properties", async (TrafficService s, CancellationToken ct) => TypedResults.Ok(await s.PropertiesAsync(ct))).RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("GoogleProperties");
        group.MapPut("/sites/{websiteId:guid}/sources", SetSourcesAsync).RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("TrafficSources");

        // Anonymous: Google redirects the admin's browser here. The encrypted state carries agency and user.
        endpoints.MapGet("/api/v1/traffic/google/callback", CallbackAsync).AllowAnonymous().WithTags("Traffic").WithName("GoogleCallback");

        return endpoints;
    }

    private static async Task<RedirectHttpResult> CallbackAsync(string? code, string? state, string? error, TrafficService service, CancellationToken ct) =>
        TypedResults.Redirect(await service.CompleteAsync(code, state, error, ct));

    private static async Task<NoContent> DisconnectAsync(TrafficService service, CancellationToken ct)
    {
        await service.DisconnectAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> SetSourcesAsync(Guid websiteId, TrafficSourceRequest request, TrafficService service, CancellationToken ct)
    {
        await service.SetSourcesAsync(websiteId, request, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> RefreshAsync(Guid websiteId, TrafficService service, CancellationToken ct)
    {
        await service.CollectAsync(websiteId, ct);
        return TypedResults.NoContent();
    }
}
