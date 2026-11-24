using System.Net;
using AgencyHub.Api.IntegrationTests.Auth;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Modules.Crm.Application;
using AgencyHub.Modules.Finance.Application;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Sales.Application;
using AgencyHub.Modules.Sales.Domain;
using AgencyHub.SharedKernel.Pagination;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgencyHub.Api.IntegrationTests.Finance;

/// <summary>F4: subscriptions, payment reminders, team digest and CRM follow-ups (the daily run is triggered through the API).</summary>
public sealed class AutomationApiTests : IDisposable
{
    private readonly CapturingEmailSender _mail = new();
    private readonly ApiFactory _factory;

    public AutomationApiTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(database.ConnectionString, configureTestServices: services => services.Replace(ServiceDescriptor.Singleton<IEmailSender>(_mail)));
    }

    public void Dispose() => _factory.Dispose();

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));

    [Fact]
    public async Task A_monthly_subscription_bills_each_period_once_as_a_draft()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var viewer = await _factory.CreateAgencyUserClientAsync(AgencyRole.Viewer, owner.User.AgencyId);
        var clientId = await NewClientAsync(owner.Http);
        var subscription = await (await owner.Http.PostJsonAsync("/api/v1/finance/subscriptions", Monthly(clientId, Today, autoIssue: false))).ReadAsync<SubscriptionResponse>();
        Assert.Equal((2_500m, 3_000m, (DateOnly?)Today), (subscription.NetPerPeriod, subscription.GrossPerPeriod, subscription.NextInvoiceDate));

        var invoice = await (await owner.Http.PostJsonAsync($"/api/v1/finance/subscriptions/{subscription.Id}/invoice-now", new { })).ReadAsync<InvoiceResponse>();
        using var again = await owner.Http.PostJsonAsync($"/api/v1/finance/subscriptions/{subscription.Id}/invoice-now", new { });
        var after = await (await owner.Http.GetPathAsync($"/api/v1/finance/subscriptions/{subscription.Id}")).ReadAsync<SubscriptionResponse>();
        using var delete = await owner.Http.DeletePathAsync($"/api/v1/finance/subscriptions/{subscription.Id}");
        using var viewerList = await viewer.Http.GetPathAsync("/api/v1/finance/subscriptions");

        Assert.Equal((InvoiceStatus.Draft, subscription.Id, (DateOnly?)Today), (invoice.Status, invoice.SubscriptionId, invoice.PeriodStart));
        Assert.Equal(Today.AddMonths(1).AddDays(-1), invoice.PeriodEnd);
        Assert.Contains("Abonelik: Web sitesi bakımı", invoice.Notes, StringComparison.Ordinal);
        Assert.Equal(3_000m, invoice.GrandTotal);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode); // the next period has not started
        Assert.Equal(Today.AddMonths(1), after.NextInvoiceDate);
        Assert.Equal(invoice.Id, Assert.Single(after.Invoices).Id);
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, viewerList.StatusCode);
    }

    [Fact]
    public async Task The_daily_run_catches_up_missed_periods_issues_them_and_is_idempotent()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await NewClientAsync(owner.Http);
        (await owner.Http.PutJsonAsync($"/api/v1/finance/clients/{clientId}/billing", new BillingRequest("Abone Ltd.", "1234567890", "Kadıköy", null, "İstanbul", null))).EnsureSuccessStatusCode();
        var subscription = await (await owner.Http.PostJsonAsync("/api/v1/finance/subscriptions", Monthly(clientId, Today.AddMonths(-2), autoIssue: true))).ReadAsync<SubscriptionResponse>();

        var first = await (await owner.Http.PostJsonAsync("/api/v1/finance/automation/run", new { })).ReadAsync<AutomationStatusResponse>();
        var second = await (await owner.Http.PostJsonAsync("/api/v1/finance/automation/run", new { })).ReadAsync<AutomationStatusResponse>();
        var invoices = await (await owner.Http.GetPathAsync($"/api/v1/finance/invoices?clientId={clientId}")).ReadAsync<PagedResult<InvoiceListItem>>();
        var after = await (await owner.Http.GetPathAsync($"/api/v1/finance/subscriptions/{subscription.Id}")).ReadAsync<SubscriptionResponse>();

        Assert.Contains("3 issued", first.LastSummary, StringComparison.Ordinal);
        Assert.Contains("0 issued", second.LastSummary, StringComparison.Ordinal);
        Assert.Equal(Today, first.LastRunDate);
        Assert.Equal(3, invoices.TotalCount);
        Assert.All(invoices.Items, i => Assert.Equal(InvoiceStatus.Issued, i.Status));
        Assert.Equal(3, invoices.Items.Select(i => i.Number).Distinct().Count());
        Assert.Equal(Today.AddMonths(1), after.NextInvoiceDate);
    }

    [Fact]
    public async Task Accepted_quotes_start_one_subscription_per_billing_period()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await NewClientAsync(owner.Http);
        var quote = await (await owner.Http.PostJsonAsync("/api/v1/sales/quotes", new QuoteRequest(clientId, null, "Site + bakım", null, null, null, null, null, null, null, null,
        [
            new QuoteLineRequest(null, "Tasarım", 1, ProductUnit.Project, 10_000m, null, 20, Recurrence.None),
            new QuoteLineRequest(null, "Bakım", 1, ProductUnit.Month, 1_000m, null, 20, Recurrence.Monthly),
            new QuoteLineRequest(null, "Alan adı + hosting", 1, ProductUnit.Year, 3_000m, null, 20, Recurrence.Yearly),
        ]))).ReadAsync<QuoteResponse>();
        var start = new DateOnly(Today.Year, Today.Month, 1).AddMonths(1);

        using var notAccepted = await owner.Http.PostJsonAsync($"/api/v1/finance/subscriptions/from-quote/{quote.Id}", new SubscriptionFromQuoteRequest(start, false));
        (await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{quote.Id}/send", new SendQuoteRequest(false, null, null))).EnsureSuccessStatusCode();
        (await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{quote.Id}/accept", new DecisionRequest(null))).EnsureSuccessStatusCode();
        var created = await (await owner.Http.PostJsonAsync($"/api/v1/finance/subscriptions/from-quote/{quote.Id}", new SubscriptionFromQuoteRequest(start, false))).ReadAsync<List<SubscriptionResponse>>();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, notAccepted.StatusCode);
        Assert.Equal([BillingPeriod.Monthly, BillingPeriod.Yearly], created.Select(s => s.Period).Order());
        Assert.All(created, s => Assert.Equal((quote.Id, (DateOnly?)start, 1), (s.QuoteId!.Value, s.NextInvoiceDate, s.Lines.Count)));
        Assert.Equal(1_000m, created.Single(s => s.Period == BillingPeriod.Monthly).NetPerPeriod);
    }

    [Fact]
    public async Task Reminders_digest_and_crm_tasks_are_sent_once_and_respect_opt_outs()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        (await owner.Http.PutJsonAsync("/api/v1/finance/settings", new FinanceSettingsRequest("FTR", "IAD", "TAH", 15, RateKind.ForexSelling, "IBAN: TR00 0000", true, true)))
            .EnsureSuccessStatusCode();
        var late = await NewClientAsync(owner.Http);
        var optedOut = await NewClientAsync(owner.Http);
        var lateInvoice = await IssueAsync(owner.Http, late, "gec@musteri.test", Today.AddDays(-20), Today.AddDays(-8));
        await IssueAsync(owner.Http, optedOut, "istemiyor@musteri.test", Today.AddDays(-20), Today.AddDays(-8));
        (await owner.Http.PutJsonAsync($"/api/v1/finance/clients/{optedOut}/billing", new BillingRequest("İstemiyor Ltd.", null, null, null, null, "istemiyor@musteri.test", true)))
            .EnsureSuccessStatusCode();
        await IssueAsync(owner.Http, late, "gec@musteri.test", Today, Today.AddDays(30)); // not due yet: no reminder

        var quote = await (await owner.Http.PostJsonAsync("/api/v1/sales/quotes", new QuoteRequest(late, null, "Ek modül", null, null, null, Today, Today.AddDays(2), null, null, null,
            [new QuoteLineRequest(null, "Modül", 1, ProductUnit.Piece, 500m, null, 20, Recurrence.None)]))).ReadAsync<QuoteResponse>();
        (await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{quote.Id}/send", new SendQuoteRequest(false, null, null))).EnsureSuccessStatusCode();
        await owner.Http.PostJsonAsync("/api/v1/finance/subscriptions", Monthly(late, Today.AddMonths(2), autoIssue: false) with { EndDate = Today.AddMonths(2).AddDays(10) });
        var renewing = await (await owner.Http.PostJsonAsync("/api/v1/finance/subscriptions", Monthly(late, Today.AddMonths(-1), autoIssue: false) with { EndDate = Today.AddDays(20) }))
            .ReadAsync<SubscriptionResponse>();

        (await owner.Http.PostJsonAsync("/api/v1/finance/automation/run", new { })).EnsureSuccessStatusCode();
        var mailsAfterFirst = _mail.Sent.ToList();
        (await owner.Http.PostJsonAsync("/api/v1/finance/automation/run", new { })).EnsureSuccessStatusCode();
        var activities = await (await owner.Http.GetPathAsync($"/api/v1/crm/activities?clientId={late}&pageSize=50")).ReadAsync<PagedResult<ActivityResponse>>();
        var invoice = await (await owner.Http.GetPathAsync($"/api/v1/finance/invoices/{lateInvoice.Id}")).ReadAsync<InvoiceResponse>();

        var reminder = Assert.Single(mailsAfterFirst, m => m.To.Contains("gec@musteri.test"));
        Assert.Contains("gecikti", reminder.Subject, StringComparison.Ordinal);
        Assert.Contains("IBAN: TR00 0000", reminder.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain(mailsAfterFirst, m => m.To.Contains("istemiyor@musteri.test"));
        Assert.Contains(mailsAfterFirst, m => m.To.Contains(owner.User.Email) && m.Subject.Contains("vadesi geçmiş", StringComparison.Ordinal));
        Assert.Equal(ReminderStage.Overdue7, Assert.Single(invoice.Reminders!).Stage);
        Assert.Equal(mailsAfterFirst.Count + 1, _mail.Sent.Count); // second run: digest only, no second reminder

        Assert.Single(activities.Items, a => a.Subject.StartsWith($"Tahsilat araması: {lateInvoice.Number}", StringComparison.Ordinal));
        Assert.Single(activities.Items, a => a.Subject == $"Teklif süresi doluyor: {quote.DisplayNumber}");
        Assert.Single(activities.Items, a => a.Subject == "Abonelik yenileme: Web sitesi bakımı");
        Assert.NotEqual(Guid.Empty, renewing.Id);
    }

    [Fact]
    public async Task A_failing_mail_delivery_does_not_abort_the_daily_run()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        (await owner.Http.PutJsonAsync("/api/v1/finance/settings", new FinanceSettingsRequest("FTR", "IAD", "TAH", 15, RateKind.ForexSelling, null, true, true)))
            .EnsureSuccessStatusCode();
        var clientId = await NewClientAsync(owner.Http);
        var late = await IssueAsync(owner.Http, clientId, "gec@musteri.test", Today.AddDays(-20), Today.AddDays(-8));
        await owner.Http.PostJsonAsync("/api/v1/finance/subscriptions", Monthly(clientId, Today, autoIssue: false));
        _mail.FailWith = new UnauthorizedAccessException("Access to the path 'C:\\mail' is denied.");

        using var run = await owner.Http.PostJsonAsync("/api/v1/finance/automation/run", new { });
        _mail.FailWith = null;
        var status = await (await owner.Http.GetPathAsync("/api/v1/finance/automation")).ReadAsync<AutomationStatusResponse>();
        var activities = await (await owner.Http.GetPathAsync($"/api/v1/crm/activities?clientId={clientId}&pageSize=50")).ReadAsync<PagedResult<ActivityResponse>>();
        var invoice = await (await owner.Http.GetPathAsync($"/api/v1/finance/invoices/{late.Id}")).ReadAsync<InvoiceResponse>();

        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        Assert.Equal(Today, status.LastRunDate);
        Assert.Contains("1 drafts", status.LastSummary, StringComparison.Ordinal); // subscription billed despite the mail outage
        Assert.Contains("reminders: 0 sent, 1 failed; digest: no", status.LastSummary, StringComparison.Ordinal);
        Assert.Single(activities.Items, a => a.Subject.StartsWith($"Tahsilat araması: {late.Number}", StringComparison.Ordinal));
        Assert.Empty(invoice.Reminders ?? []); // not recorded as sent, so it is retried on the next run
        Assert.Empty(_mail.Sent);
    }

    [Fact]
    public async Task Paused_subscriptions_are_not_billed_and_resume_from_the_current_period()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await NewClientAsync(owner.Http);
        var subscription = await (await owner.Http.PostJsonAsync("/api/v1/finance/subscriptions", Monthly(clientId, Today.AddMonths(-3), autoIssue: false))).ReadAsync<SubscriptionResponse>();

        (await owner.Http.PostJsonAsync($"/api/v1/finance/subscriptions/{subscription.Id}/pause", new { })).EnsureSuccessStatusCode();
        using var whilePaused = await owner.Http.PostJsonAsync($"/api/v1/finance/subscriptions/{subscription.Id}/invoice-now", new { });
        var resumed = await (await owner.Http.PostJsonAsync($"/api/v1/finance/subscriptions/{subscription.Id}/resume", new { })).ReadAsync<SubscriptionResponse>();
        var ended = await (await owner.Http.PostJsonAsync($"/api/v1/finance/subscriptions/{subscription.Id}/end", new EndSubscriptionRequest(Today.AddDays(-1)))).ReadAsync<SubscriptionResponse>();
        using var badLines = await owner.Http.PostJsonAsync("/api/v1/finance/subscriptions", Monthly(clientId, Today, false) with { Lines = [] });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, whilePaused.StatusCode);
        Assert.Equal((SubscriptionStatus.Active, (DateOnly?)Today), (resumed.Status, resumed.NextInvoiceDate)); // three missed periods skipped
        Assert.Equal(SubscriptionStatus.Ended, ended.Status);
        Assert.Equal(HttpStatusCode.BadRequest, badLines.StatusCode);
    }

    private static SubscriptionRequest Monthly(Guid clientId, DateOnly start, bool autoIssue) =>
        new(clientId, "Web sitesi bakımı", BillingPeriod.Monthly, null, start, null, null, autoIssue, null,
            [new InvoiceLineRequest(null, "Aylık bakım", 1, InvoiceUnit.Month, 2_500m, null, 20)]);

    private static async Task<InvoiceResponse> IssueAsync(HttpClient http, Guid clientId, string email, DateOnly issueDate, DateOnly dueDate)
    {
        var id = await http.CreateAndReadIdAsync("/api/v1/finance/invoices",
            new InvoiceRequest(clientId, new BillingRequest("Müşteri Ltd.", null, null, null, null, email), null, null, issueDate, dueDate, null, null,
                [new InvoiceLineRequest(null, "Hizmet", 1, InvoiceUnit.Piece, 1_000m, null, 20)]));
        return await (await http.PostJsonAsync($"/api/v1/finance/invoices/{id}/issue", new { })).ReadAsync<InvoiceResponse>();
    }

    private static Task<Guid> NewClientAsync(HttpClient http) =>
        http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Müşteri " + Guid.NewGuid().ToString("N")[..6] });
}
