using System.IO.Compression;
using System.Net;
using AgencyHub.Api.IntegrationTests.Auth;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Modules.Finance.Application;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.Modules.Finance.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Sales.Application;
using AgencyHub.Modules.Sales.Domain;
using AgencyHub.SharedKernel.Pagination;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Api.IntegrationTests.Finance;

public sealed class FinanceApiTests : IDisposable
{
    private readonly ApiFactory _factory;

    public FinanceApiTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(database.ConnectionString);
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Invoice_lifecycle_numbers_settles_and_cancels()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);
        var clientId = await NewClientAsync(owner.Http);
        var accountId = await owner.Http.CreateAndReadIdAsync("/api/v1/finance/accounts", new AccountRequest("Banka", AccountType.Bank, null, "TR33 0006 1005 1978 6457 8413 26", 0, true));

        var draft = await (await member.Http.PostJsonAsync("/api/v1/finance/invoices", NewInvoice(clientId,
            Line() with { Quantity = 2 }, Line() with { Description = "Hosting", UnitPrice = 500m, VatRate = 20, DiscountPercent = 10 }))).ReadAsync<InvoiceResponse>();
        Assert.Equal((InvoiceStatus.Draft, (string?)null), (draft.Status, draft.Number));
        Assert.Equal((2_450m, 490m, 2_940m), (draft.NetTotal, draft.VatTotal, draft.GrandTotal));
        Assert.Equal(draft.IssueDate.AddDays(15), draft.DueDate); // default payment term

        var issued = await (await member.Http.PostJsonAsync($"/api/v1/finance/invoices/{draft.Id}/issue", new { })).ReadAsync<InvoiceResponse>();
        var year = issued.IssueDate.Year;
        Assert.Equal((InvoiceStatus.Issued, $"FTR-{year}-000001"), (issued.Status, issued.Number));
        using var issueAgain = await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{draft.Id}/issue", new { });
        using var editIssued = await owner.Http.PutJsonAsync($"/api/v1/finance/invoices/{draft.Id}", NewInvoice(clientId, Line()));
        using var deleteIssued = await owner.Http.DeletePathAsync($"/api/v1/finance/invoices/{draft.Id}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, issueAgain.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, editIssued.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, deleteIssued.StatusCode);

        // Billing details are remembered for the client after the first issue.
        var billing = await (await owner.Http.GetPathAsync($"/api/v1/finance/clients/{clientId}/billing")).ReadAsync<BillingResponse>();
        Assert.Equal((true, "1234567890"), (billing.IsSaved, billing.TaxNumber));

        // Partial collection with a receipt number; overpaying an invoice is refused.
        using var tooMuch = await member.Http.PostJsonAsync("/api/v1/finance/payments", Collection(accountId, clientId, 5_000m, (issued.Id, 3_000m)));
        var payment = await (await member.Http.PostJsonAsync("/api/v1/finance/payments", Collection(accountId, clientId, 2_000m, (issued.Id, 1_500m)))).ReadAsync<PaymentResponse>();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMuch.StatusCode);
        Assert.Equal(($"TAH-{year}-000001", 500m), (payment.Number, payment.UnallocatedAmount));

        var afterPayment = await (await owner.Http.GetPathAsync($"/api/v1/finance/invoices/{issued.Id}")).ReadAsync<InvoiceResponse>();
        var statement = await (await owner.Http.GetPathAsync($"/api/v1/finance/clients/{clientId}/statement")).ReadAsync<StatementResponse>();
        var accounts = await (await owner.Http.GetPathAsync("/api/v1/finance/accounts")).ReadAsync<List<AccountResponse>>();
        Assert.Equal((1_500m, 1_440m), (afterPayment.PaidAmount, afterPayment.OpenAmount));
        var currency = Assert.Single(statement.Currencies);
        Assert.Equal((2_940m, 2_000m, 940m), (currency.Debit, currency.Credit, currency.Balance)); // the advance counts as credit
        Assert.Equal(2_000m, Assert.Single(accounts).Balance);

        // Cancelling: collections first (admin only), then the invoice.
        using var cancelSettled = await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{issued.Id}/cancel", new ReasonRequest("Hatalı"));
        using var memberCancel = await member.Http.PostJsonAsync($"/api/v1/finance/payments/{payment.Id}/cancel", new ReasonRequest("Hatalı"));
        (await owner.Http.PostJsonAsync($"/api/v1/finance/payments/{payment.Id}/cancel", new ReasonRequest("Yanlış hesap"))).EnsureSuccessStatusCode();
        var cancelled = await (await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{issued.Id}/cancel", new ReasonRequest("Yanlış müşteri"))).ReadAsync<InvoiceResponse>();
        var next = await (await member.Http.PostJsonAsync("/api/v1/finance/invoices", NewInvoice(clientId, Line()))).ReadAsync<InvoiceResponse>();
        var nextIssued = await (await member.Http.PostJsonAsync($"/api/v1/finance/invoices/{next.Id}/issue", new { })).ReadAsync<InvoiceResponse>();
        var balances = await (await owner.Http.GetPathAsync("/api/v1/finance/clients/balances")).ReadAsync<List<PartyBalance>>();
        using var deleteClient = await owner.Http.DeletePathAsync($"/api/v1/clients/{clientId}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, cancelSettled.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, memberCancel.StatusCode);
        Assert.Equal((InvoiceStatus.Cancelled, $"FTR-{year}-000001", 0m), (cancelled.Status, cancelled.Number, cancelled.PaidAmount));
        Assert.Equal($"FTR-{year}-000002", nextIssued.Number); // the cancelled number is never reused
        Assert.Equal(1_200m, Assert.Single(balances).Balance);
        Assert.Equal(HttpStatusCode.Conflict, deleteClient.StatusCode);
    }

    [Fact]
    public async Task Returns_reduce_the_original_and_cannot_exceed_it()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await NewClientAsync(owner.Http);
        var original = await IssueAsync(owner.Http, NewInvoice(clientId, Line() with { Quantity = 3 })); // 3.600 incl. VAT

        var returnDraft = await (await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{original.Id}/return", new { })).ReadAsync<InvoiceResponse>();
        Assert.Equal((InvoiceKind.Return, original.Id, 3_600m), (returnDraft.Kind, returnDraft.OriginalInvoiceId, returnDraft.GrandTotal));

        var partial = await (await owner.Http.PutJsonAsync($"/api/v1/finance/invoices/{returnDraft.Id}", NewInvoice(clientId, Line()))).ReadAsync<InvoiceResponse>();
        var issuedReturn = await (await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{partial.Id}/issue", new { })).ReadAsync<InvoiceResponse>();
        var afterReturn = await (await owner.Http.GetPathAsync($"/api/v1/finance/invoices/{original.Id}")).ReadAsync<InvoiceResponse>();
        Assert.StartsWith($"IAD-{issuedReturn.IssueDate.Year}-", issuedReturn.Number, StringComparison.Ordinal);
        Assert.Equal((1_200m, 2_400m), (afterReturn.ReturnedAmount, afterReturn.OpenAmount));
        Assert.Single(afterReturn.Returns);

        // A second full return would exceed what is left.
        var tooBig = await (await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{original.Id}/return", new { })).ReadAsync<InvoiceResponse>();
        using var issueTooBig = await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{tooBig.Id}/issue", new { });
        using var cancelOriginal = await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{original.Id}/cancel", new ReasonRequest("x"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, issueTooBig.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, cancelOriginal.StatusCode); // returns must be cancelled first

        (await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{issuedReturn.Id}/cancel", new ReasonRequest("İade geri alındı"))).EnsureSuccessStatusCode();
        var restored = await (await owner.Http.GetPathAsync($"/api/v1/finance/invoices/{original.Id}")).ReadAsync<InvoiceResponse>();
        Assert.Equal((0m, 3_600m), (restored.ReturnedAmount, restored.OpenAmount));
    }

    [Fact]
    public async Task Accepted_quotes_become_draft_invoices()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await NewClientAsync(owner.Http);
        var quote = await (await owner.Http.PostJsonAsync("/api/v1/sales/quotes", new QuoteRequest(clientId, null, "Web sitesi", null, "musteri@ornek.test", null, null, null, 10, null, null,
        [
            new QuoteLineRequest(null, "Tasarım", 1, ProductUnit.Project, 10_000m, null, 20, Recurrence.None),
            new QuoteLineRequest(null, "Bakım", 1, ProductUnit.Month, 1_000m, null, 20, Recurrence.Monthly),
        ]))).ReadAsync<QuoteResponse>();

        using var notAccepted = await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/from-quote/{quote.Id}", new { });
        (await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{quote.Id}/send", new SendQuoteRequest(false, null, null))).EnsureSuccessStatusCode();
        (await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{quote.Id}/accept", new DecisionRequest(null))).EnsureSuccessStatusCode();
        var invoice = await (await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/from-quote/{quote.Id}", new { })).ReadAsync<InvoiceResponse>();
        var byQuote = await (await owner.Http.GetPathAsync($"/api/v1/finance/invoices?quoteId={quote.Id}")).ReadAsync<PagedResult<InvoiceListItem>>();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, notAccepted.StatusCode);
        Assert.Equal((InvoiceStatus.Draft, quote.Id, quote.Number), (invoice.Status, invoice.QuoteId, invoice.QuoteNumber));
        Assert.Equal([InvoiceUnit.Project, InvoiceUnit.Month], invoice.Lines.Select(l => l.Unit));
        Assert.Equal((quote.NetTotal, quote.GrandTotal), (invoice.NetTotal, invoice.GrandTotal));
        Assert.Equal("musteri@ornek.test", invoice.BillingEmail);
        Assert.Equal(invoice.Id, Assert.Single(byQuote.Items).Id);
    }

    [Fact]
    public async Task Expenses_suppliers_accounts_transfers_aging_and_export()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var cash = await (await owner.Http.PostJsonAsync("/api/v1/finance/accounts", new AccountRequest("Kasa", AccountType.Cash, "TRY", null, 10_000m, true))).ReadAsync<AccountResponse>();
        var bank = await (await owner.Http.PostJsonAsync("/api/v1/finance/accounts", new AccountRequest("Banka", AccountType.Bank, "TRY", null, 0, true))).ReadAsync<AccountResponse>();
        var usd = await (await owner.Http.PostJsonAsync("/api/v1/finance/accounts", new AccountRequest("USD hesabı", AccountType.Bank, "usd", null, 0, true))).ReadAsync<AccountResponse>();
        var supplierId = await owner.Http.CreateAndReadIdAsync("/api/v1/finance/suppliers", new SupplierRequest("Hosting A.Ş.", "1111111111", "Kadıköy", null, null, null, null, true));
        var categories = await (await owner.Http.GetPathAsync("/api/v1/finance/expense-categories")).ReadAsync<List<CategoryResponse>>();
        var hosting = categories.Single(c => c.Name == "Sunucu ve hosting").Id;
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));

        var paid = await (await owner.Http.PostJsonAsync("/api/v1/finance/expenses",
            new ExpenseRequest(hosting, supplierId, "Sunucu kirası", "ABC2026000000123", today, null, null, null, 1_000m, 20, cash.Id, null))).ReadAsync<ExpenseResponse>();
        var unpaid = await (await owner.Http.PostJsonAsync("/api/v1/finance/expenses",
            new ExpenseRequest(hosting, supplierId, "Yedekleme", null, today.AddDays(-45), today.AddDays(-40), null, null, 500m, 20, null, null))).ReadAsync<ExpenseResponse>();
        using var wrongCurrencyPayment = await owner.Http.PostJsonAsync("/api/v1/finance/expenses",
            new ExpenseRequest(hosting, null, "Lisans", null, today, null, null, null, 100m, 20, usd.Id, null));
        (await owner.Http.PostJsonAsync("/api/v1/finance/payments", new PaymentRequest(PaymentKind.Transfer, cash.Id, bank.Id, null, null, null, 3_000m, null, "Bankaya yatırıldı", null)))
            .EnsureSuccessStatusCode();
        using var crossCurrencyTransfer = await owner.Http.PostJsonAsync("/api/v1/finance/payments", new PaymentRequest(PaymentKind.Transfer, cash.Id, usd.Id, null, null, null, 1m, null, null, null));
        using var deleteUsedCategory = await owner.Http.DeletePathAsync($"/api/v1/finance/expense-categories/{hosting}");
        using var deleteUsedAccount = await owner.Http.DeletePathAsync($"/api/v1/finance/accounts/{cash.Id}");
        using var deletePaidExpense = await owner.Http.DeletePathAsync($"/api/v1/finance/expenses/{paid.Id}");

        var accounts = (await (await owner.Http.GetPathAsync("/api/v1/finance/accounts")).ReadAsync<List<AccountResponse>>()).ToDictionary(a => a.Id);
        var ledger = await (await owner.Http.GetPathAsync($"/api/v1/finance/accounts/{cash.Id}/transactions")).ReadAsync<List<AccountTransaction>>();
        var supplier = await (await owner.Http.GetPathAsync($"/api/v1/finance/suppliers/{supplierId}/statement")).ReadAsync<StatementResponse>();
        var aging = await (await owner.Http.GetPathAsync("/api/v1/finance/aging?type=payable")).ReadAsync<AgingResponse>();
        var summary = await (await owner.Http.GetPathAsync("/api/v1/finance/summary")).ReadAsync<FinanceSummaryResponse>();

        Assert.Equal((1_200m, 0m), (paid.PaidAmount, paid.OpenAmount));
        Assert.True(unpaid.IsOverdue);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongCurrencyPayment.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, crossCurrencyTransfer.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, deleteUsedCategory.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, deleteUsedAccount.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, deletePaidExpense.StatusCode);
        Assert.Equal((5_800m, 3_000m), (accounts[cash.Id].Balance, accounts[bank.Id].Balance));
        Assert.Equal(5_800m, ledger[^1].Balance);
        Assert.Equal(600m, Assert.Single(supplier.Currencies).Balance); // what the agency still owes
        Assert.Equal(600m, Assert.Single(aging.Totals).Days31To60);
        Assert.Equal(new AgencyHub.Modules.Finance.Application.CurrencyAmount("TRY", 600m), Assert.Single(summary.Payable));

        using var export = await owner.Http.GetPathAsync($"/api/v1/finance/export?from={today.AddDays(-60):yyyy-MM-dd}&to={today:yyyy-MM-dd}");
        export.EnsureSuccessStatusCode();
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", export.Content.Headers.ContentType?.MediaType);
        using var zip = new ZipArchive(await export.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
        Assert.Equal(4, zip.Entries.Count(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Foreign_currency_documents_use_the_previous_tcmb_bulletin()
    {
        // Far-future dates keep this test's platform-wide rates away from other tests (which use today's date).
        var bulletin = new DateOnly(2035, 3, 1);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinanceModuleDbContext>();
            db.ExchangeRates.Add(new ExchangeRate(bulletin, "USD", 40.0000m, 41.0000m, DateTimeOffset.UtcNow));
            db.ExchangeRates.Add(new ExchangeRate(bulletin.AddDays(1), "USD", 50.0000m, 51.0000m, DateTimeOffset.UtcNow)); // same-day bulletin is not used
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await NewClientAsync(owner.Http);
        var issueDate = bulletin.AddDays(1);
        var usdAccount = await (await owner.Http.PostJsonAsync("/api/v1/finance/accounts", new AccountRequest("USD", AccountType.Bank, "USD", null, 0, true))).ReadAsync<AccountResponse>();

        var rates = await (await owner.Http.GetPathAsync($"/api/v1/finance/rates?date={issueDate:yyyy-MM-dd}")).ReadAsync<List<RateResponse>>();
        var invoice = await IssueAsync(owner.Http, NewInvoice(clientId, Line()) with { Currency = "USD", IssueDate = issueDate, DueDate = issueDate });
        var tryInvoice = await IssueAsync(owner.Http, NewInvoice(clientId, Line()));
        using var noRate = await owner.Http.PostJsonAsync("/api/v1/finance/invoices", NewInvoice(clientId, Line()) with { Currency = "CHF", IssueDate = issueDate });
        using var manualRate = await owner.Http.PostJsonAsync("/api/v1/finance/invoices", NewInvoice(clientId, Line()) with { Currency = "CHF", IssueDate = issueDate, ExchangeRate = 45.5m });
        using var wrongCurrency = await owner.Http.PostJsonAsync("/api/v1/finance/payments",
            new PaymentRequest(PaymentKind.ClientCollection, usdAccount.Id, null, clientId, null, issueDate, 100m, null, null, [new AllocationRequest(tryInvoice.Id, 100m)]));
        var collection = await (await owner.Http.PostJsonAsync("/api/v1/finance/payments",
            new PaymentRequest(PaymentKind.ClientCollection, usdAccount.Id, null, clientId, null, issueDate, 1_200m, null, null, [new AllocationRequest(invoice.Id, 1_200m)]))).ReadAsync<PaymentResponse>();
        var balances = await (await owner.Http.GetPathAsync("/api/v1/finance/clients/balances")).ReadAsync<List<PartyBalance>>();

        Assert.Equal((bulletin, 41.0000m), (Assert.Single(rates).BulletinDate, rates[0].Suggested));
        Assert.Equal(("USD", 41.0000m, 49_200m), (invoice.Currency, invoice.ExchangeRate, invoice.GrandTotalBase));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noRate.StatusCode);
        Assert.Equal(HttpStatusCode.Created, manualRate.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongCurrency.StatusCode);
        Assert.Equal(("USD", 49_200m), (collection.Currency, collection.AmountBase));
        Assert.Equal(0m, balances.Single(b => b.Currency == "USD").Balance); // balances stay per currency
        Assert.Equal(1_200m, balances.Single(b => b.Currency == "TRY").Balance);
    }

    [Fact]
    public async Task Another_agency_cannot_see_or_settle_foreign_documents()
    {
        using var agencyA = await _factory.CreateAgencyUserClientAsync();
        using var agencyB = await _factory.CreateAgencyUserClientAsync();
        using var viewerA = await _factory.CreateAgencyUserClientAsync(AgencyRole.Viewer, agencyA.User.AgencyId);
        var clientA = await NewClientAsync(agencyA.Http);
        var invoiceA = await IssueAsync(agencyA.Http, NewInvoice(clientA, Line()));
        var accountA = await agencyA.Http.CreateAndReadIdAsync("/api/v1/finance/accounts", new AccountRequest("Kasa A", AccountType.Cash, null, null, 0, true));
        var clientB = await NewClientAsync(agencyB.Http);
        var accountB = await agencyB.Http.CreateAndReadIdAsync("/api/v1/finance/accounts", new AccountRequest("Kasa B", AccountType.Cash, null, null, 0, true));

        using var get = await agencyB.Http.GetPathAsync($"/api/v1/finance/invoices/{invoiceA.Id}");
        using var cancel = await agencyB.Http.PostJsonAsync($"/api/v1/finance/invoices/{invoiceA.Id}/cancel", new ReasonRequest("x"));
        using var onForeignClient = await agencyB.Http.PostJsonAsync("/api/v1/finance/invoices", NewInvoice(clientA, Line()));
        using var foreignAccount = await agencyB.Http.PostJsonAsync("/api/v1/finance/payments", Collection(accountA, clientB, 10m));
        using var foreignInvoice = await agencyB.Http.PostJsonAsync("/api/v1/finance/payments", Collection(accountB, clientB, 10m, (invoiceA.Id, 10m)));
        using var foreignStatement = await agencyB.Http.GetPathAsync($"/api/v1/finance/clients/{clientA}/statement");
        using var viewerList = await viewerA.Http.GetPathAsync("/api/v1/finance/invoices");
        var listOfB = await (await agencyB.Http.GetPathAsync("/api/v1/finance/invoices")).ReadAsync<PagedResult<InvoiceListItem>>();
        var invoiceB = await IssueAsync(agencyB.Http, NewInvoice(clientB, Line()));

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, onForeignClient.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignAccount.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignInvoice.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignStatement.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, viewerList.StatusCode); // financial data needs editor rights
        Assert.Empty(listOfB.Items);
        Assert.EndsWith("-000001", invoiceB.Number, StringComparison.Ordinal); // numbering is per agency
    }

    [Fact]
    public async Task Concurrent_issues_get_gapless_numbers()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await NewClientAsync(owner.Http);
        var drafts = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            drafts.Add(await owner.Http.CreateAndReadIdAsync("/api/v1/finance/invoices", NewInvoice(clientId, Line())));
        }

        var responses = await Task.WhenAll(drafts.Select(id => owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{id}/issue", new { })));
        var numbers = new List<string>();
        foreach (var response in responses)
        {
            numbers.Add((await response.ReadAsync<InvoiceResponse>()).Number!);
            response.Dispose();
        }

        Assert.Equal(Enumerable.Range(1, 6).Select(n => n.ToString("D6", System.Globalization.CultureInfo.InvariantCulture)), numbers.Select(n => n[^6..]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Invalid_input_is_rejected()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await NewClientAsync(owner.Http);
        var accountId = await owner.Http.CreateAndReadIdAsync("/api/v1/finance/accounts", new AccountRequest("Kasa", AccountType.Cash, null, null, 0, true));
        var empty = await (await owner.Http.PostJsonAsync("/api/v1/finance/invoices", NewInvoice(clientId))).ReadAsync<InvoiceResponse>();

        using var badVat = await owner.Http.PostJsonAsync("/api/v1/finance/invoices", NewInvoice(clientId, Line() with { VatRate = 18 }));
        using var badTaxNumber = await owner.Http.PostJsonAsync("/api/v1/finance/invoices", NewInvoice(clientId, Line()) with { Billing = new BillingRequest("A", "123", null, null, null, null) });
        using var issueEmpty = await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{empty.Id}/issue", new { });
        using var refundWithAllocation = await owner.Http.PostJsonAsync("/api/v1/finance/payments",
            new PaymentRequest(PaymentKind.ClientRefund, accountId, null, clientId, null, null, 10m, null, null, [new AllocationRequest(empty.Id, 10m)]));
        using var draftAllocation = await owner.Http.PostJsonAsync("/api/v1/finance/payments", Collection(accountId, clientId, 10m, (empty.Id, 10m)));
        using var samePrefixes = await owner.Http.PutJsonAsync("/api/v1/finance/settings", new FinanceSettingsRequest("FTR", "ftr", "TAH", 15, RateKind.ForexSelling, null));

        Assert.Equal(HttpStatusCode.BadRequest, badVat.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badTaxNumber.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, issueEmpty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, refundWithAllocation.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, draftAllocation.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, samePrefixes.StatusCode);
    }

    private static InvoiceLineRequest Line() => new(null, "Danışmanlık", 1, InvoiceUnit.Hour, 1_000m, null, 20);

    private static InvoiceRequest NewInvoice(Guid clientId, params InvoiceLineRequest[] lines) =>
        new(clientId, new BillingRequest("Örnek Ltd. Şti.", "1234567890", "Kadıköy", "Moda Cad. 1", "İstanbul", "muhasebe@ornek.test"), null, null, null, null, null, null, lines);

    private static PaymentRequest Collection(Guid accountId, Guid clientId, decimal amount, params (Guid Invoice, decimal Amount)[] allocations) =>
        new(PaymentKind.ClientCollection, accountId, null, clientId, null, null, amount, null, null, allocations.Select(a => new AllocationRequest(a.Invoice, a.Amount)).ToList());

    private static async Task<InvoiceResponse> IssueAsync(HttpClient http, InvoiceRequest request)
    {
        var id = await http.CreateAndReadIdAsync("/api/v1/finance/invoices", request);
        return await (await http.PostJsonAsync($"/api/v1/finance/invoices/{id}/issue", new { })).ReadAsync<InvoiceResponse>();
    }

    private static Task<Guid> NewClientAsync(HttpClient http) =>
        http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Müşteri " + Guid.NewGuid().ToString("N")[..6] });
}
