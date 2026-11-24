using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Domains.Application;
using AgencyHub.Modules.Domains.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgencyHub.Modules.Domains;

/// <summary>Domain expiry (RDAP), name-server change tracking and e-mail authentication health (SPF/DMARC/MX).</summary>
public static class DomainsModule
{
    public static IServiceCollection AddDomainsModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<DomainsModuleDbContext>(DomainsModuleDbContext.Schema);
        services.AddOptions<DomainOptions>().BindConfiguration(DomainOptions.SectionName);
        services.AddScoped<DomainQueries>();
        return services;
    }

    /// <summary>Worker only: requires AddOutboundAccess() (SafeHttpClient, DNS) and the Website and Actions modules.</summary>
    public static IServiceCollection AddDomainsEngine(this IServiceCollection services)
    {
        services.TryAddSingleton<IRdapClient, RdapClient>();
        services.AddScoped<DomainChecker>();
        services.AddSingleton<DomainScheduler>();
        services.AddHostedService(sp => sp.GetRequiredService<DomainScheduler>());
        return services;
    }

    public static IEndpointRouteBuilder MapDomainsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/v1/domains", async (DomainQueries q, CancellationToken ct) => TypedResults.Ok(await q.ListAsync(ct)))
            .WithTags("Domains")
            .RequireAuthorization(AuthorizationPolicies.AgencyMember)
            .WithName("ListDomains");
        return endpoints;
    }
}
