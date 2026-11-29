using System.Net;
using System.Text;
using System.Text.Json;
using AgencyHub.Api.IntegrationTests.Auth;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Modules.Automation;
using AgencyHub.Modules.Automation.Application;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Client.Application;
using AgencyHub.Modules.Automation.Domain;
using AgencyHub.Modules.Crm.Application;
using AgencyHub.Modules.Customization.Application;
using AgencyHub.Modules.Project.Application;
using AgencyHub.Modules.Customization.Contracts;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Work.Application;
using AgencyHub.SharedKernel.Pagination;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace AgencyHub.Api.IntegrationTests.Customization;

/// <summary>Kodsuz özelleştirme (ADR-046) end to end against SQL Server: custom fields, public forms, saved views, workflows.</summary>
public sealed class CustomizationApiTests : IDisposable
{
    private readonly CapturingEmailSender _mail = new();
    private readonly ApiFactory _factory;

    public CustomizationApiTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(
            database.ConnectionString,
            settings: new Dictionary<string, string?> { ["Customization:MaxSubmissionsPerFormPerHour"] = "4" },
            configureTestServices: services =>
            {
                services.Replace(ServiceDescriptor.Singleton<IEmailSender>(_mail));
                var before = services.Where(d => d.ServiceType == typeof(IHostedService)).ToList();
                services.AddAutomationEngine();
                foreach (var added in services.Where(d => d.ServiceType == typeof(IHostedService) && !before.Contains(d)).ToList())
                {
                    services.Remove(added);
                }
            });
    }

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Custom_fields_are_defined_by_admins_and_filled_by_editors()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, agencyId);
        using var viewer = await _factory.CreateAgencyUserClientAsync(AgencyRole.Viewer, agencyId);
        using var other = await _factory.CreateAgencyUserClientAsync();

        var sector = await CreateFieldAsync(owner.Http, CustomEntityTypes.Client, "Sektör", CustomFieldTypes.Choice, ["E-ticaret", "Turizm"]);
        var staff = await CreateFieldAsync(owner.Http, CustomEntityTypes.Client, "Çalışan sayısı", CustomFieldTypes.Number, required: true);
        var renewal = await CreateFieldAsync(owner.Http, CustomEntityTypes.Client, "Sözleşme yenileme", CustomFieldTypes.Date);
        using var memberCreates = await member.Http.PostJsonAsync("/api/v1/custom-fields", new FieldDefinitionRequest(CustomEntityTypes.Client, "X", CustomFieldTypes.Text, null, false, null));
        using var noOptions = await owner.Http.PostJsonAsync("/api/v1/custom-fields", new FieldDefinitionRequest(CustomEntityTypes.Client, "Boş seçim", CustomFieldTypes.Choice, [], false, null));

        var clientId = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Özel Alan Müşterisi" });
        var path = $"/api/v1/custom-fields/values/Client/{clientId}";
        using var invalid = await member.Http.PutJsonAsync(path, new ValuesRequest(new Dictionary<string, string?> { ["sektor"] = "Gıda" }));
        var problem = await invalid.Content.ReadAsStringAsync(Ct);
        var saved = await (await member.Http.PutJsonAsync(path, new ValuesRequest(new Dictionary<string, string?>
        {
            ["sektor"] = "turizm",
            ["calisanSayisi"] = "1.250",
            ["sozlesmeYenileme"] = "2027-01-31",
            ["bilinmeyen"] = "yok sayılır",
        }))).ReadAsync<ValuesResponse>();
        using var viewerWrites = await viewer.Http.PutJsonAsync(path, new ValuesRequest(new Dictionary<string, string?> { ["calisanSayisi"] = "3" }));
        var viewerReads = await (await viewer.Http.GetPathAsync(path)).ReadAsync<ValuesResponse>();
        using var foreignRead = await other.Http.GetPathAsync(path);
        using var unknownRecord = await owner.Http.GetPathAsync($"/api/v1/custom-fields/values/Client/{Guid.NewGuid()}");

        // Renaming keeps the key and the value; deleting a field drops its value from the record.
        var renamed = await (await owner.Http.PutJsonAsync($"/api/v1/custom-fields/{sector.Id}", new FieldDefinitionRequest(CustomEntityTypes.Client, "Faaliyet alanı", CustomFieldTypes.Choice, ["E-ticaret", "Turizm", "Sağlık"], false, 5)))
            .ReadAsync<FieldDefinitionResponse>();
        (await owner.Http.DeletePathAsync($"/api/v1/custom-fields/{renewal.Id}")).EnsureSuccessStatusCode();
        var after = await (await owner.Http.GetPathAsync(path)).ReadAsync<ValuesResponse>();
        var otherList = await (await other.Http.GetPathAsync("/api/v1/custom-fields?entityType=Client")).ReadAsync<List<FieldDefinitionResponse>>();

        Assert.Equal(("sektor", "calisanSayisi", "sozlesmeYenileme"), (sector.Key, staff.Key, renewal.Key));
        Assert.Equal(HttpStatusCode.Forbidden, memberCreates.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noOptions.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("values.sektor", problem, StringComparison.Ordinal);
        Assert.Contains("values.calisanSayisi", problem, StringComparison.Ordinal); // required
        Assert.Equal(new Dictionary<string, string?> { ["sektor"] = "Turizm", ["calisanSayisi"] = "1250", ["sozlesmeYenileme"] = "2027-01-31" }, saved.Values);
        Assert.Equal(HttpStatusCode.Forbidden, viewerWrites.StatusCode);
        Assert.Equal("Turizm", viewerReads.Values["sektor"]);
        Assert.Equal(HttpStatusCode.NotFound, foreignRead.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownRecord.StatusCode);
        Assert.Equal(("sektor", "Faaliyet alanı"), (renamed.Key, renamed.Label));
        Assert.Equal("Turizm", after.Values["sektor"]);
        Assert.False(after.Values.ContainsKey("sozlesmeYenileme"));
        Assert.Empty(otherList);
    }

    [Fact]
    public async Task The_client_list_can_be_filtered_by_a_custom_field_inside_the_agency()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var other = await _factory.CreateAgencyUserClientAsync();
        await CreateFieldAsync(owner.Http, CustomEntityTypes.Client, "Sektör", CustomFieldTypes.Choice, ["E-ticaret", "Turizm"]);
        await CreateFieldAsync(owner.Http, CustomEntityTypes.Client, "Not", CustomFieldTypes.Text);
        await CreateFieldAsync(other.Http, CustomEntityTypes.Client, "Sektör", CustomFieldTypes.Choice, ["Turizm"]);

        var tourism = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Deniz Otel" });
        var shop = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Mağaza" });
        _ = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Boş Kayıt" });
        var foreign = await other.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Yabancı Otel" });
        (await owner.Http.PutJsonAsync($"/api/v1/custom-fields/values/Client/{tourism}", new ValuesRequest(new Dictionary<string, string?> { ["sektor"] = "Turizm", ["not"] = "Yaz sezonu VIP" }))).EnsureSuccessStatusCode();
        (await owner.Http.PutJsonAsync($"/api/v1/custom-fields/values/Client/{shop}", new ValuesRequest(new Dictionary<string, string?> { ["sektor"] = "E-ticaret" }))).EnsureSuccessStatusCode();
        (await other.Http.PutJsonAsync($"/api/v1/custom-fields/values/Client/{foreign}", new ValuesRequest(new Dictionary<string, string?> { ["sektor"] = "Turizm" }))).EnsureSuccessStatusCode();

        var choice = await (await owner.Http.GetPathAsync("/api/v1/clients?fieldKey=sektor&fieldValue=turizm")).ReadAsync<PagedResult<ClientResponse>>();
        var text = await (await owner.Http.GetPathAsync("/api/v1/clients?fieldKey=not&fieldValue=vip")).ReadAsync<PagedResult<ClientResponse>>();
        var unknown = await (await owner.Http.GetPathAsync("/api/v1/clients?fieldKey=yok&fieldValue=x")).ReadAsync<PagedResult<ClientResponse>>();
        var unfiltered = await (await owner.Http.GetPathAsync("/api/v1/clients")).ReadAsync<PagedResult<ClientResponse>>();

        Assert.Equal([tourism], choice.Items.Select(i => i.Id));
        Assert.Equal([tourism], text.Items.Select(i => i.Id));
        Assert.Empty(unknown.Items);
        Assert.Equal(3, unfiltered.Items.Count);
    }

    [Fact]
    public async Task The_project_list_can_be_filtered_by_a_custom_field()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        await CreateFieldAsync(owner.Http, CustomEntityTypes.Project, "Öncelik", CustomFieldTypes.Choice, ["Yüksek", "Düşük"]);
        var clientId = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Proje Müşterisi" });
        var high = await owner.Http.CreateAndReadIdAsync("/api/v1/projects", new { clientId, name = "Acil proje" });
        _ = await owner.Http.CreateAndReadIdAsync("/api/v1/projects", new { clientId, name = "Sakin proje" });
        (await owner.Http.PutJsonAsync($"/api/v1/custom-fields/values/Project/{high}", new ValuesRequest(new Dictionary<string, string?> { ["oncelik"] = "Yüksek" }))).EnsureSuccessStatusCode();

        var filtered = await (await owner.Http.GetPathAsync("/api/v1/projects?fieldKey=oncelik&fieldValue=" + Uri.EscapeDataString("Yüksek"))).ReadAsync<PagedResult<ProjectResponse>>();
        var all = await (await owner.Http.GetPathAsync("/api/v1/projects")).ReadAsync<PagedResult<ProjectResponse>>();

        Assert.Equal([high], filtered.Items.Select(i => i.Id));
        Assert.Equal(2, all.Items.Count);
    }

    [Fact]
    public async Task Deleting_a_record_removes_its_custom_values()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        await CreateFieldAsync(owner.Http, CustomEntityTypes.Client, "Sektör", CustomFieldTypes.Text);
        await CreateFieldAsync(owner.Http, CustomEntityTypes.Task, "Kanal", CustomFieldTypes.Text);
        var client = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Silinecek" });
        var task = await owner.Http.CreateAndReadIdAsync("/api/v1/tasks", NewTask("Silinecek görev", "Todo"));
        (await owner.Http.PutJsonAsync($"/api/v1/custom-fields/values/Client/{client}", new ValuesRequest(new Dictionary<string, string?> { ["sektor"] = "x" }))).EnsureSuccessStatusCode();
        (await owner.Http.PutJsonAsync($"/api/v1/custom-fields/values/Task/{task}", new ValuesRequest(new Dictionary<string, string?> { ["kanal"] = "y" }))).EnsureSuccessStatusCode();

        (await owner.Http.DeletePathAsync($"/api/v1/clients/{client}")).EnsureSuccessStatusCode();
        (await owner.Http.DeletePathAsync($"/api/v1/tasks/{task}")).EnsureSuccessStatusCode();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AgencyHub.Modules.Customization.Infrastructure.CustomizationModuleDbContext>();
        var left = db.Values.IgnoreQueryFilters().Count(v => v.EntityId == client || v.EntityId == task);
        Assert.Equal(0, left);
    }

    [Fact]
    public async Task A_custom_field_column_is_read_for_many_records_inside_the_agency()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var other = await _factory.CreateAgencyUserClientAsync();
        await CreateFieldAsync(owner.Http, CustomEntityTypes.Client, "Sektör", CustomFieldTypes.Choice, ["Turizm", "Gıda"]);
        await CreateFieldAsync(other.Http, CustomEntityTypes.Client, "Sektör", CustomFieldTypes.Choice, ["Turizm"]);
        var a = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "A" });
        var b = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "B" });
        var foreign = await other.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Yabancı" });
        (await owner.Http.PutJsonAsync($"/api/v1/custom-fields/values/Client/{a}", new ValuesRequest(new Dictionary<string, string?> { ["sektor"] = "Turizm" }))).EnsureSuccessStatusCode();
        (await other.Http.PutJsonAsync($"/api/v1/custom-fields/values/Client/{foreign}", new ValuesRequest(new Dictionary<string, string?> { ["sektor"] = "Turizm" }))).EnsureSuccessStatusCode();

        var column = await (await owner.Http.GetPathAsync($"/api/v1/custom-fields/values/Client?key=sektor&ids={a},{b},{foreign}")).ReadAsync<Dictionary<Guid, string>>();
        using var noIds = await owner.Http.GetPathAsync("/api/v1/custom-fields/values/Client?key=sektor&ids=");
        using var tooMany = await owner.Http.GetPathAsync("/api/v1/custom-fields/values/Client?key=sektor&ids=" + string.Join(',', Enumerable.Range(0, 101).Select(_ => Guid.NewGuid())));

        Assert.Equal(new Dictionary<Guid, string> { [a] = "Turizm" }, column);
        Assert.Equal(HttpStatusCode.BadRequest, noIds.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
    }

    [Fact]
    public async Task The_task_list_can_be_filtered_by_a_custom_field()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        await CreateFieldAsync(owner.Http, CustomEntityTypes.Task, "Kanal", CustomFieldTypes.Choice, ["Telefon", "E-posta"]);
        var phone = await owner.Http.CreateAndReadIdAsync("/api/v1/tasks", NewTask("Telefonla ara", "Todo"));
        _ = await owner.Http.CreateAndReadIdAsync("/api/v1/tasks", NewTask("E-posta at", "Todo"));
        (await owner.Http.PutJsonAsync($"/api/v1/custom-fields/values/Task/{phone}", new ValuesRequest(new Dictionary<string, string?> { ["kanal"] = "Telefon" }))).EnsureSuccessStatusCode();

        var filtered = await (await owner.Http.GetPathAsync("/api/v1/tasks?fieldKey=kanal&fieldValue=telefon")).ReadAsync<PagedResult<WorkItemResponse>>();
        var all = await (await owner.Http.GetPathAsync("/api/v1/tasks")).ReadAsync<PagedResult<WorkItemResponse>>();

        Assert.Equal([phone], filtered.Items.Select(i => i.Id));
        Assert.Equal(2, all.Items.Count);
    }
    [Fact]
    public async Task A_public_form_creates_a_lead_and_resists_abuse()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);
        using var other = await _factory.CreateAgencyUserClientAsync();
        using var anonymous = _factory.CreateClient();

        using var memberCreates = await member.Http.PostJsonAsync("/api/v1/forms", RequestForm(publish: true));
        using var badMapping = await owner.Http.PostJsonAsync("/api/v1/forms", RequestForm(publish: true) with { LeadMapping = new LeadMapping("eposta", null, null, null) });
        var form = await (await owner.Http.PostJsonAsync("/api/v1/forms", RequestForm(publish: false))).ReadAsync<FormResponse>();
        var publicPath = $"/api/v1/public/forms/{form.PublicToken}";

        using var unpublished = await anonymous.GetAsync(publicPath, Ct);
        form = await (await owner.Http.PutJsonAsync($"/api/v1/forms/{form.Id}", RequestForm(publish: true))).ReadAsync<FormResponse>();
        var shown = await (await anonymous.GetAsync(publicPath, Ct)).ReadAsync<PublicFormResponse>();
        using var wrongToken = await anonymous.GetAsync($"/api/v1/public/forms/{new string('A', 32)}", Ct);

        using var missing = await PostAsync(anonymous, publicPath, """{"values":{"eposta":"yanlis"}}""");
        var missingProblem = await missing.Content.ReadAsStringAsync(Ct);
        using var bot = await PostAsync(anonymous, publicPath, """{"values":{"adSoyad":"Bot"},"hp":"http://spam.example"}""");
        using var ok = await PostAsync(anonymous, publicPath, """{"values":{"adSoyad":"Deniz Form","eposta":"deniz@ornek.test","talep":"Web sitesi","butce":"40.000","onay":true}}""");
        var okBody = await ok.Content.ReadAsStringAsync(Ct);
        using var notJson = await PostAsync(anonymous, publicPath, "bozuk");
        using var tooLarge = await PostAsync(anonymous, publicPath, $$$"""{"values":{"adSoyad":"{{{new string('x', 40_000)}}}"}}""");

        var submissions = await (await owner.Http.GetPathAsync($"/api/v1/forms/{form.Id}/submissions")).ReadAsync<PagedResult<SubmissionResponse>>();
        var leads = await (await owner.Http.GetPathAsync("/api/v1/crm/leads?search=Deniz")).ReadAsync<PagedResult<LeadResponse>>();
        using var foreignForm = await other.Http.GetPathAsync($"/api/v1/forms/{form.Id}");

        // Per-form hourly cap (4 in this test): 3 more accepted, the next one is refused.
        for (var i = 0; i < 3; i++)
        {
            (await PostAsync(anonymous, publicPath, $$$"""{"values":{"adSoyad":"Kişi {{{i}}}","talep":"Destek","onay":true}}""")).EnsureSuccessStatusCode();
        }

        using var capped = await PostAsync(anonymous, publicPath, """{"values":{"adSoyad":"Fazla","talep":"Destek","onay":true}}""");
        var rotated = await (await owner.Http.PostJsonAsync($"/api/v1/forms/{form.Id}/rotate-link", new { })).ReadAsync<FormResponse>();
        using var oldLink = await anonymous.GetAsync(publicPath, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, memberCreates.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badMapping.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unpublished.StatusCode);
        Assert.Equal(["adSoyad", "eposta", "talep", "butce", "onay"], shown.Fields.Select(f => f.Key));
        Assert.Equal(HttpStatusCode.NotFound, wrongToken.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("values.adSoyad", missingProblem, StringComparison.Ordinal);
        Assert.Contains("values.eposta", missingProblem, StringComparison.Ordinal);
        Assert.Contains("values.onay", missingProblem, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, bot.StatusCode); // looks fine to the bot, nothing stored
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("Talebiniz bize ulaştı", okBody, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, notJson.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        var submission = Assert.Single(submissions.Items);
        Assert.Contains(submission.Answers, a => a.Label == "Bütçe" && a.Value == "40000");
        Assert.Contains(submission.Answers, a => a.Label == "KVKK onayı" && a.Value == "Evet");
        var lead = Assert.Single(leads.Items);
        Assert.Equal((submission.LeadId, "deniz@ornek.test"), ((Guid?)lead.Id, lead.Email));
        Assert.Contains("Talep: Web sitesi", lead.Notes, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, foreignForm.StatusCode);
        Assert.Equal((HttpStatusCode)429, capped.StatusCode);
        Assert.NotEqual(form.PublicToken, rotated.PublicToken);
        Assert.Equal(HttpStatusCode.NotFound, oldLink.StatusCode);
        Assert.Equal(4, rotated.SubmissionCount);
    }

    [Fact]
    public async Task Saved_views_are_personal_unless_an_admin_shares_them()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);
        using var colleague = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);
        using var other = await _factory.CreateAgencyUserClientAsync();
        var state = JsonDocument.Parse("""{"scope":"mine","showClosed":true}""").RootElement;

        var mine = await (await member.Http.PostJsonAsync("/api/v1/saved-views", new SavedViewRequest("tasks", "Benim açık işlerim", state, false))).ReadAsync<SavedViewResponse>();
        using var memberShares = await member.Http.PostJsonAsync("/api/v1/saved-views", new SavedViewRequest("tasks", "Herkese", state, true));
        var shared = await (await owner.Http.PostJsonAsync("/api/v1/saved-views", new SavedViewRequest("tasks", "Ekip: gecikenler", state, true))).ReadAsync<SavedViewResponse>();
        using var badPage = await member.Http.PostJsonAsync("/api/v1/saved-views", new SavedViewRequest("finans", "X", state, false));
        using var notObject = await member.Http.PostJsonAsync("/api/v1/saved-views", new { page = "tasks", name = "X", state = "metin", isShared = false });

        var colleagueSees = await (await colleague.Http.GetPathAsync("/api/v1/saved-views?page=tasks")).ReadAsync<List<SavedViewResponse>>();
        var memberSees = await (await member.Http.GetPathAsync("/api/v1/saved-views?page=tasks")).ReadAsync<List<SavedViewResponse>>();
        var otherSees = await (await other.Http.GetPathAsync("/api/v1/saved-views?page=tasks")).ReadAsync<List<SavedViewResponse>>();
        using var colleagueDeletesShared = await colleague.Http.DeletePathAsync($"/api/v1/saved-views/{shared.Id}");
        using var colleagueDeletesPersonal = await colleague.Http.DeletePathAsync($"/api/v1/saved-views/{mine.Id}");
        using var ownerDeletesShared = await owner.Http.DeletePathAsync($"/api/v1/saved-views/{shared.Id}");

        Assert.Equal(HttpStatusCode.Forbidden, memberShares.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badPage.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, notObject.StatusCode);
        Assert.Equal(["Ekip: gecikenler"], colleagueSees.Select(v => v.Name));
        Assert.False(Assert.Single(colleagueSees).CanDelete);
        Assert.Equal(["Benim açık işlerim", "Ekip: gecikenler"], memberSees.Select(v => v.Name));
        Assert.Equal("mine", memberSees[0].State.GetProperty("scope").GetString());
        Assert.Empty(otherSees);
        Assert.Equal(HttpStatusCode.Forbidden, colleagueDeletesShared.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, colleagueDeletesPersonal.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, ownerDeletesShared.StatusCode);
    }

    [Fact]
    public async Task Workflows_use_form_answers_and_task_custom_fields()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var agencyId = owner.User.AgencyId;
        using var anonymous = _factory.CreateClient();
        var formA = await (await owner.Http.PostJsonAsync("/api/v1/forms", RequestForm(publish: true))).ReadAsync<FormResponse>();
        var formB = await (await owner.Http.PostJsonAsync("/api/v1/forms", RequestForm(publish: true) with { Name = "Başka form" })).ReadAsync<FormResponse>();
        await CreateFieldAsync(owner.Http, CustomEntityTypes.Task, "Sprint", CustomFieldTypes.Choice, ["S1", "S2"]);

        var catalog = await (await owner.Http.GetPathAsync("/api/v1/automation/catalog")).ReadAsync<StudioCatalog>();
        var formFlow = new WorkflowDefinition(
            new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.FormSubmitted, null, null, formA.Id),
            new ConditionGroup(ConditionMatch.All, [new ConditionRule("talep", ConditionOperator.Equals, "Web sitesi")]),
            [new ActionDefinition(AutomationCatalog.TaskAction, new Dictionary<string, string?> { ["title"] = "Talep: {{adSoyad}} ({{formName}})", ["priority"] = "High" })]);
        var taskFlow = new WorkflowDefinition(
            new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.TaskCompleted, null),
            new ConditionGroup(ConditionMatch.All, [new ConditionRule("cfTaskSprint", ConditionOperator.Equals, "S1")]),
            [new ActionDefinition(AutomationCatalog.EmailAction, new Dictionary<string, string?> { ["recipients"] = "Admins", ["subject"] = "Sprint {{cfTaskSprint}} işi bitti: {{taskTitle}}", ["body"] = "Tamam" })]);
        using var noForm = await owner.Http.PostJsonAsync("/api/v1/automation/workflows", new WorkflowRequest("Formsuz", null, formFlow with { Trigger = formFlow.Trigger with { FormId = Guid.NewGuid() } }));
        var formWorkflow = await CreateAndPublishAsync(owner.Http, "Form talebi", formFlow);
        var taskWorkflow = await CreateAndPublishAsync(owner.Http, "Sprint bitti", taskFlow);

        (await PostAsync(anonymous, $"/api/v1/public/forms/{formA.PublicToken}", """{"values":{"adSoyad":"Ece Akış","talep":"Web sitesi","onay":true}}""")).EnsureSuccessStatusCode();
        (await PostAsync(anonymous, $"/api/v1/public/forms/{formB.PublicToken}", """{"values":{"adSoyad":"Başka Kişi","talep":"Web sitesi","onay":true}}""")).EnsureSuccessStatusCode();

        var taskId = await owner.Http.CreateAndReadIdAsync("/api/v1/tasks", NewTask("Sprint görevi", "Todo"));
        (await owner.Http.PutJsonAsync($"/api/v1/custom-fields/values/Task/{taskId}", new ValuesRequest(new Dictionary<string, string?> { ["sprint"] = "S1" }))).EnsureSuccessStatusCode();
        (await owner.Http.PutJsonAsync($"/api/v1/tasks/{taskId}", NewTask("Sprint görevi", "Done"))).EnsureSuccessStatusCode();
        await RunEngineAsync(agencyId);

        var formRuns = (await (await owner.Http.GetPathAsync($"/api/v1/automation/workflows/{formWorkflow.Id}/runs")).ReadAsync<PagedResult<RunResponse>>()).Items;
        var taskRuns = (await (await owner.Http.GetPathAsync($"/api/v1/automation/workflows/{taskWorkflow.Id}/runs")).ReadAsync<PagedResult<RunResponse>>()).Items;
        var tasks = await (await owner.Http.GetPathAsync("/api/v1/tasks?search=Talep")).ReadAsync<PagedResult<WorkItemResponse>>();

        Assert.Contains(catalog.Events, e => e.Type == AutomationEventTypes.FormSubmitted);
        Assert.Equal(["Başka form", "Müşteri talep formu"], catalog.Forms.Select(f => f.Name).Order());
        Assert.Contains(catalog.EventFields[AutomationEventTypes.TaskCompleted], f => f.Key == "cfTaskSprint" && f.Label == "Görev › Sprint");
        Assert.Equal(HttpStatusCode.BadRequest, noForm.StatusCode);
        Assert.Equal(RunStatus.Succeeded, Assert.Single(formRuns).Status); // form B did not start it
        Assert.Equal("Talep: Ece Akış (Müşteri talep formu)", Assert.Single(tasks.Items).Title);
        Assert.Equal(RunStatus.Succeeded, Assert.Single(taskRuns).Status);
        Assert.Contains(_mail.Sent, m => m.Subject == "Sprint S1 işi bitti: Sprint görevi");
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    private static FormRequest RequestForm(bool publish) => new(
        "Müşteri talep formu",
        "Projeniz için bize yazın.",
        [
            new FormFieldDefinition("adSoyad", "Ad soyad", CustomFieldTypes.Text, true, null, null),
            new FormFieldDefinition("eposta", "E-posta", CustomFieldTypes.Email, false, null, "ornek@firma.com"),
            new FormFieldDefinition("", "Talep", CustomFieldTypes.Choice, false, ["Web sitesi", "Destek"], null),
            new FormFieldDefinition("butce", "Bütçe", CustomFieldTypes.Number, false, null, null),
            new FormFieldDefinition("onay", "KVKK onayı", CustomFieldTypes.Checkbox, true, null, null),
        ],
        "Talebiniz bize ulaştı, teşekkürler.",
        true,
        new LeadMapping("adSoyad", "eposta", null, null),
        publish);

    private static async Task<FieldDefinitionResponse> CreateFieldAsync(HttpClient http, string entityType, string label, string type, IReadOnlyList<string>? options = null, bool required = false) =>
        await (await http.PostJsonAsync("/api/v1/custom-fields", new FieldDefinitionRequest(entityType, label, type, options, required, null))).ReadAsync<FieldDefinitionResponse>();

    private static async Task<HttpResponseMessage> PostAsync(HttpClient http, string path, string json) =>
        await http.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"), Ct);

    private static async Task<WorkflowDetail> CreateAndPublishAsync(HttpClient http, string name, WorkflowDefinition definition)
    {
        var created = await (await http.PostJsonAsync("/api/v1/automation/workflows", new WorkflowRequest(name, null, definition))).ReadAsync<WorkflowDetail>();
        return await (await http.PostJsonAsync($"/api/v1/automation/workflows/{created.Id}/publish", new { })).ReadAsync<WorkflowDetail>();
    }

    private static object NewTask(string title, string status) => new
    {
        title,
        description = (string?)null,
        type = "Task",
        status,
        priority = "Medium",
        assigneeUserId = (Guid?)null,
        dueDate = (DateOnly?)null,
        projectId = (Guid?)null,
        websiteId = (Guid?)null,
        estimatedHours = (decimal?)null,
        cost = (decimal?)null,
    };

    private async Task RunEngineAsync(Guid agencyId)
    {
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        await scope.ServiceProvider.GetRequiredService<WorkflowEngine>().RunPendingAsync(Ct);
    }
}
