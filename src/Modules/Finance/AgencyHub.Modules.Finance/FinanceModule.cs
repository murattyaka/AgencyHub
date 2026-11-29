using AgencyHub.Infrastructure.Export;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Client.Contracts;
using AgencyHub.Modules.Finance.Application;
using AgencyHub.Modules.Finance.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.SharedKernel.Pagination;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Finance;

/// <summary>
/// Invoices, client/supplier balances, cash and bank accounts, payments, expenses and TCMB rates (F3).
/// API: AddFinanceModule (requires the Client, Sales and Identity modules). Worker: AddFinanceEngine only
/// (requires AddOutboundAccess for the trusted TCMB client).
/// </summary>
public static class FinanceModule
{
    public static IServiceCollection AddFinanceModule(this IServiceCollection services)
    {
        services.AddModuleDbContext<FinanceModuleDbContext>(FinanceModuleDbContext.Schema);
        services.AddOptions<FinanceOptions>().BindConfiguration(FinanceOptions.SectionName);
        services.AddScoped<FinanceService>();
        AddAutomationServices(services);
        services.AddScoped<IClientReferenceCheck, FinanceClientReferenceCheck>();
        services.AddValidatorsFromAssemblyContaining<FinanceService>(includeInternalTypes: true);
        return services;
    }

    /// <summary>Worker only, instead of AddFinanceModule: rates need no client/quote services (DI validation stays clean).</summary>
    public static IServiceCollection AddFinanceEngine(this IServiceCollection services)
    {
        services.AddModuleDbContext<FinanceModuleDbContext>(FinanceModuleDbContext.Schema);
        services.AddOptions<FinanceOptions>().BindConfiguration(FinanceOptions.SectionName);
        services.AddScoped<ExchangeRateUpdater>();
        services.AddHostedService<ExchangeRateScheduler>();
        AddEDocumentProcessing(services);
        services.AddOptions<EDocumentOptions>().BindConfiguration(EDocumentOptions.SectionName);
        services.AddHostedService<EDocumentScheduler>();
        AddAutomationServices(services);
        services.AddHostedService<FinanceAutomationScheduler>();
        return services;
    }

    /// <summary>
    /// Issuing, subscription billing and the daily automation (F4). Needs the Client, Crm and Sales contracts,
    /// Identity (members, agency name, active agencies) and AddEmail().
    /// </summary>
    private static void AddAutomationServices(IServiceCollection services)
    {
        services.AddOptions<FinanceAutomationOptions>().BindConfiguration(FinanceAutomationOptions.SectionName);
        services.AddScoped<InvoiceIssuer>();
        services.AddScoped<SubscriptionBilling>();
        services.AddScoped<FinanceAutomation>();
        // Akış Stüdyosu: live invoice state after waits and approvals (issued and overdue events carry the same fields).
        services.AddScoped<IAutomationDataRefresher>(sp => new InvoiceAutomationRefresher(sp.GetRequiredService<FinanceModuleDbContext>(), AutomationEventTypes.InvoiceIssued));
        services.AddScoped<IAutomationDataRefresher>(sp => new InvoiceAutomationRefresher(sp.GetRequiredService<FinanceModuleDbContext>(), AutomationEventTypes.InvoiceOverdue));
    }

    /// <summary>
    /// e-document sending without the scheduler (Worker, and integration tests that drive the sender directly).
    /// New integrator adapters are registered here as further <see cref="IEInvoiceProvider"/> implementations.
    /// </summary>
    internal static IServiceCollection AddEDocumentProcessing(IServiceCollection services)
    {
        services.AddOptions<EInvoiceSimulatorOptions>().BindConfiguration(EInvoiceSimulatorOptions.SectionName);
        services.AddSingleton<IEInvoiceProvider, SimulatorEInvoiceProvider>();
        services.AddScoped<EDocumentSender>();
        return services;
    }

    public static IEndpointRouteBuilder MapFinanceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Financial data is limited to editors and above; reversals (cancel) and set-up to admins.
        var group = endpoints.MapGroup("/api/v1/finance").WithTags("Finance");
        const string Editor = AuthorizationPolicies.AgencyEditor;
        const string Admin = AuthorizationPolicies.AgencyAdmin;

