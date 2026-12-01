using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Work.Application;
using AgencyHub.Modules.Work.Infrastructure;
using AgencyHub.SharedKernel.Pagination;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Work;

/// <summary>
/// Tasks and improvements (V6). Endpoints in the API host; the Worker registers the data services too, so
/// workflows (Automation) can create tasks. Needs e-mail (assignment notifications).
/// </summary>
public static class WorkModule
{
    public static IServiceCollection AddWorkModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<WorkModuleDbContext>(WorkModuleDbContext.Schema);
        services.AddOptions<WebClientOptions>().BindConfiguration(WebClientOptions.SectionName);
        services.AddScoped<WorkService>();
        // Akış Stüdyosu: live task status, priority and title after waits and approvals.
        services.AddScoped<AgencyHub.Modules.Automation.Contracts.IAutomationDataRefresher, TaskAutomationRefresher>();
        services.AddScoped<AgencyHub.Modules.Work.Contracts.IWorkItemWriter, WorkItemWriter>();
        services.AddScoped<AgencyHub.Modules.Work.Contracts.IWorkItemDirectory, WorkItemDirectory>();
        services.AddScoped<AgencyHub.Modules.Insights.Contracts.ISiteMetricsProvider, WorkMetrics>();
        services.AddValidatorsFromAssemblyContaining<WorkService>(includeInternalTypes: true);
        return services;
    }

    public static IEndpointRouteBuilder MapWorkEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/tasks").WithTags("Tasks");

        group.MapGet("/", ListAsync).RequireAuthorization(AuthorizationPolicies.AgencyMember).WithName("ListTasks");
        group.MapGet("/summary", (WorkService s, CancellationToken ct) => s.SummaryAsync(ct)).RequireAuthorization(AuthorizationPolicies.AgencyMember).WithName("TaskSummary");
        group.MapGet("/assignees", (WorkService s, CancellationToken ct) => s.AssigneesAsync(ct)).RequireAuthorization(AuthorizationPolicies.AgencyMember).WithName("TaskAssignees");
        group.MapGet("/{id:guid}", GetAsync).RequireAuthorization(AuthorizationPolicies.AgencyMember).WithName("GetTask");

        group.MapPost("/", CreateAsync).RequireAuthorization(AuthorizationPolicies.AgencyEditor).WithName("CreateTask");
        group.MapPost("/from-action/{actionId:guid}", CreateFromActionAsync).RequireAuthorization(AuthorizationPolicies.AgencyEditor).WithName("CreateTaskFromAction");
        group.MapPut("/{id:guid}", UpdateAsync).RequireAuthorization(AuthorizationPolicies.AgencyEditor).WithName("UpdateTask");
        group.MapPost("/{id:guid}/comments", CommentAsync).RequireAuthorization(AuthorizationPolicies.AgencyEditor).WithName("CommentTask");
        group.MapPost("/{id:guid}/time", LogTimeAsync).RequireAuthorization(AuthorizationPolicies.AgencyEditor).WithName("LogTaskTime");
        group.MapDelete("/{id:guid}", DeleteAsync).RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("DeleteTask");

        return endpoints;
    }

    private static async Task<Ok<PagedResult<WorkItemResponse>>> ListAsync([AsParameters] WorkItemListQuery query, WorkService service, CancellationToken ct) =>
        TypedResults.Ok(await service.ListAsync(query, ct));

    private static async Task<Ok<WorkItemDetailResponse>> GetAsync(Guid id, WorkService service, CancellationToken ct) =>
        TypedResults.Ok(await service.GetAsync(id, ct));

    private static async Task<Created<WorkItemResponse>> CreateAsync(WorkItemRequest request, WorkService service, CancellationToken ct)
    {
        var created = await service.CreateAsync(request, ct);
        return TypedResults.Created($"/api/v1/tasks/{created.Id}", created);
    }

    private static async Task<Created<WorkItemResponse>> CreateFromActionAsync(Guid actionId, WorkService service, CancellationToken ct)
    {
        var created = await service.CreateFromActionAsync(actionId, ct);
        return TypedResults.Created($"/api/v1/tasks/{created.Id}", created);
    }

    private static async Task<Ok<WorkItemResponse>> UpdateAsync(Guid id, WorkItemRequest request, WorkService service, CancellationToken ct) =>
        TypedResults.Ok(await service.UpdateAsync(id, request, ct));

    private static async Task<NoContent> CommentAsync(Guid id, CommentRequest request, WorkService service, CancellationToken ct)
    {
        await service.CommentAsync(id, request, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> LogTimeAsync(Guid id, LogTimeRequest request, WorkService service, CancellationToken ct)
    {
        await service.LogTimeAsync(id, request, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DeleteAsync(Guid id, WorkService service, CancellationToken ct)
    {
        await service.DeleteAsync(id, ct);
        return TypedResults.NoContent();
    }
}
