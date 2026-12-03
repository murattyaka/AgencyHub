using System.Net;
using AgencyHub.Api.IntegrationTests.Auth;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Modules.Automation;
using AgencyHub.Modules.Automation.Application;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Automation.Domain;
using AgencyHub.Modules.Automation.Infrastructure;
using AgencyHub.Modules.Crm.Domain;
using AgencyHub.Modules.Crm.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Sales.Application;
using AgencyHub.Modules.Sales.Domain;
using AgencyHub.Modules.Work.Application;
using AgencyHub.SharedKernel.Pagination;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace AgencyHub.Api.IntegrationTests.Automation;

/// <summary>
/// Akış Stüdyosu end to end: real modules publish events, the Worker engine (registered here without its background
/// scheduler) runs the published workflow version against real SQL Server.
/// </summary>
public sealed class AutomationApiTests : IDisposable
{
    private const string Base = "/api/v1/automation/workflows";

    private readonly CapturingEmailSender _mail = new();
    private readonly ApiFactory _factory;

    public AutomationApiTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(
            database.ConnectionString,
            settings: new Dictionary<string, string?> { ["Automation:MaxRunsPerWorkflowPerHour"] = "3" },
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
    public async Task Only_admins_use_the_studio_and_invalid_definitions_are_explained()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);

        using var forbidden = await member.Http.GetPathAsync("/api/v1/automation/catalog");
        var catalog = await (await owner.Http.GetPathAsync("/api/v1/automation/catalog")).ReadAsync<CatalogResponse>();

        var invalid = Request("Hatalı", EventTrigger(AutomationEventTypes.LeadCreated), null, Task("{{bilinmeyen}}"));
        using var rejected = await owner.Http.PostJsonAsync(Base, invalid);
        var problem = await rejected.Content.ReadAsStringAsync(Ct);

        var crmOnLead = Request("CRM", EventTrigger(AutomationEventTypes.LeadCreated), null, Crm("Ara"));
        using var crmRejected = await owner.Http.PostJsonAsync(Base, crmOnLead);

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(10, catalog.Events.Count);
        Assert.Contains(catalog.Events, e => e.Type == AutomationEventTypes.InvoiceOverdue);
        Assert.Contains(catalog.Events, e => e.Type == AutomationEventTypes.SslExpiring);
        Assert.Equal(8, catalog.Templates.Count);
        Assert.Equal(["Ekip ve görevler", "Finans", "Satış ve CRM", "Site izleme"], catalog.Templates.Select(t => t.Category).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("definition.actions[0].title", problem, StringComparison.Ordinal);
        Assert.Contains("bilinmeyen alan", problem, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, crmRejected.StatusCode);
    }

    [Fact]
    public async Task A_published_lead_workflow_creates_one_assigned_task_per_matching_lead()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var member = await _factory.CreateUserAsync(owner.User.AgencyId, AgencyRole.Member);
        var agencyId = owner.User.AgencyId;

        var definition = Definition(
            EventTrigger(AutomationEventTypes.LeadCreated),
            new ConditionGroup(ConditionMatch.All, [new ConditionRule("source", ConditionOperator.Equals, "Website")]),
            Task("{{leadName}} ile iletişime geç", assignee: member.UserId, description: "Firma: {{company}} · Kaynak: {{source}}"));
        var created = await (await owner.Http.PostJsonAsync(Base, new WorkflowRequest("Yeni aday", null, definition))).ReadAsync<WorkflowDetail>();

        // Not published yet: the lead is not even queued.
        await CreateLeadAsync(owner.Http, "Taslak Aday", "Website");
        Assert.Equal(0, await CountEventsAsync(agencyId));

        var published = await (await owner.Http.PostJsonAsync($"{Base}/{created.Id}/publish", new { })).ReadAsync<WorkflowDetail>();
        await CreateLeadAsync(owner.Http, "Ayşe Yılmaz", "Website");
        await CreateLeadAsync(owner.Http, "Referans Aday", "Referral");
        await RunEngineAsync(agencyId);
        await RunEngineAsync(agencyId); // replay: nothing runs twice

        var runs = await RunsAsync(owner.Http, created.Id);
        var tasks = await (await owner.Http.GetPathAsync("/api/v1/tasks?search=ile%20ileti%C5%9Fime")).ReadAsync<PagedResult<WorkItemResponse>>();
        var task = Assert.Single(tasks.Items);