        group.MapGet("/settings", (FinanceService s, CancellationToken ct) => s.SettingsAsync(ct)).RequireAuthorization(Editor).WithName("FinanceSettings");
        group.MapPut("/settings", (FinanceSettingsRequest r, FinanceService s, CancellationToken ct) => s.UpdateSettingsAsync(r, ct)).RequireAuthorization(Admin).WithName("UpdateFinanceSettings");
        group.MapGet("/summary", (FinanceService s, CancellationToken ct) => s.SummaryAsync(ct)).RequireAuthorization(Editor).WithName("FinanceSummary");
        group.MapGet("/rates", (DateOnly? date, FinanceService s, CancellationToken ct) => s.RatesAsync(date, ct)).RequireAuthorization(Editor).WithName("ExchangeRates");
        group.MapGet("/aging", (string? type, FinanceService s, CancellationToken ct) => s.AgingAsync(type, ct)).RequireAuthorization(Editor).WithName("Aging");
        group.MapGet("/export", ExportAsync).RequireAuthorization(Editor).WithName("ExportFinance");

        // Clients (cari)
        group.MapGet("/clients/balances", (FinanceService s, CancellationToken ct) => s.ClientBalancesAsync(ct)).RequireAuthorization(Editor).WithName("ClientBalances");
        group.MapGet("/clients/{clientId:guid}/statement", (Guid clientId, FinanceService s, CancellationToken ct) => s.ClientStatementAsync(clientId, ct)).RequireAuthorization(Editor).WithName("ClientStatement");
        group.MapGet("/clients/{clientId:guid}/billing", (Guid clientId, FinanceService s, CancellationToken ct) => s.BillingAsync(clientId, ct)).RequireAuthorization(Editor).WithName("ClientBilling");
        group.MapPut("/clients/{clientId:guid}/billing", (Guid clientId, BillingRequest r, FinanceService s, CancellationToken ct) => s.UpdateBillingAsync(clientId, r, ct)).RequireAuthorization(Editor).WithName("UpdateClientBilling");

        // Invoices
        group.MapGet("/invoices", ListInvoicesAsync).RequireAuthorization(Editor).WithName("ListInvoices");
        group.MapGet("/invoices/{id:guid}", (Guid id, FinanceService s, CancellationToken ct) => s.GetInvoiceAsync(id, ct)).RequireAuthorization(Editor).WithName("GetInvoice");
        group.MapPost("/invoices", CreateInvoiceAsync).RequireAuthorization(Editor).WithName("CreateInvoice");
        group.MapPost("/invoices/from-quote/{quoteId:guid}", CreateFromQuoteAsync).RequireAuthorization(Editor).WithName("CreateInvoiceFromQuote");
        group.MapPut("/invoices/{id:guid}", (Guid id, InvoiceRequest r, FinanceService s, CancellationToken ct) => s.UpdateInvoiceAsync(id, r, ct)).RequireAuthorization(Editor).WithName("UpdateInvoice");
        group.MapDelete("/invoices/{id:guid}", DeleteInvoiceAsync).RequireAuthorization(Editor).WithName("DeleteInvoice");
        group.MapPost("/invoices/{id:guid}/issue", (Guid id, FinanceService s, CancellationToken ct) => s.IssueInvoiceAsync(id, ct)).RequireAuthorization(Editor).WithName("IssueInvoice");
        group.MapPost("/invoices/{id:guid}/cancel", (Guid id, ReasonRequest r, FinanceService s, CancellationToken ct) => s.CancelInvoiceAsync(id, r, ct)).RequireAuthorization(Admin).WithName("CancelInvoice");
        group.MapPost("/invoices/{id:guid}/return", CreateReturnAsync).RequireAuthorization(Editor).WithName("CreateReturnInvoice");

        // Payments
        group.MapGet("/payments", ListPaymentsAsync).RequireAuthorization(Editor).WithName("ListPayments");
        group.MapGet("/payments/{id:guid}", (Guid id, FinanceService s, CancellationToken ct) => s.GetPaymentAsync(id, ct)).RequireAuthorization(Editor).WithName("GetPayment");
        group.MapPost("/payments", CreatePaymentAsync).RequireAuthorization(Editor).WithName("CreatePayment");
        group.MapPost("/payments/{id:guid}/cancel", (Guid id, ReasonRequest r, FinanceService s, CancellationToken ct) => s.CancelPaymentAsync(id, r, ct)).RequireAuthorization(Admin).WithName("CancelPayment");

