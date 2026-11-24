using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Integrations.Application;
using AgencyHub.Modules.Integrations.Contracts;
using AgencyHub.Modules.Integrations.Infrastructure;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Integrations;

/// <summary>Chat notification channels (Teams, Telegram). API (admin CRUD/test) and Worker (delivery).</summary>
public static class IntegrationsModule
{
    public static IServiceCollection AddIntegrationsModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<IntegrationsModuleDbContext>(IntegrationsModuleDbContext.Schema);
        services.AddOutboundAccess(); // WebhookClient (SSRF-safe, allow-listed hosts)
        services.AddDataProtection();
        services.AddScoped<ChannelSecrets>();
        services.AddScoped<ChannelDelivery>();
        services.AddScoped<ChannelService>();
        services.AddScoped<IAgencyNotifier, AgencyNotifier>();
        services.AddValidatorsFromAssemblyContaining<ChannelService>(includeInternalTypes: true);
        return services;
    }

    public static IEndpointRouteBuilder MapIntegrationsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Channel secrets and destinations are agency configuration: Owner/Admin only.
        var group = endpoints.MapGroup("/api/v1/integrations/channels").WithTags("Integrations").RequireAuthorization(AuthorizationPolicies.AgencyAdmin);

        group.MapGet("/", (ChannelService s, CancellationToken ct) => s.ListAsync(ct)).WithName("ListChannels");
        group.MapPost("/", CreateAsync).WithName("CreateChannel");
        group.MapPut("/{id:guid}", (Guid id, ChannelRequest request, ChannelService s, CancellationToken ct) => s.UpdateAsync(id, request, ct)).WithName("UpdateChannel");
        group.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteChannel");
        group.MapPost("/{id:guid}/test", (Guid id, ChannelService s, CancellationToken ct) => s.TestAsync(id, ct)).WithName("TestChannel");

        return endpoints;
    }

    private static async Task<Created<ChannelResponse>> CreateAsync(ChannelRequest request, ChannelService service, CancellationToken ct)
    {
        var created = await service.CreateAsync(request, ct);
        return TypedResults.Created($"/api/v1/integrations/channels/{created.Id}", created);
    }

    private static async Task<NoContent> DeleteAsync(Guid id, ChannelService service, CancellationToken ct)
    {
        await service.DeleteAsync(id, ct);
        return TypedResults.NoContent();
    }
}
