using System.Net;
using AgencyHub.Api.IntegrationTests.Auth;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Modules.Finance;
using AgencyHub.Modules.Finance.Application;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.Modules.Finance.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.SharedKernel.Pagination;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Api.IntegrationTests.Finance;

/// <summary>e-Fatura / e-Arşiv through the simulator. The Worker step is driven directly with <see cref="EDocumentSender"/>.</summary>
public sealed class EDocumentApiTests : IDisposable
{
    private const string Secret = "simulator-secret-value";
    private readonly ApiFactory _factory;

    public EDocumentApiTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(database.ConnectionString, configureTestServices: services => FinanceModule.AddEDocumentProcessing(services));
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Settings_keep_the_secret_write_only_and_admin_only()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);

        var initial = await (await owner.Http.GetPathAsync("/api/v1/finance/e-invoice/settings")).ReadAsync<EInvoiceSettingsResponse>();
        using var byMember = await member.Http.PutJsonAsync("/api/v1/finance/e-invoice/settings", Settings());
        using var saved = await owner.Http.PutJsonAsync("/api/v1/finance/e-invoice/settings", Settings());
        var body = await saved.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var keptSecret = await (await owner.Http.PutJsonAsync("/api/v1/finance/e-invoice/settings", Settings() with { Secret = null })).ReadAsync<EInvoiceSettingsResponse>();
        var cleared = await (await owner.Http.PutJsonAsync("/api/v1/finance/e-invoice/settings", Settings() with { Secret = null, ClearSecret = true })).ReadAsync<EInvoiceSettingsResponse>();
        using var samePrefix = await owner.Http.PutJsonAsync("/api/v1/finance/e-invoice/settings", Settings() with { EArchivePrefix = "eft" });
        using var badPrefix = await owner.Http.PutJsonAsync("/api/v1/finance/e-invoice/settings", Settings() with { EInvoicePrefix = "AB" });

        Assert.False(initial.HasSecret);
        Assert.NotEmpty(initial.Missing);
        Assert.Equal(HttpStatusCode.Forbidden, byMember.StatusCode);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.DoesNotContain(Secret, body, StringComparison.Ordinal);
        Assert.Contains("\"hasSecret\":true", body, StringComparison.Ordinal);
        Assert.True(keptSecret.HasSecret);
        Assert.Empty(keptSecret.Missing);
        Assert.False(cleared.HasSecret);
        Assert.Equal(HttpStatusCode.BadRequest, samePrefix.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badPrefix.StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            // The secret is stored encrypted, never as plain text.
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(owner.User.AgencyId);
            (await owner.Http.PutJsonAsync("/api/v1/finance/e-invoice/settings", Settings())).EnsureSuccessStatusCode();
            var stored = await scope.ServiceProvider.GetRequiredService<FinanceModuleDbContext>().EInvoiceSetup.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(stored.ProtectedSecret);
            Assert.DoesNotContain(Secret, stored.ProtectedSecret, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Registered_recipient_gets_an_e_invoice_that_is_delivered_and_blocks_internal_cancellation()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        (await owner.Http.PutJsonAsync("/api/v1/finance/e-invoice/settings", Settings())).EnsureSuccessStatusCode();
        var invoice = await IssueAsync(owner.Http, await NewClientAsync(owner.Http), "1234567890");

        var queued = await (await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{invoice.Id}/e-document", new { })).ReadAsync<EDocumentResponse>();
        using var twice = await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{invoice.Id}/e-document", new { });
        using var xmlBeforeSend = await owner.Http.GetPathAsync($"/api/v1/finance/invoices/{invoice.Id}/e-document/xml");
        Assert.Equal(EDocumentStatus.Queued, queued.Status);
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, xmlBeforeSend.StatusCode);

        await ProcessAsync(owner.User.AgencyId, queued.Id);
        var submitted = await GetAsync(owner.Http, invoice.Id);
        var year = invoice.IssueDate.Year;
        Assert.Equal((EDocumentStatus.Submitted, EDocumentType.EInvoice, "TEMELFATURA"), (submitted.Status, submitted.Type, submitted.ProfileId));
        Assert.Equal($"EFT{year}000000001", submitted.OfficialNumber);
        Assert.Equal("urn:mail:defaultpk@1234567890.test", submitted.ReceiverAlias);

        using var xml = await owner.Http.GetPathAsync($"/api/v1/finance/invoices/{invoice.Id}/e-document/xml");
        var ubl = await xml.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, xml.StatusCode);
        Assert.Contains(queued.Ettn.ToString().ToUpperInvariant(), ubl, StringComparison.Ordinal);
        Assert.Contains("<cbc:PayableAmount currencyID=\"TRY\">1200.00</cbc:PayableAmount>", ubl, StringComparison.Ordinal);

        await ProcessAsync(owner.User.AgencyId, queued.Id, dueNow: true); // status poll
        var delivered = await GetAsync(owner.Http, invoice.Id);
        using var cancelInvoice = await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{invoice.Id}/cancel", new ReasonRequest("Hatalı"));
        using var cancelEInvoice = await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{invoice.Id}/e-document/cancel", new { });
        var list = await (await owner.Http.GetPathAsync("/api/v1/finance/invoices")).ReadAsync<PagedResult<InvoiceListItem>>();

        Assert.Equal(EDocumentStatus.Delivered, delivered.Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, cancelInvoice.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, cancelEInvoice.StatusCode); // e-Fatura cancellations go through GİB
        Assert.Equal((EDocumentStatus.Delivered, $"EFT{year}000000001"), (list.Items.Single().EDocumentStatus, list.Items.Single().OfficialNumber));
    }

    [Fact]
    public async Task Unregistered_recipient_gets_e_arsiv_which_can_be_cancelled_before_the_invoice()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        (await owner.Http.PutJsonAsync("/api/v1/finance/e-invoice/settings", Settings() with { AutoSendOnIssue = true })).EnsureSuccessStatusCode();
        var invoice = await IssueAsync(owner.Http, await NewClientAsync(owner.Http), "12345678901"); // a person (TCKN), not registered

        var auto = await GetAsync(owner.Http, invoice.Id); // queued automatically on issue
        await ProcessAsync(owner.User.AgencyId, auto.Id);
        var submitted = await GetAsync(owner.Http, invoice.Id);
        Assert.Equal((EDocumentType.EArchive, "EARSIVFATURA"), (submitted.Type, submitted.ProfileId));
        Assert.StartsWith($"EAR{invoice.IssueDate.Year}", submitted.OfficialNumber, StringComparison.Ordinal);

        using var cancelInvoiceFirst = await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{invoice.Id}/cancel", new ReasonRequest("Yanlış"));
        var requested = await (await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{invoice.Id}/e-document/cancel", new { })).ReadAsync<EDocumentResponse>();
        await ProcessAsync(owner.User.AgencyId, auto.Id);
        var cancelled = await GetAsync(owner.Http, invoice.Id);
        using var cancelInvoice = await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{invoice.Id}/cancel", new ReasonRequest("Yanlış"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, cancelInvoiceFirst.StatusCode);
        Assert.NotNull(requested.CancelRequestedAtUtc);
        Assert.Equal(EDocumentStatus.Cancelled, cancelled.Status);
        Assert.Equal(HttpStatusCode.OK, cancelInvoice.StatusCode);
    }

    [Fact]
    public async Task Integrator_errors_retry_or_fail_and_a_failed_document_can_be_sent_again()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await NewClientAsync(owner.Http);

        (await owner.Http.PutJsonAsync("/api/v1/finance/e-invoice/settings", Settings() with { Username = "unavailable" })).EnsureSuccessStatusCode();
        var temporary = await IssueAsync(owner.Http, clientId, "1234567890");
        var tempDoc = await (await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{temporary.Id}/e-document", new { })).ReadAsync<EDocumentResponse>();
        await ProcessAsync(owner.User.AgencyId, tempDoc.Id);
        var retrying = await GetAsync(owner.Http, temporary.Id);

        (await owner.Http.PutJsonAsync("/api/v1/finance/e-invoice/settings", Settings() with { Username = "invalid" })).EnsureSuccessStatusCode();
        var permanent = await IssueAsync(owner.Http, clientId, "1234567890");
        var permDoc = await (await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{permanent.Id}/e-document", new { })).ReadAsync<EDocumentResponse>();
        await ProcessAsync(owner.User.AgencyId, permDoc.Id);
        var failed = await GetAsync(owner.Http, permanent.Id);

        (await owner.Http.PutJsonAsync("/api/v1/finance/e-invoice/settings", Settings())).EnsureSuccessStatusCode();
        var requeued = await (await owner.Http.PostJsonAsync($"/api/v1/finance/invoices/{permanent.Id}/e-document", new { })).ReadAsync<EDocumentResponse>();
        await ProcessAsync(owner.User.AgencyId, permDoc.Id);
        var sent = await GetAsync(owner.Http, permanent.Id);

        Assert.Equal((EDocumentStatus.Queued, 1), (retrying.Status, retrying.Attempts));
        Assert.True(retrying.NextAttemptAtUtc > DateTimeOffset.UtcNow);
        Assert.Contains("unavailable", retrying.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(EDocumentStatus.Failed, failed.Status);
        Assert.Contains("credentials", failed.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((EDocumentStatus.Queued, permDoc.Ettn), (requeued.Status, requeued.Ettn));
        Assert.Equal(EDocumentStatus.Submitted, sent.Status);
    }

    [Fact]
    public async Task Sending_needs_complete_settings_an_issued_invoice_and_the_same_agency()
    {
        using var agencyA = await _factory.CreateAgencyUserClientAsync();
        using var agencyB = await _factory.CreateAgencyUserClientAsync();
        using var viewerA = await _factory.CreateAgencyUserClientAsync(AgencyRole.Viewer, agencyA.User.AgencyId);
        var clientA = await NewClientAsync(agencyA.Http);
        var issued = await IssueAsync(agencyA.Http, clientA, "1234567890");
        var draftId = await agencyA.Http.CreateAndReadIdAsync("/api/v1/finance/invoices", Invoice(clientA, "1234567890"));

        using var notConfigured = await agencyA.Http.PostJsonAsync($"/api/v1/finance/invoices/{issued.Id}/e-document", new { });
        (await agencyA.Http.PutJsonAsync("/api/v1/finance/e-invoice/settings", Settings())).EnsureSuccessStatusCode();
        using var draft = await agencyA.Http.PostJsonAsync($"/api/v1/finance/invoices/{draftId}/e-document", new { });
        (await agencyA.Http.PostJsonAsync($"/api/v1/finance/invoices/{issued.Id}/e-document", new { })).EnsureSuccessStatusCode();
        using var foreignGet = await agencyB.Http.GetPathAsync($"/api/v1/finance/invoices/{issued.Id}/e-document");
        using var foreignQueue = await agencyB.Http.PostJsonAsync($"/api/v1/finance/invoices/{issued.Id}/e-document", new { });
        using var foreignXml = await agencyB.Http.GetPathAsync($"/api/v1/finance/invoices/{issued.Id}/e-document/xml");
        using var viewer = await viewerA.Http.GetPathAsync("/api/v1/finance/e-documents");
        var listOfB = await (await agencyB.Http.GetPathAsync("/api/v1/finance/e-documents")).ReadAsync<List<EDocumentResponse>>();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, notConfigured.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, draft.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignGet.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignQueue.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignXml.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        Assert.Empty(listOfB);
    }

    private static EInvoiceSettingsRequest Settings() => new(
        EInvoiceProviderKind.Simulator, true, "demo-user", Secret, false, "urn:mail:defaultgb@ajans.test",
        "Örnek Ajans Ltd. Şti.", "9876543210", "Beşiktaş", "Barbaros Bulvarı 1", "Beşiktaş", "İstanbul", "fatura@ajans.test", null,
        "EFT", "EAR", EInvoiceProfile.Basic, false);

    private static InvoiceRequest Invoice(Guid clientId, string taxNumber) =>
        new(clientId, new BillingRequest("Alıcı Ltd. Şti.", taxNumber, "Kadıköy", "Moda Cad. 1", "İstanbul", "alici@ornek.test"), null, null, null, null, null, null,
            [new InvoiceLineRequest(null, "Danışmanlık", 1, InvoiceUnit.Hour, 1_000m, null, 20)]);

    private static async Task<InvoiceResponse> IssueAsync(HttpClient http, Guid clientId, string taxNumber)
    {
        var id = await http.CreateAndReadIdAsync("/api/v1/finance/invoices", Invoice(clientId, taxNumber));
        return await (await http.PostJsonAsync($"/api/v1/finance/invoices/{id}/issue", new { })).ReadAsync<InvoiceResponse>();
    }

    private static async Task<EDocumentResponse> GetAsync(HttpClient http, Guid invoiceId) =>
        await (await http.GetPathAsync($"/api/v1/finance/invoices/{invoiceId}/e-document")).ReadAsync<EDocumentResponse>();

    /// <summary>Runs the Worker step for one document in its tenant scope (optionally making a future poll due now).</summary>
    private async Task ProcessAsync(Guid agencyId, Guid documentId, bool dueNow = false)
    {
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        if (dueNow)
        {
            await scope.ServiceProvider.GetRequiredService<FinanceModuleDbContext>().EDocuments.Where(d => d.Id == documentId)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.NextAttemptAtUtc, DateTimeOffset.UtcNow.AddSeconds(-1)), TestContext.Current.CancellationToken);
        }

        await scope.ServiceProvider.GetRequiredService<EDocumentSender>().ProcessAsync(documentId, TestContext.Current.CancellationToken);
    }

    private static Task<Guid> NewClientAsync(HttpClient http) =>
        http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Müşteri " + Guid.NewGuid().ToString("N")[..6] });
}