        // Accounts
        group.MapGet("/accounts", (bool? includeInactive, FinanceService s, CancellationToken ct) => s.AccountsAsync(includeInactive == true, ct)).RequireAuthorization(Editor).WithName("ListAccounts");
        group.MapPost("/accounts", CreateAccountAsync).RequireAuthorization(Admin).WithName("CreateAccount");
        group.MapPut("/accounts/{id:guid}", (Guid id, AccountRequest r, FinanceService s, CancellationToken ct) => s.UpdateAccountAsync(id, r, ct)).RequireAuthorization(Admin).WithName("UpdateAccount");
        group.MapDelete("/accounts/{id:guid}", DeleteAccountAsync).RequireAuthorization(Admin).WithName("DeleteAccount");
        group.MapGet("/accounts/{id:guid}/transactions", (Guid id, FinanceService s, CancellationToken ct) => s.AccountTransactionsAsync(id, ct)).RequireAuthorization(Editor).WithName("AccountTransactions");

        // Suppliers
        group.MapGet("/suppliers", (bool? includeInactive, string? search, FinanceService s, CancellationToken ct) => s.SuppliersAsync(includeInactive == true, search, ct)).RequireAuthorization(Editor).WithName("ListSuppliers");
        group.MapPost("/suppliers", CreateSupplierAsync).RequireAuthorization(Editor).WithName("CreateSupplier");
        group.MapPut("/suppliers/{id:guid}", (Guid id, SupplierRequest r, FinanceService s, CancellationToken ct) => s.UpdateSupplierAsync(id, r, ct)).RequireAuthorization(Editor).WithName("UpdateSupplier");
        group.MapDelete("/suppliers/{id:guid}", DeleteSupplierAsync).RequireAuthorization(Admin).WithName("DeleteSupplier");
        group.MapGet("/suppliers/{id:guid}/statement", (Guid id, FinanceService s, CancellationToken ct) => s.SupplierStatementAsync(id, ct)).RequireAuthorization(Editor).WithName("SupplierStatement");

        // Expense categories and expenses
        group.MapGet("/expense-categories", (FinanceService s, CancellationToken ct) => s.CategoriesAsync(ct)).RequireAuthorization(Editor).WithName("ListExpenseCategories");
        group.MapPost("/expense-categories", CreateCategoryAsync).RequireAuthorization(Admin).WithName("CreateExpenseCategory");
        group.MapPut("/expense-categories/{id:guid}", (Guid id, CategoryRequest r, FinanceService s, CancellationToken ct) => s.UpdateCategoryAsync(id, r, ct)).RequireAuthorization(Admin).WithName("UpdateExpenseCategory");
        group.MapDelete("/expense-categories/{id:guid}", DeleteCategoryAsync).RequireAuthorization(Admin).WithName("DeleteExpenseCategory");
        group.MapGet("/expenses", ListExpensesAsync).RequireAuthorization(Editor).WithName("ListExpenses");
        group.MapGet("/expenses/{id:guid}", (Guid id, FinanceService s, CancellationToken ct) => s.GetExpenseAsync(id, ct)).RequireAuthorization(Editor).WithName("GetExpense");
        group.MapPost("/expenses", CreateExpenseAsync).RequireAuthorization(Editor).WithName("CreateExpense");
        group.MapPut("/expenses/{id:guid}", (Guid id, ExpenseRequest r, FinanceService s, CancellationToken ct) => s.UpdateExpenseAsync(id, r, ct)).RequireAuthorization(Editor).WithName("UpdateExpense");
        group.MapDelete("/expenses/{id:guid}", DeleteExpenseAsync).RequireAuthorization(Editor).WithName("DeleteExpense");