        Assert.True(published.IsEnabled);
        Assert.Equal(1, published.PublishedVersion);
        Assert.False(published.HasUnpublishedChanges);
        Assert.Equal([RunStatus.Succeeded, RunStatus.ConditionsNotMet], runs.Items.Select(r => r.Status).Order());
        Assert.Equal("Ayşe Yılmaz ile iletişime geç", task.Title);
        Assert.Equal("Firma: Lale Tekstil · Kaynak: Web sitesi", task.Description);
        Assert.Equal(member.UserId, task.AssigneeUserId);
        Assert.Contains(_mail.Sent, m => m.To.Contains(member.Email) && m.Subject.Contains("Ayşe Yılmaz", StringComparison.Ordinal));
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3)).AddDays(1), task.DueDate);

        // Editing changes only the draft; runs keep using the published version until it is republished.
        var edited = definition with { Actions = [Task("Değişti: {{leadName}}")] };
        var draft = await (await owner.Http.PutJsonAsync($"{Base}/{created.Id}", new WorkflowRequest("Yeni aday", "taslak", edited))).ReadAsync<WorkflowDetail>();
        await CreateLeadAsync(owner.Http, "Mehmet Kaya", "Website");
        await RunEngineAsync(agencyId);
        var after = await (await owner.Http.GetPathAsync("/api/v1/tasks?search=Mehmet")).ReadAsync<PagedResult<WorkItemResponse>>();

        Assert.True(draft.HasUnpublishedChanges);
        Assert.Equal("Mehmet Kaya ile iletişime geç", Assert.Single(after.Items).Title);
    }

    [Fact]
    public async Task Accepted_quote_emails_admins_and_adds_a_crm_follow_up()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;
        var definition = Definition(
            EventTrigger(AutomationEventTypes.QuoteAccepted),
            new ConditionGroup(ConditionMatch.All, [new ConditionRule("netTotal", ConditionOperator.GreaterThan, "500")]),
            Email("Admins", "Kabul: {{quoteNumber}} · {{clientName}}", "Tutar {{netTotal}} {{currency}}"),
            Crm("Başlangıç toplantısı: {{clientName}}"));
        var workflow = await CreateAndPublishAsync(owner.Http, "Teklif kabulü", definition);

        var clientId = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Defne Mimarlık" });
        var line = new QuoteLineRequest(null, "Danışmanlık", 1, ProductUnit.Hour, 1_000m, null, 20, Recurrence.None);
        var quote = await (await owner.Http.PostJsonAsync("/api/v1/sales/quotes", new QuoteRequest(clientId, null, "Web projesi", "Ayşe", "ayse@ornek.test", null, null, null, null, null, null, [line])))
            .ReadAsync<QuoteResponse>();
        (await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{quote.Id}/send", new SendQuoteRequest(false, null, null))).EnsureSuccessStatusCode();
        (await owner.Http.PostJsonAsync($"/api/v1/sales/quotes/{quote.Id}/accept", new DecisionRequest(null))).EnsureSuccessStatusCode();
        await RunEngineAsync(agencyId);

        var run = Assert.Single((await RunsAsync(owner.Http, workflow.Id)).Items);
        var mail = Assert.Single(_mail.Sent, m => m.Subject.StartsWith("Kabul: ", StringComparison.Ordinal));
        using var scope = TenantScope(agencyId);
        var followUp = await scope.ServiceProvider.GetRequiredService<CrmModuleDbContext>().Activities.AsNoTracking()
            .SingleAsync(a => a.ClientId == clientId && a.SourceKey!.StartsWith("workflow:"), Ct);

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal([StepStatus.Succeeded, StepStatus.Succeeded], run.Steps.Select(s => s.Status));
        Assert.Contains("Defne Mimarlık", mail.Subject, StringComparison.Ordinal);
        Assert.Contains("Tutar 1.000 TRY", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains(owner.User.Email, mail.To);
        Assert.Equal(ActivityType.Task, followUp.Type);
        Assert.Equal("Başlangıç toplantısı: Defne Mimarlık", followUp.Subject);
    }

    [Fact]
    public async Task Manual_and_scheduled_runs_work_and_the_hourly_limit_holds()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;

        var manual = await CreateAndPublishAsync(owner.Http, "Elle", Definition(new TriggerDefinition(TriggerKind.Manual, null, null), null, Email("AllMembers", "Elle {{runDate}}", "{{workflowName}} çalıştı")));
        for (var i = 0; i < 4; i++)
        {
            using var accepted = await owner.Http.PostJsonAsync($"{Base}/{manual.Id}/run", new { });
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        }

        await RunEngineAsync(agencyId);
        var manualRuns = (await RunsAsync(owner.Http, manual.Id)).Items;

        var schedule = new ScheduleDefinition(ScheduleFrequency.Daily, 6, 30, null, null);
        var scheduled = await CreateAndPublishAsync(owner.Http, "Her sabah", Definition(new TriggerDefinition(TriggerKind.Schedule, null, schedule), null, Email("Admins", "Günaydın", "Plan")));
        using (var scope = TenantScope(agencyId))
        {
            await scope.ServiceProvider.GetRequiredService<AutomationModuleDbContext>().Workflows
                .Where(w => w.Id == scheduled.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.NextRunAtUtc, DateTimeOffset.UtcNow.AddMinutes(-5)), Ct);
        }

        await RunEngineAsync(agencyId);
        await RunEngineAsync(agencyId);
        var scheduledRun = Assert.Single((await RunsAsync(owner.Http, scheduled.Id)).Items);
        var detail = await (await owner.Http.GetPathAsync($"{Base}/{scheduled.Id}")).ReadAsync<WorkflowDetail>();

        Assert.Equal(3, manualRuns.Count(r => r.Status == RunStatus.Succeeded));
        Assert.Equal(1, manualRuns.Count(r => r.Status == RunStatus.RateLimited));
        Assert.All(manualRuns, r => Assert.Equal("Elle çalıştırıldı", r.Trigger));
        Assert.Equal(("Zamanlanmış çalışma", RunStatus.Succeeded), (scheduledRun.Trigger, scheduledRun.Status));
        Assert.True(detail.NextRunAtUtc > DateTimeOffset.UtcNow);
        Assert.Equal(6, detail.NextRunAtUtc!.Value.ToOffset(TimeSpan.FromHours(3)).Hour);
        Assert.Equal("Her gün 06:30", detail.TriggerSummary);
    }

    [Fact]
    public async Task A_failed_step_skips_the_rest_and_the_dry_run_has_no_side_effects()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;
        var leaving = await _factory.CreateUserAsync(agencyId, AgencyRole.Member);

        var definition = Definition(
            new TriggerDefinition(TriggerKind.Manual, null, null),
            null,
            Email("Member", "Size özel", "Merhaba", userId: leaving.UserId),
            Task("Kaçmaması gereken görev"));
        var workflow = await CreateAndPublishAsync(owner.Http, "Üyeye özel", definition);
        await _factory.DeactivateMembershipAsync(leaving.UserId, agencyId);

        (await owner.Http.PostJsonAsync($"{Base}/{workflow.Id}/run", new { })).EnsureSuccessStatusCode();
        await RunEngineAsync(agencyId);
        var run = Assert.Single((await RunsAsync(owner.Http, workflow.Id)).Items);

        var leadFlow = await (await owner.Http.PostJsonAsync(Base, Request("Önizleme", EventTrigger(AutomationEventTypes.LeadCreated), null, Task("{{leadName}} ile iletişime geç"))))
            .ReadAsync<WorkflowDetail>();
        var test = await (await owner.Http.PostJsonAsync($"{Base}/{leadFlow.Id}/test", new { data = new Dictionary<string, string> { ["leadName"] = "Deneme Kişi" } }))
            .ReadAsync<TestResponse>();
        var tasks = await (await owner.Http.GetPathAsync("/api/v1/tasks")).ReadAsync<PagedResult<WorkItemResponse>>();

        Assert.Equal(RunStatus.Failed, run.Status);
        Assert.Equal([StepStatus.Failed], run.Steps.Select(s => s.Status)); // later steps never ran
        Assert.Equal("Seçili üye artık ajansta etkin değil. Sonraki adımlar çalıştırılmadı.", run.Message);
        Assert.True(test.Valid);
        Assert.True(test.ConditionsMatched);
        Assert.Contains(test.Actions.Single().Values, v => v.Value == "Deneme Kişi ile iletişime geç");
        Assert.Empty(tasks.Items);
        Assert.DoesNotContain("clientId", test.Data.Keys);

        // A republish is refused while the draft points at a member who left.
        using var republish = await owner.Http.PostJsonAsync($"{Base}/{workflow.Id}/publish", new { });
        Assert.Equal(HttpStatusCode.BadRequest, republish.StatusCode);
    }

    [Fact]
    public async Task Completing_an_urgent_task_notifies_the_admins()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var definition = Definition(
            EventTrigger(AutomationEventTypes.TaskCompleted),
            new ConditionGroup(ConditionMatch.All, [new ConditionRule("priority", ConditionOperator.Equals, "Urgent")]),
            Email("Admins", "Tamamlandı: {{taskTitle}} ({{priority}})", "{{assigneeName}}"));
        var workflow = await CreateAndPublishAsync(owner.Http, "Acil iş bitti", definition);

        var urgent = await owner.Http.CreateAndReadIdAsync("/api/v1/tasks", NewTask("Sunucu taşıma", "Urgent", "Todo"));
        var normal = await owner.Http.CreateAndReadIdAsync("/api/v1/tasks", NewTask("Logo güncelle", "Low", "Todo"));
        (await owner.Http.PutJsonAsync($"/api/v1/tasks/{urgent}", NewTask("Sunucu taşıma", "Urgent", "Done"))).EnsureSuccessStatusCode();
        (await owner.Http.PutJsonAsync($"/api/v1/tasks/{normal}", NewTask("Logo güncelle", "Low", "Done"))).EnsureSuccessStatusCode();
        (await owner.Http.PutJsonAsync($"/api/v1/tasks/{urgent}", NewTask("Sunucu taşıma (düzeltme)", "Urgent", "Done"))).EnsureSuccessStatusCode(); // still done: no new event
        await RunEngineAsync(owner.User.AgencyId);

        var runs = (await RunsAsync(owner.Http, workflow.Id)).Items;
        Assert.Equal([RunStatus.Succeeded, RunStatus.ConditionsNotMet], runs.Select(r => r.Status).Order());
        Assert.Single(_mail.Sent, m => m.Subject == "Tamamlandı: Sunucu taşıma (Acil)");
    }

    [Fact]
    public async Task Workflows_and_events_stay_inside_their_agency()
    {
        using var ownerA = await _factory.CreateAgencyUserClientAsync();
        using var ownerB = await _factory.CreateAgencyUserClientAsync();
        var workflow = await CreateAndPublishAsync(ownerA.Http, "A ajansı", Definition(EventTrigger(AutomationEventTypes.LeadCreated), null, Task("A: {{leadName}}")));

        await CreateLeadAsync(ownerB.Http, "B adayı", "Website");
        await RunEngineAsync(ownerA.User.AgencyId);
        await RunEngineAsync(ownerB.User.AgencyId);

        using var read = await ownerB.Http.GetPathAsync($"{Base}/{workflow.Id}");
        using var run = await ownerB.Http.PostJsonAsync($"{Base}/{workflow.Id}/run", new { });
        using var delete = await ownerB.Http.DeletePathAsync($"{Base}/{workflow.Id}");
        var runsA = await RunsAsync(ownerA.Http, workflow.Id);
        var listB = await (await ownerB.Http.GetPathAsync(Base)).ReadAsync<List<WorkflowListItem>>();

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, run.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Empty(runsA.Items);
        Assert.Empty(listB);
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    private static TriggerDefinition EventTrigger(string type) => new(TriggerKind.Event, type, null);

    private static object NewTask(string title, string priority, string status) => new
    {
        title,
        description = (string?)null,
        type = "Task",
        status,
        priority,
        assigneeUserId = (Guid?)null,
        dueDate = (DateOnly?)null,
        projectId = (Guid?)null,
        websiteId = (Guid?)null,
        estimatedHours = (decimal?)null,
        cost = (decimal?)null,
    };

    private static WorkflowDefinition Definition(TriggerDefinition trigger, ConditionGroup? conditions, params ActionDefinition[] actions) => new(trigger, conditions, actions);

    private static WorkflowRequest Request(string name, TriggerDefinition trigger, ConditionGroup? conditions, params ActionDefinition[] actions) =>
        new(name, null, Definition(trigger, conditions, actions));

    private static ActionDefinition Task(string title, Guid? assignee = null, string? description = null) =>
        new(AutomationCatalog.TaskAction, new Dictionary<string, string?>
        {
            ["title"] = title,
            ["description"] = description,
            ["priority"] = "High",
            ["assigneeUserId"] = assignee?.ToString(),
            ["dueInDays"] = "1",
        });

    private static ActionDefinition Email(string recipients, string subject, string body, Guid? userId = null) =>
        new(AutomationCatalog.EmailAction, new Dictionary<string, string?>
        {
            ["recipients"] = recipients,
            ["userId"] = userId?.ToString(),
            ["subject"] = subject,
            ["body"] = body,
        });

    private static ActionDefinition Crm(string subject) =>
        new(AutomationCatalog.CrmAction, new Dictionary<string, string?> { ["subject"] = subject, ["dueInDays"] = "2" });

    private static async Task<WorkflowDetail> CreateAndPublishAsync(HttpClient http, string name, WorkflowDefinition definition)
    {
        var created = await (await http.PostJsonAsync(Base, new WorkflowRequest(name, null, definition))).ReadAsync<WorkflowDetail>();
        return await (await http.PostJsonAsync($"{Base}/{created.Id}/publish", new { })).ReadAsync<WorkflowDetail>();
    }

    private static async Task<PagedResult<RunResponse>> RunsAsync(HttpClient http, Guid workflowId) =>
        await (await http.GetPathAsync($"{Base}/{workflowId}/runs?pageSize=50")).ReadAsync<PagedResult<RunResponse>>();

    private static async Task CreateLeadAsync(HttpClient http, string name, string source) =>
        (await http.PostJsonAsync("/api/v1/crm/leads", new { name, company = "Lale Tekstil", email = "aday@ornek.test", source, status = "New" })).EnsureSuccessStatusCode();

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

    private async Task<int> CountEventsAsync(Guid agencyId)
    {
        using var scope = TenantScope(agencyId);
        return await scope.ServiceProvider.GetRequiredService<AutomationModuleDbContext>().Events.CountAsync(Ct);
    }
}
