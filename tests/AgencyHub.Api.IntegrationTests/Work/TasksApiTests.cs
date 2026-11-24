using System.Net;
using AgencyHub.Api.IntegrationTests.Auth;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Work.Application;
using AgencyHub.Modules.Work.Domain;
using AgencyHub.SharedKernel.Pagination;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgencyHub.Api.IntegrationTests.Work;

public sealed class TasksApiTests : IDisposable
{
    private readonly CapturingEmailSender _mail = new();
    private readonly ApiFactory _factory;

    public TasksApiTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(
            database.ConnectionString,
            configureTestServices: services => services.Replace(ServiceDescriptor.Singleton<IEmailSender>(_mail)));
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Task_lifecycle_records_history_time_and_cost_per_project()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var member = await _factory.CreateUserAsync(owner.User.AgencyId, AgencyRole.Member);
        var (projectId, websiteId) = await CreateWebsiteAsync(owner.Http);

        var created = await (await owner.Http.PostJsonAsync("/api/v1/tasks", NewTask("SSL yenile", websiteId: websiteId, assignee: member.UserId, cost: 1500m)))
            .ReadAsync<WorkItemResponse>();
        Assert.Equal(projectId, created.ProjectId); // derived from the website
        Assert.Equal("Test User", created.AssigneeName);
        Assert.Contains(_mail.Sent, m => m.To.Contains(member.Email) && m.Subject.Contains("SSL yenile", StringComparison.Ordinal));

        var update = NewTask("SSL yenile", websiteId: websiteId, assignee: member.UserId, cost: 1500m) with { Status = WorkItemStatus.Done, Priority = WorkItemPriority.Urgent };
        var done = await (await owner.Http.PutJsonAsync($"/api/v1/tasks/{created.Id}", update)).ReadAsync<WorkItemResponse>();
        (await owner.Http.PostJsonAsync($"/api/v1/tasks/{created.Id}/comments", new { text = "Sertifika yenilendi." })).EnsureSuccessStatusCode();
        (await owner.Http.PostJsonAsync($"/api/v1/tasks/{created.Id}/time", new { hours = 1.5m, note = "Kurulum" })).EnsureSuccessStatusCode();

        var detail = await (await owner.Http.GetPathAsync($"/api/v1/tasks/{created.Id}")).ReadAsync<WorkItemDetailResponse>();
        Assert.NotNull(done.CompletedAtUtc);
        Assert.Equal(1.5m, detail.Item.SpentHours);
        Assert.Equal(
            [WorkItemEventKind.Created, WorkItemEventKind.Assigned, WorkItemEventKind.PriorityChanged, WorkItemEventKind.StatusChanged, WorkItemEventKind.Comment, WorkItemEventKind.TimeLogged],
            detail.History.Select(h => h.Kind));
        var statusChange = detail.History.Single(h => h.Kind == WorkItemEventKind.StatusChanged);
        Assert.Equal(("Todo", "Done"), (statusChange.OldValue, statusChange.NewValue));

