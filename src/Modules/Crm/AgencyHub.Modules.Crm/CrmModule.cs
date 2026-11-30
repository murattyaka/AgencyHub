using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Client.Contracts;
using AgencyHub.Modules.Crm.Application;
using AgencyHub.Modules.Crm.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.SharedKernel.Pagination;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Crm;

/// <summary>CRM (F1): leads, opportunity pipeline, activities, contacts and the client 360° view. API host only.</summary>
public static class CrmModule
{
    public static IServiceCollection AddCrmModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<CrmModuleDbContext>(CrmModuleDbContext.Schema);
        services.AddScoped<CrmService>();
        services.AddScoped<IClientReferenceCheck, CrmClientReferenceCheck>();
        services.AddScoped<Contracts.IOpportunityDirectory, OpportunityDirectory>();
        services.AddScoped<Contracts.ICrmFollowUpWriter, CrmFollowUpWriter>();
        services.AddScoped<Contracts.ICrmLeadWriter, CrmLeadWriter>();
        // Akış Stüdyosu: live lead status, value and owner after waits and approvals.
        services.AddScoped<AgencyHub.Modules.Automation.Contracts.IAutomationDataRefresher, LeadAutomationRefresher>();
        services.AddValidatorsFromAssemblyContaining<CrmService>(includeInternalTypes: true);
        return services;
    }

    public static IEndpointRouteBuilder MapCrmEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/crm").WithTags("CRM");
        const string Member = AuthorizationPolicies.AgencyMember;
        const string Editor = AuthorizationPolicies.AgencyEditor;
        const string Admin = AuthorizationPolicies.AgencyAdmin;

        group.MapGet("/summary", (CrmService s, CancellationToken ct) => s.SummaryAsync(ct)).RequireAuthorization(Member).WithName("CrmSummary");
        group.MapGet("/users", (CrmService s, CancellationToken ct) => s.AssignableUsersAsync(ct)).RequireAuthorization(Member).WithName("CrmAssignableUsers");
        group.MapGet("/clients/{clientId:guid}/overview", (Guid clientId, CrmService s, CancellationToken ct) => s.ClientOverviewAsync(clientId, ct))
            .RequireAuthorization(Member).WithName("CrmClientOverview");

        // Leads
        group.MapGet("/leads", ListLeadsAsync).RequireAuthorization(Member).WithName("ListLeads");
        group.MapGet("/leads/{id:guid}", (Guid id, CrmService s, CancellationToken ct) => s.GetLeadAsync(id, ct)).RequireAuthorization(Member).WithName("GetLead");
        group.MapPost("/leads", CreateLeadAsync).RequireAuthorization(Editor).WithName("CreateLead");
        group.MapPut("/leads/{id:guid}", (Guid id, LeadRequest r, CrmService s, CancellationToken ct) => s.UpdateLeadAsync(id, r, ct)).RequireAuthorization(Editor).WithName("UpdateLead");
        group.MapPost("/leads/{id:guid}/convert", (Guid id, ConvertLeadRequest r, CrmService s, CancellationToken ct) => s.ConvertLeadAsync(id, r, ct)).RequireAuthorization(Editor).WithName("ConvertLead");
        group.MapPost("/leads/{id:guid}/lose", (Guid id, ReasonRequest r, CrmService s, CancellationToken ct) => s.LoseLeadAsync(id, r, ct)).RequireAuthorization(Editor).WithName("LoseLead");
        group.MapPost("/leads/{id:guid}/reopen", (Guid id, CrmService s, CancellationToken ct) => s.ReopenLeadAsync(id, ct)).RequireAuthorization(Editor).WithName("ReopenLead");
        group.MapDelete("/leads/{id:guid}", DeleteLeadAsync).RequireAuthorization(Admin).WithName("DeleteLead");

        // Opportunities
        group.MapGet("/pipeline", (Guid? ownerId, CrmService s, CancellationToken ct) => s.PipelineAsync(ownerId, ct)).RequireAuthorization(Member).WithName("CrmPipeline");
        group.MapGet("/opportunities", ListOpportunitiesAsync).RequireAuthorization(Member).WithName("ListOpportunities");
        group.MapGet("/opportunities/{id:guid}", (Guid id, CrmService s, CancellationToken ct) => s.GetOpportunityAsync(id, ct)).RequireAuthorization(Member).WithName("GetOpportunity");
        group.MapPost("/opportunities", CreateOpportunityAsync).RequireAuthorization(Editor).WithName("CreateOpportunity");
        group.MapPut("/opportunities/{id:guid}", (Guid id, OpportunityRequest r, CrmService s, CancellationToken ct) => s.UpdateOpportunityAsync(id, r, ct)).RequireAuthorization(Editor).WithName("UpdateOpportunity");
        group.MapPost("/opportunities/{id:guid}/stage", (Guid id, StageRequest r, CrmService s, CancellationToken ct) => s.MoveStageAsync(id, r, ct)).RequireAuthorization(Editor).WithName("MoveOpportunityStage");
        group.MapDelete("/opportunities/{id:guid}", DeleteOpportunityAsync).RequireAuthorization(Admin).WithName("DeleteOpportunity");

        // Activities
        group.MapGet("/activities", ListActivitiesAsync).RequireAuthorization(Member).WithName("ListActivities");
        group.MapPost("/activities", CreateActivityAsync).RequireAuthorization(Editor).WithName("CreateActivity");
        group.MapPut("/activities/{id:guid}", (Guid id, ActivityRequest r, CrmService s, CancellationToken ct) => s.UpdateActivityAsync(id, r, ct)).RequireAuthorization(Editor).WithName("UpdateActivity");
        group.MapPost("/activities/{id:guid}/complete", (Guid id, CrmService s, CancellationToken ct) => s.CompleteActivityAsync(id, ct)).RequireAuthorization(Editor).WithName("CompleteActivity");
        group.MapDelete("/activities/{id:guid}", DeleteActivityAsync).RequireAuthorization(Editor).WithName("DeleteActivity");

        // Contacts
        group.MapGet("/clients/{clientId:guid}/contacts", (Guid clientId, CrmService s, CancellationToken ct) => s.ContactsAsync(clientId, ct)).RequireAuthorization(Member).WithName("ListContacts");
        group.MapPost("/contacts", CreateContactAsync).RequireAuthorization(Editor).WithName("CreateContact");
        group.MapPut("/contacts/{id:guid}", (Guid id, ContactRequest r, CrmService s, CancellationToken ct) => s.UpdateContactAsync(id, r, ct)).RequireAuthorization(Editor).WithName("UpdateContact");
        group.MapDelete("/contacts/{id:guid}", DeleteContactAsync).RequireAuthorization(Editor).WithName("DeleteContact");

        return endpoints;
    }

    private static async Task<Ok<PagedResult<LeadResponse>>> ListLeadsAsync([AsParameters] LeadListQuery query, CrmService service, CancellationToken ct) =>
        TypedResults.Ok(await service.LeadsAsync(query, ct));

    private static async Task<Ok<PagedResult<OpportunityResponse>>> ListOpportunitiesAsync([AsParameters] OpportunityListQuery query, CrmService service, CancellationToken ct) =>
        TypedResults.Ok(await service.OpportunitiesAsync(query, ct));

    private static async Task<Ok<PagedResult<ActivityResponse>>> ListActivitiesAsync([AsParameters] ActivityListQuery query, CrmService service, CancellationToken ct) =>
        TypedResults.Ok(await service.ActivitiesAsync(query, ct));

    private static async Task<Created<LeadResponse>> CreateLeadAsync(LeadRequest request, CrmService service, CancellationToken ct)
    {
        var created = await service.CreateLeadAsync(request, ct);
        return TypedResults.Created($"/api/v1/crm/leads/{created.Id}", created);
    }

    private static async Task<Created<OpportunityResponse>> CreateOpportunityAsync(OpportunityRequest request, CrmService service, CancellationToken ct)
    {
        var created = await service.CreateOpportunityAsync(request, ct);
        return TypedResults.Created($"/api/v1/crm/opportunities/{created.Id}", created);
    }

    private static async Task<Created<ActivityResponse>> CreateActivityAsync(ActivityRequest request, CrmService service, CancellationToken ct)
    {
        var created = await service.CreateActivityAsync(request, ct);
        return TypedResults.Created($"/api/v1/crm/activities/{created.Id}", created);
    }

    private static async Task<Created<ContactResponse>> CreateContactAsync(ContactRequest request, CrmService service, CancellationToken ct)
    {
        var created = await service.CreateContactAsync(request, ct);
        return TypedResults.Created($"/api/v1/crm/contacts/{created.Id}", created);
    }

    private static async Task<NoContent> DeleteLeadAsync(Guid id, CrmService service, CancellationToken ct)
    {
        await service.DeleteLeadAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DeleteOpportunityAsync(Guid id, CrmService service, CancellationToken ct)
    {
        await service.DeleteOpportunityAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DeleteActivityAsync(Guid id, CrmService service, CancellationToken ct)
    {
        await service.DeleteActivityAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DeleteContactAsync(Guid id, CrmService service, CancellationToken ct)
    {
        await service.DeleteContactAsync(id, ct);
        return TypedResults.NoContent();
    }
}