        // Subscriptions and automation (F4)
        group.MapGet("/subscriptions", ([AsParameters] SubscriptionListQuery q, FinanceService s, CancellationToken ct) => s.SubscriptionsAsync(q, ct)).RequireAuthorization(Editor).WithName("ListSubscriptions");
        group.MapGet("/subscriptions/{id:guid}", (Guid id, FinanceService s, CancellationToken ct) => s.GetSubscriptionAsync(id, ct)).RequireAuthorization(Editor).WithName("GetSubscription");
        group.MapPost("/subscriptions", CreateSubscriptionAsync).RequireAuthorization(Editor).WithName("CreateSubscription");
        group.MapPost("/subscriptions/from-quote/{quoteId:guid}", (Guid quoteId, SubscriptionFromQuoteRequest r, FinanceService s, CancellationToken ct) => s.CreateSubscriptionsFromQuoteAsync(quoteId, r, ct))
            .RequireAuthorization(Editor).WithName("CreateSubscriptionsFromQuote");
        group.MapPut("/subscriptions/{id:guid}", (Guid id, SubscriptionRequest r, FinanceService s, CancellationToken ct) => s.UpdateSubscriptionAsync(id, r, ct)).RequireAuthorization(Editor).WithName("UpdateSubscription");
        group.MapPost("/subscriptions/{id:guid}/pause", (Guid id, FinanceService s, CancellationToken ct) => s.PauseSubscriptionAsync(id, ct)).RequireAuthorization(Editor).WithName("PauseSubscription");
        group.MapPost("/subscriptions/{id:guid}/resume", (Guid id, FinanceService s, CancellationToken ct) => s.ResumeSubscriptionAsync(id, ct)).RequireAuthorization(Editor).WithName("ResumeSubscription");
        group.MapPost("/subscriptions/{id:guid}/end", (Guid id, EndSubscriptionRequest r, FinanceService s, CancellationToken ct) => s.EndSubscriptionAsync(id, r, ct)).RequireAuthorization(Editor).WithName("EndSubscription");
        group.MapPost("/subscriptions/{id:guid}/invoice-now", (Guid id, FinanceService s, CancellationToken ct) => s.InvoiceSubscriptionNowAsync(id, ct)).RequireAuthorization(Editor).WithName("InvoiceSubscriptionNow");
        group.MapDelete("/subscriptions/{id:guid}", DeleteSubscriptionAsync).RequireAuthorization(Admin).WithName("DeleteSubscription");
        group.MapGet("/automation", (FinanceService s, CancellationToken ct) => s.AutomationStatusAsync(ct)).RequireAuthorization(Editor).WithName("FinanceAutomationStatus");
        group.MapPost("/automation/run", (FinanceService s, CancellationToken ct) => s.RunAutomationAsync(ct)).RequireAuthorization(Admin).WithName("RunFinanceAutomation");

        // e-Fatura / e-Arşiv (F5): sending happens in the Worker; these endpoints only queue and read.
        group.MapGet("/e-invoice/settings", (FinanceService s, CancellationToken ct) => s.EInvoiceSettingsAsync(ct)).RequireAuthorization(Editor).WithName("EInvoiceSettings");
        group.MapPut("/e-invoice/settings", (EInvoiceSettingsRequest r, FinanceService s, CancellationToken ct) => s.UpdateEInvoiceSettingsAsync(r, ct)).RequireAuthorization(Admin).WithName("UpdateEInvoiceSettings");
        group.MapGet("/e-documents", (Domain.EDocumentStatus? status, FinanceService s, CancellationToken ct) => s.EDocumentsAsync(status, ct)).RequireAuthorization(Editor).WithName("ListEDocuments");
        group.MapGet("/invoices/{id:guid}/e-document", GetEDocumentAsync).RequireAuthorization(Editor).WithName("GetEDocument");
        group.MapPost("/invoices/{id:guid}/e-document", (Guid id, FinanceService s, CancellationToken ct) => s.QueueEDocumentAsync(id, ct)).RequireAuthorization(Editor).WithName("QueueEDocument");
        group.MapPost("/invoices/{id:guid}/e-document/cancel", (Guid id, FinanceService s, CancellationToken ct) => s.RequestEDocumentCancelAsync(id, ct)).RequireAuthorization(Admin).WithName("CancelEDocument");
        group.MapGet("/invoices/{id:guid}/e-document/xml", DownloadEDocumentXmlAsync).RequireAuthorization(Editor).WithName("DownloadEDocumentXml");

