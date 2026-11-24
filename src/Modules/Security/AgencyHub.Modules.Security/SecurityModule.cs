using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Security.Application;
using AgencyHub.Modules.Security.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgencyHub.Modules.Security;

/// <summary>Security Center (V3): ownership verification, safe active scan, change monitoring, risk score.</summary>
public static class SecurityModule
{
    /// <summary>Data and read services (API and Worker).</summary>
    public static IServiceCollection AddSecurityModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<SecurityModuleDbContext>(SecurityModuleDbContext.Schema);
        services.AddOptions<SecurityOptions>().BindConfiguration(SecurityOptions.SectionName);
        services.AddScoped<SecurityQueries>();
        services.AddScoped<AgencyHub.Modules.Insights.Contracts.ISiteMetricsProvider, SecurityMetrics>();
        return services;
    }

    /// <summary>Verifier, scanner and scheduler. Worker only: requires AddOutboundAccess() and the Website and Actions modules.</summary>
    public static IServiceCollection AddSecurityEngine(this IServiceCollection services)
    {
        services.AddScoped<OwnershipVerifier>();
        services.TryAddSingleton<IWordPressReleases, WordPressReleases>();
        services.AddScoped<SecurityScanner>();
        services.AddScoped<SecurityScanRunner>();
        services.AddSingleton<SecurityScheduler>();
        services.AddHostedService(sp => sp.GetRequiredService<SecurityScheduler>());
        return services;
    }

    public static IEndpointRouteBuilder MapSecurityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/security").WithTags("Security").RequireAuthorization(AuthorizationPolicies.AgencyMember);

        group.MapGet("/overview", async (SecurityQueries q, CancellationToken ct) => TypedResults.Ok(await q.OverviewAsync(ct))).WithName("SecurityOverview");
        group.MapGet("/sites", async (SecurityQueries q, CancellationToken ct) => TypedResults.Ok(await q.SitesAsync(ct))).WithName("SecuritySites");
        group.MapGet("/sites/{websiteId:guid}/findings", async (Guid websiteId, SecurityQueries q, CancellationToken ct) => TypedResults.Ok(await q.FindingsAsync(websiteId, ct))).WithName("SecurityFindings");
        group.MapGet("/sites/{websiteId:guid}/scans", async (Guid websiteId, SecurityQueries q, CancellationToken ct) => TypedResults.Ok(await q.ScansAsync(websiteId, ct))).WithName("SecurityScans");
        group.MapGet("/sites/{websiteId:guid}/changes", async (Guid websiteId, SecurityQueries q, CancellationToken ct) => TypedResults.Ok(await q.ChangesAsync(websiteId, ct))).WithName("SecurityChanges");

        // Ownership decides whether active requests may be sent to a site: Owner/Admin only.
        group.MapPost("/sites/{websiteId:guid}/verification", async (Guid websiteId, SecurityQueries q, CancellationToken ct) => TypedResults.Ok(await q.GetOrCreateVerificationAsync(websiteId, ct)))
            .RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("SecurityVerification");
        group.MapPost("/sites/{websiteId:guid}/verification/check", async (Guid websiteId, SecurityQueries q, CancellationToken ct) => TypedResults.Ok(await q.RequestVerificationCheckAsync(websiteId, ct)))
            .RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("SecurityVerificationCheck");
        group.MapPost("/sites/{websiteId:guid}/verification/reset", async (Guid websiteId, SecurityQueries q, CancellationToken ct) => TypedResults.Ok(await q.ResetVerificationAsync(websiteId, ct)))
            .RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("SecurityVerificationReset");
        group.MapPost("/sites/{websiteId:guid}/approve-scripts", ApproveScriptsAsync)
            .RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("SecurityApproveScripts");
        group.MapPost("/sites/{websiteId:guid}/scan-now", ScanNowAsync)
            .RequireAuthorization(AuthorizationPolicies.AgencyEditor).WithName("SecurityScanNow");

        return endpoints;
    }

    private static async Task<Accepted> ScanNowAsync(Guid websiteId, SecurityQueries queries, CancellationToken cancellationToken)
    {
        await queries.RequestScanAsync(websiteId, cancellationToken);
        return TypedResults.Accepted((string?)null);
    }

    private static async Task<NoContent> ApproveScriptsAsync(Guid websiteId, SecurityQueries queries, CancellationToken cancellationToken)
    {
        await queries.ApproveScriptsAsync(websiteId, cancellationToken);
        return TypedResults.NoContent();
    }
}
