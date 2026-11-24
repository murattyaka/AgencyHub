using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Actions.Application;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Actions.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.SharedKernel.Pagination;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Actions;

public static class ActionsModule
{
    public static IServiceCollection AddActionsModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<ActionsModuleDbContext>(ActionsModuleDbContext.Schema);
        services.AddScoped<IFindingSink, FindingSink>();
        services.AddScoped<IActionDirectory, ActionDirectory>();
        services.AddScoped<ActionService>();
        services.AddValidatorsFromAssemblyContaining<ActionService>(includeInternalTypes: true);
        return services;
    }

    public static IEndpointRouteBuilder MapActionsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/actions").WithTags("Actions");

        group.MapGet("/", ListAsync).RequireAuthorization(AuthorizationPolicies.AgencyMember).WithName("ListActions");
        group.MapGet("/summary", SummaryAsync).RequireAuthorization(AuthorizationPolicies.AgencyMember).WithName("ActionSummary");
        group.MapPut("/{id:guid}/status", ChangeStatusAsync).RequireAuthorization(AuthorizationPolicies.AgencyEditor).WithName("ChangeActionStatus");

        return endpoints;
    }

    private static async Task<Ok<PagedResult<ActionItemResponse>>> ListAsync(
        [AsParameters] ActionListQuery query, ActionService service, CancellationToken cancellationToken) =>
        TypedResults.Ok(await service.ListAsync(query, cancellationToken));

    private static async Task<Ok<ActionSummaryResponse>> SummaryAsync(ActionService service, CancellationToken cancellationToken) =>
        TypedResults.Ok(await service.SummaryAsync(cancellationToken));

    private static async Task<NoContent> ChangeStatusAsync(
        Guid id, ChangeActionStatusRequest request, ActionService service, CancellationToken cancellationToken)
    {
        await service.ChangeStatusAsync(id, request, cancellationToken);
        return TypedResults.NoContent();
    }
}
