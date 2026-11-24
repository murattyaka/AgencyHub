using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Automation.Application;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Automation.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.SharedKernel.Pagination;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Automation;

/// <summary>
/// Akış Stüdyosu (ADR-044): user-defined workflows. <see cref="AddAutomationModule"/> registers storage, the API
/// service and the event publisher (both hosts); <see cref="AddAutomationEngine"/> adds the Worker-side engine.
/// </summary>
public static class AutomationModule
{
    /// <summary>Rate limit policy of the anonymous inbound webhook endpoint (registered by the API host).</summary>
    public const string WebhookRateLimitPolicy = "automation-webhooks";

    public static IServiceCollection AddAutomationModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<AutomationModuleDbContext>(AutomationModuleDbContext.Schema);
        services.AddDataProtection();
        services.AddSingleton<WorkflowSecrets>();
        services.AddScoped<AutomationService>();
        services.AddScoped<ApprovalService>();
        services.AddScoped<WebhookIngress>();
        services.AddScoped<IAutomationEventPublisher, AutomationEventPublisher>();
        services.AddScoped<TenantCatalogLoader>();
        services.AddValidatorsFromAssemblyContaining<AutomationService>(includeInternalTypes: true);
        return services;
    }

    /// <summary>
    /// Worker only: executes workflows. Actions use the Integrations, Identity, Work and CRM contracts when registered;
    /// modules may register <see cref="IAutomationDataRefresher"/>s for live values after a pause.
    /// </summary>
    public static IServiceCollection AddAutomationEngine(this IServiceCollection services)
    {
        services.AddOptions<AutomationOptions>().BindConfiguration(AutomationOptions.SectionName);
        services.AddOptions<WebClientOptions>().BindConfiguration(WebClientOptions.SectionName);
        services.AddOutboundAccess(); // WebhookClient (SSRF-safe)
        services.AddScoped<WorkflowEngine>();
        services.AddScoped<ApprovalNotifier>();
        services.AddScoped<IActionExecutor, ChatActionExecutor>();
        services.AddScoped<IActionExecutor, EmailActionExecutor>();
        services.AddScoped<IActionExecutor, TaskActionExecutor>();
        services.AddScoped<IActionExecutor, CrmActionExecutor>();
        services.AddScoped<IActionExecutor, WebhookActionExecutor>();
        services.AddSingleton<AutomationScheduler>();
        services.AddHostedService(sp => sp.GetRequiredService<AutomationScheduler>());
        return services;
    }

    public static IEndpointRouteBuilder MapAutomationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        MapApprovalEndpoints(endpoints);
        MapWebhookIngress(endpoints);

        var group = endpoints.MapGroup("/api/v1/automation").WithTags("Automation").RequireAuthorization(AuthorizationPolicies.AgencyAdmin);

        group.MapGet("/catalog", (AutomationService s, CancellationToken ct) => s.CatalogAsync(ct)).WithName("AutomationCatalog");
        group.MapGet("/workflows", (AutomationService s, CancellationToken ct) => s.ListAsync(ct)).WithName("ListWorkflows");
        group.MapGet("/workflows/{id:guid}", (Guid id, AutomationService s, CancellationToken ct) => s.GetAsync(id, ct)).WithName("GetWorkflow");
        group.MapGet("/workflows/{id:guid}/runs", RunsAsync).WithName("ListWorkflowRuns");

        group.MapPost("/workflows", CreateAsync).WithName("CreateWorkflow");
        group.MapPut("/workflows/{id:guid}", (Guid id, WorkflowRequest request, AutomationService s, CancellationToken ct) => s.UpdateAsync(id, request, ct)).WithName("UpdateWorkflow");
        group.MapPost("/workflows/{id:guid}/publish", (Guid id, AutomationService s, CancellationToken ct) => s.PublishAsync(id, ct)).WithName("PublishWorkflow");
        group.MapPost("/workflows/{id:guid}/enable", (Guid id, AutomationService s, CancellationToken ct) => s.EnableAsync(id, ct)).WithName("EnableWorkflow");
        group.MapPost("/workflows/{id:guid}/disable", (Guid id, AutomationService s, CancellationToken ct) => s.DisableAsync(id, ct)).WithName("DisableWorkflow");
        group.MapPost("/workflows/{id:guid}/test", (Guid id, TestRequest request, AutomationService s, CancellationToken ct) => s.TestAsync(id, request, ct)).WithName("TestWorkflow");
        group.MapPost("/workflows/{id:guid}/run", RunNowAsync).WithName("RunWorkflow");
        group.MapDelete("/workflows/{id:guid}", DeleteAsync).WithName("DeleteWorkflow");
        group.MapGet("/workflows/{id:guid}/webhook", (Guid id, AutomationService s, CancellationToken ct) => s.WebhookAsync(id, ct)).WithName("GetWorkflowWebhook");
        group.MapPost("/workflows/{id:guid}/webhook/rotate", (Guid id, AutomationService s, CancellationToken ct) => s.RotateWebhookAsync(id, ct)).WithName("RotateWorkflowWebhook");

        return endpoints;
    }

    /// <summary>"Onaylarım": every agency member; the service filters to the requests the user may see.</summary>
    private static void MapApprovalEndpoints(IEndpointRouteBuilder endpoints)
    {
        var approvals = endpoints.MapGroup("/api/v1/approvals").WithTags("Approvals").RequireAuthorization(AuthorizationPolicies.AgencyMember);
        approvals.MapGet("/", ([AsParameters] ApprovalListQuery query, ApprovalService s, CancellationToken ct) => s.ListAsync(query, ct)).WithName("ListApprovals");
        approvals.MapGet("/pending-count", (ApprovalService s, CancellationToken ct) => s.PendingCountAsync(ct)).WithName("CountPendingApprovals");
        approvals.MapPost("/{id:guid}/approve", (Guid id, ApprovalDecisionRequest? request, ApprovalService s, CancellationToken ct) => s.DecideAsync(id, true, request ?? new ApprovalDecisionRequest(null), ct)).WithName("ApproveRequest");
        approvals.MapPost("/{id:guid}/reject", (Guid id, ApprovalDecisionRequest? request, ApprovalService s, CancellationToken ct) => s.DecideAsync(id, false, request ?? new ApprovalDecisionRequest(null), ct)).WithName("RejectRequest");
    }

    /// <summary>
    /// Inbound webhook trigger (ADR-045): anonymous HTTP, authenticated by the workflow's token header. Unknown
    /// workflow and wrong token both answer 404 so ids cannot be probed. Body: JSON object, at most 16 KB.
    /// </summary>
    private static void MapWebhookIngress(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/v1/hooks/automation/{id:guid}", ReceiveWebhookAsync)
            .WithTags("Automation")
            .WithName("ReceiveWorkflowWebhook")
            .AllowAnonymous()
            .RequireRateLimiting(WebhookRateLimitPolicy)
            .DisableAntiforgery();
    }

    private static async Task<IResult> ReceiveWebhookAsync(Guid id, HttpRequest request, WebhookIngress ingress, CancellationToken ct)
    {
        if (request.ContentLength > WebhookIngress.MaxBodyBytes)
        {
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var body = await ReadLimitedAsync(request.Body, WebhookIngress.MaxBodyBytes + 1, ct);
        if (body.Length > WebhookIngress.MaxBodyBytes)
        {
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var token = request.Headers[WebhookIngressHeaders.Token].ToString();
        var idempotencyKey = request.Headers[WebhookIngressHeaders.IdempotencyKey].ToString();
        var (result, eventId) = await ingress.AcceptAsync(id, token, body, idempotencyKey, ct);
        return result switch
        {
            WebhookIngressResult.Accepted => TypedResults.Accepted((string?)null, new RunAccepted(eventId!.Value)),
            WebhookIngressResult.Inactive => TypedResults.Problem("The workflow is not published, switched off, or not started by webhooks.", statusCode: StatusCodes.Status409Conflict),
            WebhookIngressResult.Invalid => TypedResults.Problem("The body must be a JSON object.", statusCode: StatusCodes.Status400BadRequest),
            _ => TypedResults.NotFound(),
        };
    }

    private static async Task<byte[]> ReadLimitedAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        var buffer = new byte[maxBytes];
        var total = 0;
        int read;
        while (total < maxBytes && (read = await stream.ReadAsync(buffer.AsMemory(total, maxBytes - total), ct)) > 0)
        {
            total += read;
        }

        return buffer[..total];
    }

    private static async Task<Ok<PagedResult<RunResponse>>> RunsAsync(Guid id, [AsParameters] RunListQuery query, AutomationService service, CancellationToken ct) =>
        TypedResults.Ok(await service.RunsAsync(id, query, ct));

    private static async Task<Created<WorkflowDetail>> CreateAsync(WorkflowRequest request, AutomationService service, CancellationToken ct)
    {
        var created = await service.CreateAsync(request, ct);
        return TypedResults.Created($"/api/v1/automation/workflows/{created.Id}", created);
    }

    private static async Task<Accepted<RunAccepted>> RunNowAsync(Guid id, RunRequest? request, AutomationService service, CancellationToken ct)
    {
        var accepted = await service.RunNowAsync(id, request ?? new RunRequest(null), ct);
        return TypedResults.Accepted($"/api/v1/automation/workflows/{id}/runs", accepted);
    }

    private static async Task<NoContent> DeleteAsync(Guid id, AutomationService service, CancellationToken ct)
    {
        await service.DeleteAsync(id, ct);
        return TypedResults.NoContent();
    }
}
