using System.Net;
using System.Net.Http.Json;
using System.Text;
using AgencyHub.Api.IntegrationTests.Auth;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Modules.Automation;
using AgencyHub.Modules.Automation.Application;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Automation.Domain;
using AgencyHub.Modules.Automation.Infrastructure;
using AgencyHub.Modules.Finance.Application;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Work.Application;
using AgencyHub.SharedKernel.Pagination;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace AgencyHub.Api.IntegrationTests.Automation;

/// <summary>
/// Akış Stüdyosu phase 2 (ADR-045) end to end: waits with live data, Yes/No branches, approvals and the inbound
/// webhook trigger, against real modules and SQL Server. Time is moved by pulling ResumeAtUtc into the past.
/// </summary>
public sealed class FlowControlApiTests : IDisposable
{
    private const string Base = "/api/v1/automation/workflows";

    private readonly CapturingEmailSender _mail = new();
    private readonly ApiFactory _factory;

    public FlowControlApiTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(
            database.ConnectionString,
            configureTestServices: services =>
            {
                services.Replace(ServiceDescriptor.Singleton<IEmailSender>(_mail));
                var before = services.Where(d => d.ServiceType == typeof(IHostedService)).ToList();
                services.AddAutomationEngine();
                foreach (var added in services.Where(d => d.ServiceType == typeof(IHostedService) && !before.Contains(d)).ToList())
                {
                    services.Remove(added); // the test drives the engine itself
                }
            });
    }

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Unpaid_invoice_flow_waits_then_branches_on_the_live_payment_state()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;
        var workflow = await CreateAndPublishAsync(owner.Http, "Ödeme takibi", new WorkflowDefinition(
            new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.InvoiceIssued, null),
            null,
            [
                Wait("3", "Days"),
                Branch(
                    new ConditionGroup(ConditionMatch.All, [new ConditionRule("paymentStatus", ConditionOperator.NotEquals, InvoicePaymentStatus.Paid)]),
                    then: [Email("Ödenmedi: {{invoiceNumber}}", "Kalan {{openAmount}} {{currency}} ({{paymentStatus}})")],
                    @else: [Email("Ödendi: {{invoiceNumber}}", "Teşekkürler")]),
            ]));

        var clientId = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Akış Müşterisi" });
        var accountId = await owner.Http.CreateAndReadIdAsync("/api/v1/finance/accounts", new AccountRequest("Banka", AccountType.Bank, null, "TR33 0006 1005 1978 6457 8413 26", 0, true));
        var unpaid = await IssueInvoiceAsync(owner.Http, clientId);
        var paid = await IssueInvoiceAsync(owner.Http, clientId);
        await RunEngineAsync(agencyId);

        var waiting = (await RunsAsync(owner.Http, workflow.Id)).Items;
        Assert.Equal(2, waiting.Count);
        Assert.All(waiting, r => Assert.Equal(RunStatus.Waiting, r.Status));
        Assert.All(waiting, r => Assert.Equal(StepStatus.Waiting, Assert.Single(r.Steps).Status));
        Assert.All(waiting, r => Assert.True(r.ResumeAtUtc > DateTimeOffset.UtcNow.AddDays(2.9)));

        // Nothing happens before the wait is over.
        await RunEngineAsync(agencyId);
        Assert.DoesNotContain(_mail.Sent, m => m.Subject.StartsWith("Ödend", StringComparison.Ordinal));

        // One invoice is paid during the wait; then three days "pass".
        (await owner.Http.PostJsonAsync("/api/v1/finance/payments",
            new PaymentRequest(PaymentKind.ClientCollection, accountId, null, clientId, null, null, paid.GrandTotal, null, null, [new AllocationRequest(paid.Id, paid.GrandTotal)])))
            .EnsureSuccessStatusCode();
        await MoveResumeIntoThePastAsync(agencyId, workflow.Id);
        await RunEngineAsync(agencyId);

        var runs = (await RunsAsync(owner.Http, workflow.Id)).Items;
        var unpaidMail = Assert.Single(_mail.Sent, m => m.Subject == $"Ödenmedi: {unpaid.Number}");
        Assert.Single(_mail.Sent, m => m.Subject == $"Ödendi: {paid.Number}");
        Assert.All(runs, r => Assert.Equal(RunStatus.Succeeded, r.Status));
        var unpaidRun = runs.Single(r => r.Data.Any(d => d.Value == unpaid.Number));
        Assert.Equal(["1", "2", "2 › Evet 1"], unpaidRun.Steps.Select(s => s.Path));
        Assert.Equal("Bekleme tamamlandı.", unpaidRun.Steps[0].Message);
        Assert.Contains("Evet", unpaidRun.Steps[1].Message, StringComparison.Ordinal);
        Assert.Contains("(Ödenmedi)", unpaidMail.TextBody, StringComparison.Ordinal);
        Assert.Equal(["1", "2", "2 › Hayır 1"], runs.Single(r => r != unpaidRun).Steps.Select(s => s.Path));
    }

    [Fact]
    public async Task A_run_paused_while_the_workflow_is_switched_off_stops()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;
        var workflow = await CreateAndPublishAsync(owner.Http, "Bekle ve görev aç", new WorkflowDefinition(Manual(), null, [Wait("1", "Hours"), Task("Bekledikten sonra")]));

        (await owner.Http.PostJsonAsync($"{Base}/{workflow.Id}/run", new { })).EnsureSuccessStatusCode();
        await RunEngineAsync(agencyId);
        (await owner.Http.PostJsonAsync($"{Base}/{workflow.Id}/disable", new { })).EnsureSuccessStatusCode();
        await MoveResumeIntoThePastAsync(agencyId, workflow.Id);
        await RunEngineAsync(agencyId);

        var run = Assert.Single((await RunsAsync(owner.Http, workflow.Id)).Items);
        var tasks = await (await owner.Http.GetPathAsync("/api/v1/tasks?search=Bekledikten")).ReadAsync<PagedResult<WorkItemResponse>>();
        Assert.Equal((RunStatus.Stopped, "Akış kapatıldığı için durduruldu."), (run.Status, run.Message));
        Assert.Equal(StepStatus.Skipped, Assert.Single(run.Steps).Status);
        Assert.Empty(tasks.Items);
    }

    [Fact]
    public async Task Later_steps_can_use_the_results_of_earlier_steps_even_after_a_wait()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;
        var workflow = await CreateAndPublishAsync(owner.Http, "Sonuç kullanan akış", new WorkflowDefinition(Manual(), null,
        [
            Task("Ana görev"),
            Wait("1", "Hours"),
            Task("Devam: {{createdTaskTitle}}"),
            Email("Alıcı sayısı: {{emailRecipientCount}}", "Görev: {{createdTaskTitle}}"),
            Email("Sonuç: {{emailRecipientCount}}", "Önceki e-posta {{emailRecipientCount}} alıcıya gitti."),
        ]));

        (await owner.Http.PostJsonAsync($"{Base}/{workflow.Id}/run", new { })).EnsureSuccessStatusCode();
        await RunEngineAsync(agencyId);
        await MoveResumeIntoThePastAsync(agencyId, workflow.Id);
        await RunEngineAsync(agencyId);

        var run = Assert.Single((await RunsAsync(owner.Http, workflow.Id)).Items);
        var tasks = await (await owner.Http.GetPathAsync("/api/v1/tasks?search=Devam")).ReadAsync<PagedResult<WorkItemResponse>>();
        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal("Devam: Ana görev", Assert.Single(tasks.Items).Title);
        // Before any e-mail was sent the count is still empty; afterwards it is available.
        var first = Assert.Single(_mail.Sent, m => m.Subject == "Alıcı sayısı:");
        Assert.Contains("Görev: Devam: Ana görev", first.TextBody, StringComparison.Ordinal); // the latest task step wins
        var second = Assert.Single(_mail.Sent, m => m.Subject == "Sonuç: 1");
        Assert.Contains("1 alıcıya gitti", second.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lead_flow_waits_then_acts_on_the_live_lead_status()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;
        var workflow = await CreateAndPublishAsync(owner.Http, "Aday takibi", new WorkflowDefinition(
            new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.LeadCreated, null),
            null,
            [
                Wait("2", "Days"),
                Branch(
                    new ConditionGroup(ConditionMatch.All, [new ConditionRule("leadStatus", ConditionOperator.Equals, "New")]),
                    then: [Email("Hâlâ yeni: {{leadName}}", "Durum: {{leadStatus}}, değer: {{estimatedValue}}")],
                    @else: [Email("İlgilenildi: {{leadName}}", "Durum: {{leadStatus}}, değer: {{estimatedValue}}")]),
            ]));

        var ignored = await owner.Http.CreateAndReadIdAsync("/api/v1/crm/leads", new { name = "İlgisiz Aday", source = "Website", status = "New", estimatedValue = 1000 });
        var handled = await owner.Http.CreateAndReadIdAsync("/api/v1/crm/leads", new { name = "İlgili Aday", source = "Website", status = "New", estimatedValue = 1000 });
        await RunEngineAsync(agencyId);
        Assert.All((await RunsAsync(owner.Http, workflow.Id)).Items, r => Assert.Equal(RunStatus.Waiting, r.Status));

        // During the wait one lead is contacted and its value changes; then two days "pass".
        (await owner.Http.PutJsonAsync($"/api/v1/crm/leads/{handled}", new { name = "İlgili Aday", source = "Website", status = "Contacted", estimatedValue = 2500 }))
            .EnsureSuccessStatusCode();
        await MoveResumeIntoThePastAsync(agencyId, workflow.Id);
        await RunEngineAsync(agencyId);

        Assert.All((await RunsAsync(owner.Http, workflow.Id)).Items, r => Assert.Equal(RunStatus.Succeeded, r.Status));
        var stillNew = Assert.Single(_mail.Sent, m => m.Subject == "Hâlâ yeni: İlgisiz Aday");
        var contacted = Assert.Single(_mail.Sent, m => m.Subject == "İlgilenildi: İlgili Aday");
        Assert.Contains("Durum: Yeni, değer: 1.000", stillNew.TextBody, StringComparison.Ordinal); // choices and numbers read like in the UI
        Assert.Contains("Durum: İletişime geçildi, değer: 2.500", contacted.TextBody, StringComparison.Ordinal);
        Assert.NotEqual(ignored, handled);
    }

    [Fact]
    public async Task Task_flow_waits_then_reads_the_live_task_state()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;
        var workflow = await CreateAndPublishAsync(owner.Http, "Görev takibi", new WorkflowDefinition(
            new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.TaskCompleted, null), null,
            [Wait("1", "Days"), Email("Görev: {{taskTitle}}", "Durum: {{taskStatus}} · Öncelik: {{priority}}")]));

        var id = await owner.Http.CreateAndReadIdAsync("/api/v1/tasks", TaskBody("Sunucu taşıma", "Low", "Todo"));
        (await owner.Http.PutJsonAsync($"/api/v1/tasks/{id}", TaskBody("Sunucu taşıma", "Low", "Done"))).EnsureSuccessStatusCode();
        await RunEngineAsync(agencyId);
        Assert.Equal(RunStatus.Waiting, Assert.Single((await RunsAsync(owner.Http, workflow.Id)).Items).Status);

        // During the wait the task is reopened, renamed and made urgent.
        (await owner.Http.PutJsonAsync($"/api/v1/tasks/{id}", TaskBody("Sunucu taşıma (tekrar)", "Urgent", "InProgress"))).EnsureSuccessStatusCode();
        await MoveResumeIntoThePastAsync(agencyId, workflow.Id);
        await RunEngineAsync(agencyId);

        var mail = Assert.Single(_mail.Sent, m => m.Subject == "Görev: Sunucu taşıma (tekrar)");
        Assert.Contains("Durum: Devam ediyor · Öncelik: Acil", mail.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Approval_pauses_the_run_until_the_selected_member_decides()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;
        using var approver = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, agencyId);
        using var other = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, agencyId);
        using var outsider = await _factory.CreateAgencyUserClientAsync();
        var viewer = await _factory.CreateUserAsync(agencyId, AgencyRole.Viewer);

        // Viewers cannot be approvers.
        using var viewerRejected = await owner.Http.PostJsonAsync(Base, new WorkflowRequest("İzleyici onayı", null,
            new WorkflowDefinition(Manual(), null, [Approval(viewer.UserId), Task("x")])));
        Assert.Equal(HttpStatusCode.BadRequest, viewerRejected.StatusCode);

        var workflow = await CreateAndPublishAsync(owner.Http, "Onaylı görev", new WorkflowDefinition(Manual(), null,
            [Approval(approver.User.UserId), Task("Onaylandı: {{approvedBy}} – {{approvalComment}}")]));

        // 1) Approved.
        (await owner.Http.PostJsonAsync($"{Base}/{workflow.Id}/run", new { })).EnsureSuccessStatusCode();
        await RunEngineAsync(agencyId);
        var paused = Assert.Single((await RunsAsync(owner.Http, workflow.Id)).Items);
        var requestMail = Assert.Single(_mail.Sent, m => m.Subject.Contains("Onay bekleniyor", StringComparison.Ordinal));

        var ownerView = Assert.Single(await ListApprovalsAsync(owner.Http));
        var approverView = Assert.Single(await ListApprovalsAsync(approver.Http));
        var count = await (await approver.Http.GetPathAsync("/api/v1/approvals/pending-count")).ReadAsync<PendingCount>();
        using var ownerDecides = await owner.Http.PostJsonAsync($"/api/v1/approvals/{ownerView.Id}/approve", new { });
        using var otherDecides = await other.Http.PostJsonAsync($"/api/v1/approvals/{ownerView.Id}/approve", new { });
        using var outsiderDecides = await outsider.Http.PostJsonAsync($"/api/v1/approvals/{ownerView.Id}/approve", new { });
        Assert.Empty(await ListApprovalsAsync(other.Http));
        Assert.Empty(await ListApprovalsAsync(outsider.Http));

        var decided = await (await approver.Http.PostJsonAsync($"/api/v1/approvals/{approverView.Id}/approve", new { comment = "Uygundur" })).ReadAsync<ApprovalItem>();
        using var twice = await approver.Http.PostJsonAsync($"/api/v1/approvals/{approverView.Id}/reject", new { });
        await RunEngineAsync(agencyId);
        var done = (await RunsAsync(owner.Http, workflow.Id)).Items.Single();
        var tasks = await (await owner.Http.GetPathAsync("/api/v1/tasks?search=Onaylan")).ReadAsync<PagedResult<WorkItemResponse>>();

        Assert.Equal(RunStatus.AwaitingApproval, paused.Status);
        Assert.Equal([approver.User.Email], requestMail.To);
        Assert.False(ownerView.CanDecide); // addressed to a member: admins see it but do not decide
        Assert.True(approverView.CanDecide);
        Assert.Equal(1, count.Count);
        Assert.Equal(HttpStatusCode.Forbidden, ownerDecides.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherDecides.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, outsiderDecides.StatusCode);
        Assert.Equal(ApprovalStatus.Approved, decided.Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, twice.StatusCode);
        Assert.Equal(RunStatus.Succeeded, done.Status);
        Assert.Equal([StepStatus.Succeeded, StepStatus.Succeeded], done.Steps.Select(s => s.Status));
        Assert.Equal($"Onaylandı: {approverView.ApproverName} – Uygundur", Assert.Single(tasks.Items).Title);

        // 2) Rejected: the run stops, nothing else happens.
        (await owner.Http.PostJsonAsync($"{Base}/{workflow.Id}/run", new { })).EnsureSuccessStatusCode();
        await RunEngineAsync(agencyId);
        var second = (await ListApprovalsAsync(approver.Http)).Single();
        (await approver.Http.PostJsonAsync($"/api/v1/approvals/{second.Id}/reject", new { comment = "Bütçe yok" })).EnsureSuccessStatusCode();
        await RunEngineAsync(agencyId);

        // 3) Nobody decides in time: the request expires and the run stops.
        (await owner.Http.PostJsonAsync($"{Base}/{workflow.Id}/run", new { })).EnsureSuccessStatusCode();
        await RunEngineAsync(agencyId);
        using (var scope = TenantScope(agencyId))
        {
            var db = scope.ServiceProvider.GetRequiredService<AutomationModuleDbContext>();
            var past = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.Approvals.Where(a => a.Status == ApprovalStatus.Pending).ExecuteUpdateAsync(s => s.SetProperty(a => a.ExpiresAtUtc, past), Ct);
            await db.Runs.Where(r => r.Status == RunStatus.AwaitingApproval).ExecuteUpdateAsync(s => s.SetProperty(r => r.ResumeAtUtc, past), Ct);
        }

        await RunEngineAsync(agencyId);
        var all = (await RunsAsync(owner.Http, workflow.Id)).Items;
        var history = await (await approver.Http.GetPathAsync("/api/v1/approvals?status=all")).ReadAsync<List<ApprovalItem>>();
        var allTasks = await (await owner.Http.GetPathAsync("/api/v1/tasks?search=Onaylan")).ReadAsync<PagedResult<WorkItemResponse>>();

        Assert.Equal(2, all.Count(r => r.Status == RunStatus.Stopped));
        Assert.Contains(all, r => r.Message == "Onay reddedildi; akış durduruldu." && r.Steps[0].Message!.Contains("Bütçe yok", StringComparison.Ordinal));
        Assert.Contains(all, r => r.Message == "Onay süresi doldu; akış durduruldu.");
        Assert.Equal([ApprovalStatus.Approved, ApprovalStatus.Rejected, ApprovalStatus.Expired], history.Select(h => h.Status).Order());
        Assert.Single(allTasks.Items);
    }

    [Fact]
    public async Task Webhook_trigger_needs_the_token_and_keeps_only_declared_fields()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var otherAgency = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;
        var trigger = new TriggerDefinition(TriggerKind.Webhook, null, null,
            [new WebhookFieldDefinition("orderNo", "Sipariş no", FieldType.Text), new WebhookFieldDefinition("amount", "Tutar", FieldType.Number)]);
        var workflow = await CreateAndPublishAsync(owner.Http, "Sipariş geldi", new WorkflowDefinition(
            trigger,
            new ConditionGroup(ConditionMatch.All, [new ConditionRule("amount", ConditionOperator.GreaterThan, "100")]),
            [Task("Sipariş {{orderNo}} – {{amount}}")]));

        var info = await (await owner.Http.GetPathAsync($"{Base}/{workflow.Id}/webhook")).ReadAsync<WebhookInfo>();
        using var foreignInfo = await otherAgency.Http.GetPathAsync($"{Base}/{workflow.Id}/webhook");
        using var anonymous = _factory.CreateClient();

        using var noToken = await PostHookAsync(anonymous, info.Path, null, """{"orderNo":"S-1"}""");
        using var wrongToken = await PostHookAsync(anonymous, info.Path, "yanlis", """{"orderNo":"S-1"}""");
        using var unknownWorkflow = await PostHookAsync(anonymous, $"/api/v1/hooks/automation/{Guid.NewGuid()}", info.TriggerToken, """{"orderNo":"S-1"}""");
        using var notAnObject = await PostHookAsync(anonymous, info.Path, info.TriggerToken, "[1]");
        using var accepted = await PostHookAsync(anonymous, info.Path, info.TriggerToken, """{"orderNo":"S-1","amount":1250,"secret":"gizli"}""", "siparis-1");
        using var replayed = await PostHookAsync(anonymous, info.Path, info.TriggerToken, """{"orderNo":"S-1","amount":1250}""", "siparis-1");
        using var small = await PostHookAsync(anonymous, info.Path, info.TriggerToken, """{"orderNo":"S-2","amount":"50"}""");
        using var tooLarge = await PostHookAsync(anonymous, info.Path, info.TriggerToken, $$"""{"orderNo":"{{new string('x', 20_000)}}"}""");
        var first = await accepted.ReadAsync<RunAccepted>();
        var second = await replayed.ReadAsync<RunAccepted>();
        await RunEngineAsync(agencyId);

        var runs = (await RunsAsync(owner.Http, workflow.Id)).Items;
        var tasks = await (await owner.Http.GetPathAsync("/api/v1/tasks?search=Sipari%C5%9F")).ReadAsync<PagedResult<WorkItemResponse>>();
        var rotated = await (await owner.Http.PostJsonAsync($"{Base}/{workflow.Id}/webhook/rotate", new { })).ReadAsync<WebhookInfo>();
        using var oldToken = await PostHookAsync(anonymous, info.Path, info.TriggerToken, """{"orderNo":"S-3"}""");
        (await owner.Http.PostJsonAsync($"{Base}/{workflow.Id}/disable", new { })).EnsureSuccessStatusCode();
        using var disabled = await PostHookAsync(anonymous, info.Path, rotated.TriggerToken, """{"orderNo":"S-4"}""");

        Assert.Equal("X-Yaka-Token", info.TokenHeader);
        Assert.False(string.IsNullOrEmpty(info.TriggerToken));
        Assert.False(string.IsNullOrEmpty(info.SigningSecret));
        Assert.Equal(HttpStatusCode.NotFound, foreignInfo.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, noToken.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, wrongToken.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownWorkflow.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, notAnObject.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.Equal(first.EventId, second.EventId); // same Idempotency-Key: queued once
        Assert.Equal(HttpStatusCode.Accepted, small.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Equal([RunStatus.Succeeded, RunStatus.ConditionsNotMet], runs.Select(r => r.Status).Order());
        Assert.All(runs, r => Assert.Equal("Webhook çağrısı", r.Trigger));
        Assert.DoesNotContain(runs.SelectMany(r => r.Data), d => d.Value == "gizli");
        Assert.Equal("Sipariş S-1 – 1.250", Assert.Single(tasks.Items).Title);
        Assert.NotEqual(info.TriggerToken, rotated.TriggerToken);
        Assert.NotEqual(info.SigningSecret, rotated.SigningSecret);
        Assert.Equal(HttpStatusCode.NotFound, oldToken.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, disabled.StatusCode);
    }

    [Fact]
    public async Task Outgoing_webhooks_to_local_addresses_are_refused_when_saving()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var hook = new ActionDefinition(AutomationCatalog.WebhookAction, new Dictionary<string, string?> { ["url"] = "https://127.0.0.1/hook" });

        using var rejected = await owner.Http.PostJsonAsync(Base, new WorkflowRequest("Yerel", null, new WorkflowDefinition(Manual(), null, [hook])));
        var problem = await rejected.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("definition.actions[0].url", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Node_positions_are_saved_with_the_flow_but_never_change_how_it_runs()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var moved = Task("Taşınan görev") with { OffsetX = 120, OffsetY = -40 };
        var home = Task("Yerinde") with { OffsetX = 0, OffsetY = 0 };

        var workflow = await CreateAndPublishAsync(owner.Http, "Konumlu akış", new WorkflowDefinition(Manual(), null, [moved, home]));

        Assert.Equal(120, workflow.Draft.Actions[0].OffsetX);
        Assert.Equal(-40, workflow.Draft.Actions[0].OffsetY);
        Assert.Null(workflow.Draft.Actions[1].OffsetX); // a node at its automatic place stores nothing
        Assert.Null(workflow.Draft.Actions[1].OffsetY);

        using var tooFar = await owner.Http.PostJsonAsync(Base, new WorkflowRequest("Çok uzak", null,
            new WorkflowDefinition(Manual(), null, [Task("x") with { OffsetX = 5000 }])));
        Assert.Equal(HttpStatusCode.BadRequest, tooFar.StatusCode);
        Assert.Contains("definition.actions[0].offsetX", await tooFar.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    private static TriggerDefinition Manual() => new(TriggerKind.Manual, null, null);

    private static object TaskBody(string title, string priority, string status) => new
    {
        title, description = (string?)null, type = "Task", status, priority, assigneeUserId = (Guid?)null, dueDate = (DateOnly?)null,
        projectId = (Guid?)null, websiteId = (Guid?)null, estimatedHours = (decimal?)null, cost = (decimal?)null,
    };

    private static ActionDefinition Wait(string amount, string unit) =>
        new(AutomationCatalog.WaitAction, new Dictionary<string, string?> { ["amount"] = amount, ["unit"] = unit });

    private static ActionDefinition Branch(ConditionGroup conditions, ActionDefinition[] then, ActionDefinition[] @else) =>
        new(AutomationCatalog.BranchAction, new Dictionary<string, string?>(), conditions, then, @else);

    private static ActionDefinition Email(string subject, string body) =>
        new(AutomationCatalog.EmailAction, new Dictionary<string, string?> { ["recipients"] = "Admins", ["subject"] = subject, ["body"] = body });

    private static ActionDefinition Task(string title) =>
        new(AutomationCatalog.TaskAction, new Dictionary<string, string?> { ["title"] = title, ["priority"] = "High" });

    private static ActionDefinition Approval(Guid approverUserId) =>
        new(AutomationCatalog.ApprovalAction, new Dictionary<string, string?>
        {
            ["approver"] = "Member",
            ["approverUserId"] = approverUserId.ToString(),
            ["title"] = "{{workflowName}} onayı",
            ["timeoutDays"] = "2",
        });

    private static async Task<WorkflowDetail> CreateAndPublishAsync(HttpClient http, string name, WorkflowDefinition definition)
    {
        var created = await (await http.PostJsonAsync(Base, new WorkflowRequest(name, null, definition))).ReadAsync<WorkflowDetail>();
        return await (await http.PostJsonAsync($"{Base}/{created.Id}/publish", new { })).ReadAsync<WorkflowDetail>();
    }

    private static async Task<InvoiceResponse> IssueInvoiceAsync(HttpClient http, Guid clientId)
    {
        var request = new InvoiceRequest(clientId, new BillingRequest("Akış Müşterisi A.Ş.", "1234567890", "Kadıköy", "Moda Cad. 1", "İstanbul", "muhasebe@ornek.test"),
            null, null, null, null, null, null, [new InvoiceLineRequest(null, "Danışmanlık", 1, InvoiceUnit.Hour, 1_000m, null, 20)]);
        var id = await http.CreateAndReadIdAsync("/api/v1/finance/invoices", request);
        return await (await http.PostJsonAsync($"/api/v1/finance/invoices/{id}/issue", new { })).ReadAsync<InvoiceResponse>();
    }

    private static async Task<PagedResult<RunResponse>> RunsAsync(HttpClient http, Guid workflowId) =>
        await (await http.GetPathAsync($"{Base}/{workflowId}/runs?pageSize=50")).ReadAsync<PagedResult<RunResponse>>();

    private static async Task<List<ApprovalItem>> ListApprovalsAsync(HttpClient http) =>
        await (await http.GetPathAsync("/api/v1/approvals")).ReadAsync<List<ApprovalItem>>();

    private static async Task<HttpResponseMessage> PostHookAsync(HttpClient http, string path, string? token, string json, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (token is not null)
        {
            request.Headers.Add("X-Yaka-Token", token);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await http.SendAsync(request, Ct);
    }

    private async Task MoveResumeIntoThePastAsync(Guid agencyId, Guid workflowId)
    {
        using var scope = TenantScope(agencyId);
        var past = DateTimeOffset.UtcNow.AddMinutes(-1);
        await scope.ServiceProvider.GetRequiredService<AutomationModuleDbContext>().Runs
            .Where(r => r.WorkflowId == workflowId && r.Status == RunStatus.Waiting)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ResumeAtUtc, past), Ct);
    }

    private IServiceScope TenantScope(Guid agencyId)
    {
        var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        return scope;
    }

    private async Task RunEngineAsync(Guid agencyId)
    {
        using var scope = TenantScope(agencyId);
        await scope.ServiceProvider.GetRequiredService<WorkflowEngine>().RunPendingAsync(Ct);
    }
}
