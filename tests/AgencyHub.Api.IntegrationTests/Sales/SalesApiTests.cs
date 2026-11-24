using System.Net;
using AgencyHub.Api.IntegrationTests.Auth;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Modules.Crm.Application;
using AgencyHub.Modules.Crm.Domain;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Sales.Application;
using AgencyHub.Modules.Sales.Domain;
using AgencyHub.SharedKernel.Pagination;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgencyHub.Api.IntegrationTests.Sales;

public sealed class SalesApiTests : IDisposable
{
    private readonly CapturingEmailSender _mail = new();
    private readonly ApiFactory _factory;

    public SalesApiTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(
            database.ConnectionString,
            configureTestServices: services => services.Replace(ServiceDescriptor.Singleton<IEmailSender>(_mail)));
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Quote_lifecycle_numbers_emails_and_wins_the_linked_opportunity()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await NewClientAsync(owner.Http);
        var opportunityId = await owner.Http.CreateAndReadIdAsync("/api/v1/crm/opportunities", new OpportunityRequest(clientId, "Kurumsal site", 10_000m, null, null, null, null, null));
        var productId = await owner.Http.CreateAndReadIdAsync("/api/v1/sales/products",
            new ProductRequest("Bakım paketi", "BKM-01", null, ProductUnit.Month, 2_500m, null, 20, Recurrence.Monthly, true));

        var first = await (await owner.Http.PostJsonAsync("/api/v1/sales/quotes", NewQuote(clientId, opportunityId,
            new QuoteLineRequest(null, "Web sitesi tasarımı", 1, ProductUnit.Project, 40_000m, 10, 20, Recurrence.None),
            new QuoteLineRequest(productId, "Bakım paketi", 1, ProductUnit.Month, 2_500m, null, 20, Recurrence.Monthly)))).ReadAsync<QuoteResponse>();
        var second = await (await owner.Http.PostJsonAsync("/api/v1/sales/quotes", NewQuote(clientId, null, Line()))).ReadAsync<QuoteResponse>();

        var year = first.IssueDate.Year;
        Assert.Equal(($"TKL-{year}-0001", $"TKL-{year}-0002"), (first.Number, second.Number));
        Assert.Equal((38_500m, 7_700m, 46_200m), (first.NetTotal, first.VatTotal, first.GrandTotal));
        Assert.Equal(2_500m, first.RecurringMonthlyNet); // recurring lines are priced per period
        Assert.Equal(first.IssueDate.AddDays(30), first.ValidUntil);
        Assert.Equal("Kurumsal site", first.OpportunityTitle);