        return endpoints;
    }

    private static async Task<Results<Ok<EDocumentResponse>, NoContent>> GetEDocumentAsync(Guid id, FinanceService service, CancellationToken ct) =>
        await service.EDocumentForInvoiceAsync(id, ct) is { } doc ? TypedResults.Ok(doc) : TypedResults.NoContent();

    private static async Task<FileContentHttpResult> DownloadEDocumentXmlAsync(Guid id, FinanceService service, CancellationToken ct)
    {
        var (fileName, xml) = await service.EDocumentXmlAsync(id, ct);
        return TypedResults.File(System.Text.Encoding.UTF8.GetBytes(xml), "application/xml", fileName);
    }

    private static async Task<Ok<PagedResult<InvoiceListItem>>> ListInvoicesAsync([AsParameters] InvoiceListQuery query, FinanceService service, CancellationToken ct) =>
        TypedResults.Ok(await service.InvoicesAsync(query, ct));

    private static async Task<Ok<PagedResult<PaymentResponse>>> ListPaymentsAsync([AsParameters] PaymentListQuery query, FinanceService service, CancellationToken ct) =>
        TypedResults.Ok(await service.PaymentsAsync(query, ct));

    private static async Task<Ok<PagedResult<ExpenseResponse>>> ListExpensesAsync([AsParameters] ExpenseListQuery query, FinanceService service, CancellationToken ct) =>
        TypedResults.Ok(await service.ExpensesAsync(query, ct));

    private static async Task<FileContentHttpResult> ExportAsync([AsParameters] PeriodQuery query, FinanceService service, CancellationToken ct)
    {
        var bytes = await service.ExportAsync(query, ct);
        return TypedResults.File(bytes, XlsxWriter.ContentType, "yaka-yazilim-muhasebe.xlsx");
    }

    private static async Task<Created<InvoiceResponse>> CreateInvoiceAsync(InvoiceRequest request, FinanceService service, CancellationToken ct) =>
        Created(await service.CreateInvoiceAsync(request, ct));

    private static async Task<Created<InvoiceResponse>> CreateFromQuoteAsync(Guid quoteId, FinanceService service, CancellationToken ct) =>
        Created(await service.CreateFromQuoteAsync(quoteId, ct));

    private static async Task<Created<InvoiceResponse>> CreateReturnAsync(Guid id, FinanceService service, CancellationToken ct) =>
        Created(await service.CreateReturnAsync(id, ct));

    private static Created<InvoiceResponse> Created(InvoiceResponse invoice) => TypedResults.Created($"/api/v1/finance/invoices/{invoice.Id}", invoice);

    private static async Task<Created<PaymentResponse>> CreatePaymentAsync(PaymentRequest request, FinanceService service, CancellationToken ct)
    {
        var created = await service.CreatePaymentAsync(request, ct);
        return TypedResults.Created($"/api/v1/finance/payments/{created.Id}", created);
    }

    private static async Task<Created<AccountResponse>> CreateAccountAsync(AccountRequest request, FinanceService service, CancellationToken ct)
    {
        var created = await service.CreateAccountAsync(request, ct);
        return TypedResults.Created($"/api/v1/finance/accounts/{created.Id}", created);
    }

    private static async Task<Created<SupplierResponse>> CreateSupplierAsync(SupplierRequest request, FinanceService service, CancellationToken ct)
    {
        var created = await service.CreateSupplierAsync(request, ct);
        return TypedResults.Created($"/api/v1/finance/suppliers/{created.Id}", created);
    }

    private static async Task<Created<CategoryResponse>> CreateCategoryAsync(CategoryRequest request, FinanceService service, CancellationToken ct)
    {
        var created = await service.CreateCategoryAsync(request, ct);
        return TypedResults.Created($"/api/v1/finance/expense-categories/{created.Id}", created);
    }

    private static async Task<Created<ExpenseResponse>> CreateExpenseAsync(ExpenseRequest request, FinanceService service, CancellationToken ct)
    {
        var created = await service.CreateExpenseAsync(request, ct);
        return TypedResults.Created($"/api/v1/finance/expenses/{created.Id}", created);
    }

    private static async Task<Created<SubscriptionResponse>> CreateSubscriptionAsync(SubscriptionRequest request, FinanceService service, CancellationToken ct)
    {
        var created = await service.CreateSubscriptionAsync(request, ct);
        return TypedResults.Created($"/api/v1/finance/subscriptions/{created.Id}", created);
    }

    private static async Task<NoContent> DeleteSubscriptionAsync(Guid id, FinanceService service, CancellationToken ct)
    {
        await service.DeleteSubscriptionAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DeleteInvoiceAsync(Guid id, FinanceService service, CancellationToken ct)
    {
        await service.DeleteInvoiceAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DeleteAccountAsync(Guid id, FinanceService service, CancellationToken ct)
    {
        await service.DeleteAccountAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DeleteSupplierAsync(Guid id, FinanceService service, CancellationToken ct)
    {
        await service.DeleteSupplierAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DeleteCategoryAsync(Guid id, FinanceService service, CancellationToken ct)
    {
        await service.DeleteCategoryAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DeleteExpenseAsync(Guid id, FinanceService service, CancellationToken ct)
    {
        await service.DeleteExpenseAsync(id, ct);
        return TypedResults.NoContent();
    }
}
