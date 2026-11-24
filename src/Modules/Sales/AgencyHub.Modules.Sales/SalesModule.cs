using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Client.Contracts;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Sales.Application;
using AgencyHub.Modules.Sales.Infrastructure;
using AgencyHub.SharedKernel.Pagination;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Sales;

/// <summary>Catalog and quotes (F2). API host only; requires AddEmail() and the Client, Crm and Identity modules.</summary>
public static class SalesModule
{
    public static IServiceCollection AddSalesModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<SalesModuleDbContext>(SalesModuleDbContext.Schema);
        services.AddScoped<SalesService>();
        services.AddScoped<IClientReferenceCheck, SalesClientReferenceCheck>();
        services.AddScoped<Contracts.IQuoteDirectory, QuoteDirectory>();
        services.AddValidatorsFromAssemblyContaining<SalesService>(includeInternalTypes: true);
        return services;
    }

    public static IEndpointRouteBuilder MapSalesEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/sales").WithTags("Sales");
        const string Member = AuthorizationPolicies.AgencyMember;
        const string Editor = AuthorizationPolicies.AgencyEditor;
        const string Admin = AuthorizationPolicies.AgencyAdmin;

        group.MapGet("/settings", (SalesService s, CancellationToken ct) => s.SettingsAsync(ct)).RequireAuthorization(Member).WithName("SalesSettings");
        group.MapPut("/settings", (SalesSettingsRequest r, SalesService s, CancellationToken ct) => s.UpdateSettingsAsync(r, ct)).RequireAuthorization(Admin).WithName("UpdateSalesSettings");
        group.MapGet("/summary", (SalesService s, CancellationToken ct) => s.SummaryAsync(ct)).RequireAuthorization(Member).WithName("SalesSummary");

        // Catalog
        group.MapGet("/products", ListProductsAsync).RequireAuthorization(Member).WithName("ListProducts");
        group.MapGet("/products/{id:guid}", (Guid id, SalesService s, CancellationToken ct) => s.GetProductAsync(id, ct)).RequireAuthorization(Member).WithName("GetProduct");
        group.MapPost("/products", CreateProductAsync).RequireAuthorization(Editor).WithName("CreateProduct");
        group.MapPut("/products/{id:guid}", (Guid id, ProductRequest r, SalesService s, CancellationToken ct) => s.UpdateProductAsync(id, r, ct)).RequireAuthorization(Editor).WithName("UpdateProduct");
        group.MapDelete("/products/{id:guid}", DeleteProductAsync).RequireAuthorization(Admin).WithName("DeleteProduct");

        // Quotes
        group.MapGet("/quotes", ListQuotesAsync).RequireAuthorization(Member).WithName("ListQuotes");
        group.MapGet("/quotes/{id:guid}", (Guid id, SalesService s, CancellationToken ct) => s.GetQuoteAsync(id, ct)).RequireAuthorization(Member).WithName("GetQuote");
        group.MapPost("/quotes", CreateQuoteAsync).RequireAuthorization(Editor).WithName("CreateQuote");
        group.MapPut("/quotes/{id:guid}", (Guid id, QuoteRequest r, SalesService s, CancellationToken ct) => s.UpdateQuoteAsync(id, r, ct)).RequireAuthorization(Editor).WithName("UpdateQuote");
        group.MapPost("/quotes/{id:guid}/send", (Guid id, SendQuoteRequest r, SalesService s, CancellationToken ct) => s.SendQuoteAsync(id, r, ct)).RequireAuthorization(Editor).WithName("SendQuote");
        group.MapPost("/quotes/{id:guid}/accept", (Guid id, DecisionRequest r, SalesService s, CancellationToken ct) => s.AcceptQuoteAsync(id, r, ct)).RequireAuthorization(Editor).WithName("AcceptQuote");
        group.MapPost("/quotes/{id:guid}/reject", (Guid id, QuoteRejectRequest r, SalesService s, CancellationToken ct) => s.RejectQuoteAsync(id, r, ct)).RequireAuthorization(Editor).WithName("RejectQuote");
        group.MapPost("/quotes/{id:guid}/revise", ReviseQuoteAsync).RequireAuthorization(Editor).WithName("ReviseQuote");
        group.MapDelete("/quotes/{id:guid}", DeleteQuoteAsync).RequireAuthorization(Editor).WithName("DeleteQuote");

        return endpoints;
    }

    private static async Task<Ok<PagedResult<ProductResponse>>> ListProductsAsync([AsParameters] ProductListQuery query, SalesService service, CancellationToken ct) =>
        TypedResults.Ok(await service.ProductsAsync(query, ct));

    private static async Task<Ok<PagedResult<QuoteListItem>>> ListQuotesAsync([AsParameters] QuoteListQuery query, SalesService service, CancellationToken ct) =>
        TypedResults.Ok(await service.QuotesAsync(query, ct));

    private static async Task<Created<ProductResponse>> CreateProductAsync(ProductRequest request, SalesService service, CancellationToken ct)
    {
        var created = await service.CreateProductAsync(request, ct);
        return TypedResults.Created($"/api/v1/sales/products/{created.Id}", created);
    }

    private static async Task<Created<QuoteResponse>> CreateQuoteAsync(QuoteRequest request, SalesService service, CancellationToken ct)
    {
        var created = await service.CreateQuoteAsync(request, ct);
        return TypedResults.Created($"/api/v1/sales/quotes/{created.Id}", created);
    }

    private static async Task<Created<QuoteResponse>> ReviseQuoteAsync(Guid id, SalesService service, CancellationToken ct)
    {
        var created = await service.ReviseQuoteAsync(id, ct);
        return TypedResults.Created($"/api/v1/sales/quotes/{created.Id}", created);
    }

    private static async Task<NoContent> DeleteProductAsync(Guid id, SalesService service, CancellationToken ct)
    {
        await service.DeleteProductAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DeleteQuoteAsync(Guid id, SalesService service, CancellationToken ct)
    {
        await service.DeleteQuoteAsync(id, ct);
        return TypedResults.NoContent();
    }
}