        var sent = await (await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{first.Id}/send", new SendQuoteRequest(true, null, "Merhaba,\nteklifimiz ektedir.")))
            .ReadAsync<SendQuoteResponse>();
        Assert.True(sent.EmailSent);
        var mail = Assert.Single(_mail.Sent);
        Assert.Equal("ayse@ornek.test", Assert.Single(mail.To));
        Assert.Contains($"TKL-{year}-0001", mail.Subject, StringComparison.Ordinal);
        Assert.Contains("46.200,00 TRY", mail.HtmlBody, StringComparison.Ordinal);

        var afterSend = await (await owner.Http.GetPathAsync($"/api/v1/crm/opportunities/{opportunityId}")).ReadAsync<OpportunityResponse>();
        Assert.Equal((OpportunityStage.Proposal, 38_500m), (afterSend.Stage, afterSend.Amount));

        using var editSent = await owner.Http.PutJsonAsync($"/api/v1/sales/quotes/{first.Id}", NewQuote(clientId, opportunityId, Line()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, editSent.StatusCode);

        var accepted = await (await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{first.Id}/accept", new DecisionRequest("Telefonla onaylandı"))).ReadAsync<QuoteResponse>();
        var won = await (await owner.Http.GetPathAsync($"/api/v1/crm/opportunities/{opportunityId}")).ReadAsync<OpportunityResponse>();
        var history = await (await owner.Http.GetPathAsync($"/api/v1/crm/activities?opportunityId={opportunityId}")).ReadAsync<PagedResult<ActivityResponse>>();
        var summary = await (await owner.Http.GetPathAsync("/api/v1/sales/summary")).ReadAsync<SalesSummaryResponse>();
        using var deleteAccepted = await owner.Http.DeletePathAsync($"/api/v1/sales/quotes/{first.Id}");
        using var deleteProduct = await owner.Http.DeletePathAsync($"/api/v1/sales/products/{productId}");
        using var deleteClient = await owner.Http.DeletePathAsync($"/api/v1/clients/{clientId}");

        Assert.Equal(QuoteStatus.Accepted, accepted.Status);
        Assert.Equal((OpportunityStage.Won, 38_500m), (won.Stage, won.Amount));
        Assert.Contains(history.Items, a => a.Subject.StartsWith("Teklif kabul edildi", StringComparison.Ordinal));
        Assert.Equal((1, 1), (summary.Drafts, summary.AcceptedThisMonth));
        Assert.Equal(new CurrencyAmount("TRY", 38_500m), Assert.Single(summary.AcceptedNetThisMonth));
        Assert.Equal(HttpStatusCode.Conflict, deleteAccepted.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, deleteProduct.StatusCode); // used in a quote → deactivate instead
        Assert.Equal(HttpStatusCode.Conflict, deleteClient.StatusCode);
    }

    [Fact]
    public async Task Revisions_keep_the_number_supersede_the_old_one_and_deleting_the_draft_restores_it()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await NewClientAsync(owner.Http);
        var quote = await (await owner.Http.PostJsonAsync("/api/v1/sales/quotes", NewQuote(clientId, null, Line()))).ReadAsync<QuoteResponse>();

        using var reviseDraft = await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{quote.Id}/revise", new { });
        (await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{quote.Id}/send", new SendQuoteRequest(false, null, null))).EnsureSuccessStatusCode();
        using var rejectWithoutReason = await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{quote.Id}/reject", new QuoteRejectRequest(""));
        (await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{quote.Id}/reject", new QuoteRejectRequest("Bütçe aşıldı"))).EnsureSuccessStatusCode();

        var revision = await (await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{quote.Id}/revise", new { })).ReadAsync<QuoteResponse>();
        var list = await (await owner.Http.GetPathAsync($"/api/v1/sales/quotes?clientId={clientId}")).ReadAsync<PagedResult<QuoteListItem>>();
        var revised = await (await owner.Http.PutJsonAsync($"/api/v1/sales/quotes/{revision.Id}", NewQuote(clientId, null, Line(), Line()) with { DiscountPercent = 50 }))
            .ReadAsync<QuoteResponse>();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, reviseDraft.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, rejectWithoutReason.StatusCode);
        Assert.Equal((quote.Number, 1, quote.Number + "-R1"), (revision.Number, revision.Revision, revision.DisplayNumber));
        Assert.Equal([QuoteStatus.Superseded, QuoteStatus.Draft], revision.Revisions.Select(r => r.Status));
        Assert.Equal(revision.Id, Assert.Single(list.Items).Id); // superseded revisions are hidden by default
        Assert.Equal((2, 1_000m), (revised.Lines.Count, revised.NetTotal));
        Assert.Empty(_mail.Sent); // "send" without e-mail only marks it

        (await owner.Http.DeletePathAsync($"/api/v1/sales/quotes/{revision.Id}")).EnsureSuccessStatusCode();
        var original = await (await owner.Http.GetPathAsync($"/api/v1/sales/quotes/{quote.Id}")).ReadAsync<QuoteResponse>();
        Assert.Equal(QuoteStatus.Rejected, original.Status);
    }

    [Fact]
    public async Task Settings_change_prefix_validity_and_default_terms()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);
        using var byMember = await member.Http.PutJsonAsync("/api/v1/sales/settings", new SalesSettingsRequest("OFR", 15, null));
        (await owner.Http.PutJsonAsync("/api/v1/sales/settings", new SalesSettingsRequest("ofr", 15, "Ödeme: %50 peşin."))).EnsureSuccessStatusCode();
        var clientId = await NewClientAsync(owner.Http);

        var quote = await (await member.Http.PostJsonAsync("/api/v1/sales/quotes", NewQuote(clientId, null, Line()))).ReadAsync<QuoteResponse>();

        Assert.Equal(HttpStatusCode.Forbidden, byMember.StatusCode);
        Assert.StartsWith($"OFR-{quote.IssueDate.Year}-", quote.Number, StringComparison.Ordinal);
        Assert.Equal(quote.IssueDate.AddDays(15), quote.ValidUntil);
        Assert.Equal("Ödeme: %50 peşin.", quote.Terms);
    }

    [Fact]
    public async Task Concurrent_quotes_get_unique_numbers()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await NewClientAsync(owner.Http);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => owner.Http.PostJsonAsync("/api/v1/sales/quotes", NewQuote(clientId, null, Line()))));
        var numbers = new List<string>();
        foreach (var response in responses)
        {
            numbers.Add((await response.ReadAsync<QuoteResponse>()).Number);
            response.Dispose();
        }

        Assert.Equal(6, numbers.Distinct().Count());
    }

    [Fact]
    public async Task Another_agency_cannot_see_or_link_foreign_quotes_clients_opportunities_or_products()
    {
        using var agencyA = await _factory.CreateAgencyUserClientAsync();
        using var agencyB = await _factory.CreateAgencyUserClientAsync();
        using var viewerB = await _factory.CreateAgencyUserClientAsync(AgencyRole.Viewer, agencyB.User.AgencyId);
        var clientA = await NewClientAsync(agencyA.Http);
        var opportunityA = await agencyA.Http.CreateAndReadIdAsync("/api/v1/crm/opportunities", new OpportunityRequest(clientA, "A", 1m, null, null, null, null, null));
        var productA = await agencyA.Http.CreateAndReadIdAsync("/api/v1/sales/products", new ProductRequest("A ürünü", null, null, ProductUnit.Piece, 1m, null, 20, Recurrence.None, true));
        var quoteA = await agencyA.Http.CreateAndReadIdAsync("/api/v1/sales/quotes", NewQuote(clientA, opportunityA, Line()));
        var clientB = await NewClientAsync(agencyB.Http);

        using var get = await agencyB.Http.GetPathAsync($"/api/v1/sales/quotes/{quoteA}");
        using var send = await agencyB.Http.PostJsonAsync($"/api/v1/sales/quotes/{quoteA}/send", new SendQuoteRequest(false, null, null));
        using var onForeignClient = await agencyB.Http.PostJsonAsync("/api/v1/sales/quotes", NewQuote(clientA, null, Line()));
        using var foreignOpportunity = await agencyB.Http.PostJsonAsync("/api/v1/sales/quotes", NewQuote(clientB, opportunityA, Line()));
        using var foreignProduct = await agencyB.Http.PostJsonAsync("/api/v1/sales/quotes",
            NewQuote(clientB, null, Line() with { ProductId = productA }));
        using var viewerCreate = await viewerB.Http.PostJsonAsync("/api/v1/sales/quotes", NewQuote(clientB, null, Line()));
        var productsOfB = await (await agencyB.Http.GetPathAsync("/api/v1/sales/products?includeInactive=true")).ReadAsync<PagedResult<ProductResponse>>();
        var quoteOfB = await (await agencyB.Http.PostJsonAsync("/api/v1/sales/quotes", NewQuote(clientB, null, Line()))).ReadAsync<QuoteResponse>();

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, send.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, onForeignClient.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignOpportunity.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, foreignProduct.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, viewerCreate.StatusCode);
        Assert.Empty(productsOfB.Items);
        Assert.EndsWith("-0001", quoteOfB.Number, StringComparison.Ordinal); // numbering is per agency
    }

    [Fact]
    public async Task Opportunity_of_another_client_is_rejected_and_emails_need_a_recipient()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientA = await NewClientAsync(owner.Http);
        var clientB = await NewClientAsync(owner.Http);
        var opportunityOfB = await owner.Http.CreateAndReadIdAsync("/api/v1/crm/opportunities", new OpportunityRequest(clientB, "B", 1m, null, null, null, null, null));

        using var mismatch = await owner.Http.PostJsonAsync("/api/v1/sales/quotes", NewQuote(clientA, opportunityOfB, Line()));
        var noRecipient = await (await owner.Http.PostJsonAsync("/api/v1/sales/quotes", NewQuote(clientA, null, Line()) with { RecipientEmail = null }))
            .ReadAsync<QuoteResponse>();
        using var sendWithoutAddress = await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{noRecipient.Id}/send", new SendQuoteRequest(true, null, null));
        using var badAddress = await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{noRecipient.Id}/send", new SendQuoteRequest(true, "x@", null));
        using var emptyQuote = await owner.Http.PostJsonAsync("/api/v1/sales/quotes", NewQuote(clientA, null) with { Title = "Boş" });
        var empty = await emptyQuote.ReadAsync<QuoteResponse>();
        using var sendEmpty = await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{empty.Id}/send", new SendQuoteRequest(false, null, null));
        using var badVat = await owner.Http.PostJsonAsync("/api/v1/sales/quotes", NewQuote(clientA, null, Line() with { VatRate = 18 }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatch.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, sendWithoutAddress.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badAddress.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, sendEmpty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badVat.StatusCode);
        Assert.Empty(_mail.Sent);
    }

    private static QuoteLineRequest Line() => new(null, "Danışmanlık", 1, ProductUnit.Hour, 1_000m, null, 20, Recurrence.None);

    private static QuoteRequest NewQuote(Guid clientId, Guid? opportunityId, params QuoteLineRequest[] lines) =>
        new(clientId, opportunityId, "Web projesi", "Ayşe Yılmaz", "ayse@ornek.test", null, null, null, null, "Teslim 6 hafta.", null, lines);

    private static Task<Guid> NewClientAsync(HttpClient http) =>
        http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Müşteri " + Guid.NewGuid().ToString("N")[..6] });
}