        // Closed tasks are hidden by default but still count towards project cost.
        var open = await (await owner.Http.GetPathAsync("/api/v1/tasks")).ReadAsync<PagedResult<WorkItemResponse>>();
        var summary = await (await owner.Http.GetPathAsync("/api/v1/tasks/summary")).ReadAsync<WorkSummaryResponse>();
        Assert.Empty(open.Items);
        var project = Assert.Single(summary.Projects);
        Assert.Equal((0, 1.5m, 1500m), (project.OpenItems, project.SpentHours, project.TotalCost));
    }

    [Fact]
    public async Task Filters_mine_and_overdue_work()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var yesterday = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));
        await owner.Http.CreateAndReadIdAsync("/api/v1/tasks", NewTask("Benim gecikmiş", assignee: owner.User.UserId, due: yesterday));
        await owner.Http.CreateAndReadIdAsync("/api/v1/tasks", NewTask("Atanmamış"));

        var mine = await (await owner.Http.GetPathAsync("/api/v1/tasks?mine=true")).ReadAsync<PagedResult<WorkItemResponse>>();
        var overdue = await (await owner.Http.GetPathAsync("/api/v1/tasks?overdue=true")).ReadAsync<PagedResult<WorkItemResponse>>();
        var summary = await (await owner.Http.GetPathAsync("/api/v1/tasks/summary")).ReadAsync<WorkSummaryResponse>();

        Assert.Equal("Benim gecikmiş", Assert.Single(mine.Items).Title);
        Assert.True(Assert.Single(overdue.Items).IsOverdue);
        Assert.Equal((2, 1, 1), (summary.Todo, summary.Overdue, summary.AssignedToMeOpen));
        Assert.Empty(_mail.Sent); // assigning to yourself sends nothing
    }

    [Fact]
    public async Task Viewers_read_only_and_assignees_must_be_editing_members_of_the_agency()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var viewer = await _factory.CreateAgencyUserClientAsync(AgencyRole.Viewer, owner.User.AgencyId);
        var foreign = await _factory.CreateUserAsync(role: AgencyRole.Member);

        using var viewerCreate = await viewer.Http.PostJsonAsync("/api/v1/tasks", NewTask("x"));
        using var viewerList = await viewer.Http.GetPathAsync("/api/v1/tasks");
        using var toViewer = await owner.Http.PostJsonAsync("/api/v1/tasks", NewTask("x", assignee: viewer.User.UserId));
        using var toForeign = await owner.Http.PostJsonAsync("/api/v1/tasks", NewTask("x", assignee: foreign.UserId));
        var assignees = await (await owner.Http.GetPathAsync("/api/v1/tasks/assignees")).ReadAsync<List<AssigneeResponse>>();

        Assert.Equal(HttpStatusCode.Forbidden, viewerCreate.StatusCode);
        Assert.Equal(HttpStatusCode.OK, viewerList.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, toViewer.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, toForeign.StatusCode);
        Assert.Equal([owner.User.UserId], assignees.Select(a => a.UserId));
    }

    [Fact]
    public async Task Another_agency_cannot_see_change_or_link_foreign_tasks_and_websites()
    {
        using var agencyA = await _factory.CreateAgencyUserClientAsync();
        using var agencyB = await _factory.CreateAgencyUserClientAsync();
        var (_, websiteOfA) = await CreateWebsiteAsync(agencyA.Http);
        var taskOfA = await agencyA.Http.CreateAndReadIdAsync("/api/v1/tasks", NewTask("A'nın görevi", websiteId: websiteOfA));

        using var get = await agencyB.Http.GetPathAsync($"/api/v1/tasks/{taskOfA}");
        using var put = await agencyB.Http.PutJsonAsync($"/api/v1/tasks/{taskOfA}", NewTask("ele geçir"));
        using var comment = await agencyB.Http.PostJsonAsync($"/api/v1/tasks/{taskOfA}/comments", new { text = "x" });
        using var linkForeignSite = await agencyB.Http.PostJsonAsync("/api/v1/tasks", NewTask("x", websiteId: websiteOfA));
        var listOfB = await (await agencyB.Http.GetPathAsync("/api/v1/tasks?includeClosed=true")).ReadAsync<PagedResult<WorkItemResponse>>();

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, comment.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, linkForeignSite.StatusCode);
        Assert.Empty(listOfB.Items);
    }

    [Fact]
    public async Task An_action_becomes_one_task_and_the_action_moves_to_in_progress()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var (_, websiteId) = await CreateWebsiteAsync(owner.Http);
        var actionId = await SeedActionAsync(owner.User.AgencyId, websiteId);

        var created = await (await owner.Http.PostJsonAsync($"/api/v1/tasks/from-action/{actionId}", new { })).ReadAsync<WorkItemResponse>();
        using var duplicate = await owner.Http.PostJsonAsync($"/api/v1/tasks/from-action/{actionId}", new { });
        using var foreignAgency = await _factory.CreateAgencyUserClientAsync();
        using var foreign = await foreignAgency.Http.PostJsonAsync($"/api/v1/tasks/from-action/{actionId}", new { });

        Assert.Equal(WorkItemPriority.Urgent, created.Priority); // Critical finding
        Assert.Equal(actionId, created.SourceActionId);
        Assert.Equal(websiteId, created.WebsiteId);
        Assert.Contains("Öneri:", created.Description, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(owner.User.AgencyId);
        var open = await scope.ServiceProvider.GetRequiredService<IActionDirectory>().ListOpenAsync(10, TestContext.Current.CancellationToken);
        Assert.Equal(actionId, Assert.Single(open).Id);
    }

    [Fact]
    public async Task Only_admins_delete_tasks()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);
        var id = await member.Http.CreateAndReadIdAsync("/api/v1/tasks", NewTask("Silinecek"));

        using var byMember = await member.Http.DeletePathAsync($"/api/v1/tasks/{id}");
        using var byOwner = await owner.Http.DeletePathAsync($"/api/v1/tasks/{id}");
        using var after = await owner.Http.GetPathAsync($"/api/v1/tasks/{id}");

        Assert.Equal(HttpStatusCode.Forbidden, byMember.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, byOwner.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
    }

    private static WorkItemRequest NewTask(string title, Guid? websiteId = null, Guid? assignee = null, DateOnly? due = null, decimal? cost = null) =>
        new(title, "Açıklama", WorkItemType.Task, WorkItemStatus.Todo, WorkItemPriority.Medium, assignee, due, null, websiteId, 2m, cost);

    private static async Task<(Guid ProjectId, Guid WebsiteId)> CreateWebsiteAsync(HttpClient http)
    {
        var clientId = await http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Müşteri " + Guid.NewGuid().ToString("N")[..6] });
        var projectId = await http.CreateAndReadIdAsync("/api/v1/projects", new { clientId, name = "Bakım" });
        var websiteId = await http.CreateAndReadIdAsync("/api/v1/websites", new { projectId, url = $"https://site-{Guid.NewGuid():N}.example" });
        return (projectId, websiteId);
    }

    private async Task<Guid> SeedActionAsync(Guid agencyId, Guid websiteId)
    {
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        await scope.ServiceProvider.GetRequiredService<IFindingSink>().SyncAsync(
            websiteId,
            "ssl",
            [new Finding("ssl.expired", FindingSeverity.Critical, "SSL sertifikası süresi doldu", "Bitiş: dün", "Sertifikayı yenileyin.", "1 saat")],
            TestContext.Current.CancellationToken);
        var open = await scope.ServiceProvider.GetRequiredService<IActionDirectory>().ListOpenAsync(10, TestContext.Current.CancellationToken);
        return Assert.Single(open).Id;
    }
}
