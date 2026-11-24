using System.Net;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Crm.Application;
using AgencyHub.Modules.Crm.Domain;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.SharedKernel.Pagination;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Api.IntegrationTests.Crm;

public sealed class CrmApiTests : IDisposable
{
    private readonly ApiFactory _factory;

    public CrmApiTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(database.ConnectionString);
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Converting_a_lead_creates_client_contact_and_opportunity_and_keeps_the_history()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var lead = await (await owner.Http.PostJsonAsync("/api/v1/crm/leads", NewLead("Ayşe Yılmaz", "Örnek Yapı A.Ş.", 120_000m)))
            .ReadAsync<LeadResponse>();
        await owner.Http.CreateAndReadIdAsync("/api/v1/crm/activities", NewActivity("İlk arama", leadId: lead.Id, completed: true));

        var converted = await (await owner.Http.PostJsonAsync($"/api/v1/crm/leads/{lead.Id}/convert", new ConvertLeadRequest(null, true, null, null)))
            .ReadAsync<ConvertLeadResponse>();

        var overview = await (await owner.Http.GetPathAsync($"/api/v1/crm/clients/{converted.ClientId}/overview")).ReadAsync<ClientOverviewResponse>();
        var leadAfter = await (await owner.Http.GetPathAsync($"/api/v1/crm/leads/{lead.Id}")).ReadAsync<LeadResponse>();
        using var convertAgain = await owner.Http.PostJsonAsync($"/api/v1/crm/leads/{lead.Id}/convert", new ConvertLeadRequest(null, false, null, null));
        var openLeads = await (await owner.Http.GetPathAsync("/api/v1/crm/leads")).ReadAsync<PagedResult<LeadResponse>>();

        Assert.Equal("Örnek Yapı A.Ş.", overview.Name);
        var contact = Assert.Single(overview.Contacts);
        Assert.Equal(("Ayşe Yılmaz", true), (contact.FullName, contact.IsPrimary));
        var opportunity = Assert.Single(overview.Opportunities);
        Assert.Equal((120_000m, OpportunityStage.Discovery, 12_000m), (opportunity.Amount, opportunity.Stage, opportunity.WeightedAmount));
        Assert.Equal("İlk arama", Assert.Single(overview.RecentActivities).Subject); // lead history moved to the client
        Assert.Equal(new MoneyTotal("TRY", 120_000m), Assert.Single(overview.OpenPipeline));
        Assert.Equal((LeadStatus.Converted, converted.ClientId, converted.OpportunityId), (leadAfter.Status, leadAfter.ConvertedClientId, leadAfter.ConvertedOpportunityId));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, convertAgain.StatusCode);
        Assert.Empty(openLeads.Items); // converted leads are hidden by default
    }

    [Fact]
    public async Task Pipeline_moves_stages_logs_changes_and_requires_a_reason_to_lose()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Müşteri " + Guid.NewGuid().ToString("N")[..6] });
        var big = await owner.Http.CreateAndReadIdAsync("/api/v1/crm/opportunities", NewOpportunity(clientId, "Kurumsal site", 200_000m));
        var small = await owner.Http.CreateAndReadIdAsync("/api/v1/crm/opportunities", NewOpportunity(clientId, "SEO paketi", 1_000m, "USD"));

        var proposal = await (await owner.Http.PostJsonAsync($"/api/v1/crm/opportunities/{big}/stage", new StageRequest(OpportunityStage.Proposal, null)))
            .ReadAsync<OpportunityResponse>();
        using var loseWithoutReason = await owner.Http.PostJsonAsync($"/api/v1/crm/opportunities/{small}/stage", new StageRequest(OpportunityStage.Lost, null));
        var pipeline = await (await owner.Http.GetPathAsync("/api/v1/crm/pipeline")).ReadAsync<PipelineResponse>();

        Assert.Equal(50, proposal.Probability);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, loseWithoutReason.StatusCode);
        Assert.Equal(1, pipeline.Stages.Single(s => s.Stage == OpportunityStage.Proposal).Count);
        Assert.Equal([new MoneyTotal("TRY", 200_000m), new MoneyTotal("USD", 1_000m)], pipeline.OpenAmount); // never summed across currencies
        Assert.Equal([new MoneyTotal("TRY", 100_000m), new MoneyTotal("USD", 100m)], pipeline.WeightedAmount);

        (await owner.Http.PostJsonAsync($"/api/v1/crm/opportunities/{big}/stage", new StageRequest(OpportunityStage.Won, null))).EnsureSuccessStatusCode();
        (await owner.Http.PostJsonAsync($"/api/v1/crm/opportunities/{small}/stage", new StageRequest(OpportunityStage.Lost, "Bütçe yok"))).EnsureSuccessStatusCode();
        var after = await (await owner.Http.GetPathAsync("/api/v1/crm/pipeline")).ReadAsync<PipelineResponse>();
        var log = await (await owner.Http.GetPathAsync($"/api/v1/crm/activities?opportunityId={big}")).ReadAsync<PagedResult<ActivityResponse>>();
        using var deleteWon = await owner.Http.DeletePathAsync($"/api/v1/crm/opportunities/{big}");
        using var deleteClient = await owner.Http.DeletePathAsync($"/api/v1/clients/{clientId}");

        Assert.Empty(after.OpenAmount);
        Assert.Equal((1, 1, 50), (after.WonThisMonth, after.LostThisMonth, after.WinRatePercent));
        Assert.Equal(new MoneyTotal("TRY", 200_000m), Assert.Single(after.WonAmountThisMonth));
        Assert.Equal(2, log.TotalCount); // Discovery → Proposal → Won
        Assert.Contains(log.Items, a => a.Subject.Contains("Kazanıldı", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Conflict, deleteWon.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, deleteClient.StatusCode); // the CRM history blocks deleting the client
    }

    [Fact]
    public async Task Activities_are_filtered_by_view_and_completed()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Müşteri " + Guid.NewGuid().ToString("N")[..6] });
        var overdue = await owner.Http.CreateAndReadIdAsync("/api/v1/crm/activities", NewActivity("Teklifi takip et", clientId: clientId, due: DateTimeOffset.UtcNow.AddDays(-1)));
        await owner.Http.CreateAndReadIdAsync("/api/v1/crm/activities", NewActivity("Toplantı", clientId: clientId, due: DateTimeOffset.UtcNow.AddDays(3)));
        await owner.Http.CreateAndReadIdAsync("/api/v1/crm/activities", NewActivity("Not", clientId: clientId));

        var overdueList = await (await owner.Http.GetPathAsync("/api/v1/crm/activities?view=overdue")).ReadAsync<PagedResult<ActivityResponse>>();
        var upcoming = await (await owner.Http.GetPathAsync("/api/v1/crm/activities?view=upcoming")).ReadAsync<PagedResult<ActivityResponse>>();
        var all = await (await owner.Http.GetPathAsync($"/api/v1/crm/activities?clientId={clientId}")).ReadAsync<PagedResult<ActivityResponse>>();
        var summary = await (await owner.Http.GetPathAsync("/api/v1/crm/summary")).ReadAsync<CrmSummaryResponse>();
        using var unknownView = await owner.Http.GetPathAsync("/api/v1/crm/activities?view=drop");
        using var unlinked = await owner.Http.PostJsonAsync("/api/v1/crm/activities", NewActivity("Bağlantısız"));

        var item = Assert.Single(overdueList.Items);
        Assert.True(item.IsOverdue);
        Assert.Equal("Toplantı", Assert.Single(upcoming.Items).Subject);
        Assert.Equal(3, all.TotalCount);
        Assert.Equal((1, 2), (summary.OverdueActivities, summary.MyOpenActivities));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknownView.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unlinked.StatusCode);
        var overview = await (await owner.Http.GetPathAsync($"/api/v1/crm/clients/{clientId}/overview")).ReadAsync<ClientOverviewResponse>();
        Assert.Equal(2, overview.OpenActivities.Count);
        Assert.Equal("Not", Assert.Single(overview.RecentActivities).Subject); // planned follow-ups are not history yet

        var done = await (await owner.Http.PostJsonAsync($"/api/v1/crm/activities/{overdue}/complete", new { })).ReadAsync<ActivityResponse>();
        var overdueAfter = await (await owner.Http.GetPathAsync("/api/v1/crm/activities?view=overdue")).ReadAsync<PagedResult<ActivityResponse>>();
        Assert.NotNull(done.CompletedAtUtc);
        Assert.Empty(overdueAfter.Items);
    }

    [Fact]
    public async Task Contacts_keep_a_single_primary_and_deleting_one_unlinks_activities()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Müşteri " + Guid.NewGuid().ToString("N")[..6] });
        var first = await owner.Http.CreateAndReadIdAsync("/api/v1/crm/contacts", new ContactRequest(clientId, "Ali Veli", "Genel Müdür", "ali@ornek.com", "+90 532 000 00 00", true, null));
        var second = await owner.Http.CreateAndReadIdAsync("/api/v1/crm/contacts", new ContactRequest(clientId, "Ayşe Kaya", "Pazarlama", null, null, true, null));
        var activity = await (await owner.Http.PostJsonAsync("/api/v1/crm/activities", NewActivity("Görüşme", clientId: clientId, contactId: first)))
            .ReadAsync<ActivityResponse>();

        var contacts = await (await owner.Http.GetPathAsync($"/api/v1/crm/clients/{clientId}/contacts")).ReadAsync<List<ContactResponse>>();
        Assert.Equal([(second, true), (first, false)], contacts.Select(c => (c.Id, c.IsPrimary)));
        Assert.Equal("Ali Veli", activity.ContactName);

        using var badPhone = await owner.Http.PostJsonAsync("/api/v1/crm/contacts", new ContactRequest(clientId, "X", null, null, "<script>", false, null));
        (await owner.Http.DeletePathAsync($"/api/v1/crm/contacts/{first}")).EnsureSuccessStatusCode();
        var log = await (await owner.Http.GetPathAsync($"/api/v1/crm/activities?clientId={clientId}")).ReadAsync<PagedResult<ActivityResponse>>();

        Assert.Equal(HttpStatusCode.BadRequest, badPhone.StatusCode);
        Assert.Null(Assert.Single(log.Items).ContactId);
    }

    [Fact]
    public async Task Viewers_read_only_members_cannot_delete_and_owners_must_be_editing_members()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);
        using var viewer = await _factory.CreateAgencyUserClientAsync(AgencyRole.Viewer, owner.User.AgencyId);
        var leadId = await member.Http.CreateAndReadIdAsync("/api/v1/crm/leads", NewLead("Mehmet", null, null));

        using var viewerCreate = await viewer.Http.PostJsonAsync("/api/v1/crm/leads", NewLead("x", null, null));
        using var viewerList = await viewer.Http.GetPathAsync("/api/v1/crm/leads");
        using var memberDelete = await member.Http.DeletePathAsync($"/api/v1/crm/leads/{leadId}");
        using var toViewer = await owner.Http.PostJsonAsync("/api/v1/crm/leads", NewLead("x", null, null) with { OwnerUserId = viewer.User.UserId });
        using var closeViaUpdate = await owner.Http.PutJsonAsync($"/api/v1/crm/leads/{leadId}", NewLead("Mehmet", null, null) with { Status = LeadStatus.Converted });
        var users = await (await owner.Http.GetPathAsync("/api/v1/crm/users")).ReadAsync<List<AssignableUser>>();
        using var ownerDelete = await owner.Http.DeletePathAsync($"/api/v1/crm/leads/{leadId}");

        Assert.Equal(HttpStatusCode.Forbidden, viewerCreate.StatusCode);
        Assert.Equal(HttpStatusCode.OK, viewerList.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, memberDelete.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, toViewer.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, closeViaUpdate.StatusCode);
        Assert.Equal(2, users.Count); // owner + member, not the viewer
        Assert.Equal(HttpStatusCode.NoContent, ownerDelete.StatusCode);
    }

    [Fact]
    public async Task Lost_leads_can_be_reopened()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var leadId = await owner.Http.CreateAndReadIdAsync("/api/v1/crm/leads", NewLead("Zeynep", "Kafe", 5_000m));

        using var noReason = await owner.Http.PostJsonAsync($"/api/v1/crm/leads/{leadId}/lose", new ReasonRequest(""));
        var lost = await (await owner.Http.PostJsonAsync($"/api/v1/crm/leads/{leadId}/lose", new ReasonRequest("Fiyat yüksek"))).ReadAsync<LeadResponse>();
        using var editLost = await owner.Http.PutJsonAsync($"/api/v1/crm/leads/{leadId}", NewLead("Zeynep", "Kafe", 5_000m));
        var reopened = await (await owner.Http.PostJsonAsync($"/api/v1/crm/leads/{leadId}/reopen", new { })).ReadAsync<LeadResponse>();
        using var reopenOpen = await owner.Http.PostJsonAsync($"/api/v1/crm/leads/{leadId}/reopen", new { });

        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Equal((LeadStatus.Lost, "Fiyat yüksek"), (lost.Status, lost.LostReason));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, editLost.StatusCode);
        Assert.Equal((LeadStatus.Contacted, null), (reopened.Status, reopened.LostReason));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reopenOpen.StatusCode);
    }

    [Fact]
    public async Task Another_agency_cannot_see_change_or_link_foreign_crm_data()
    {
        using var agencyA = await _factory.CreateAgencyUserClientAsync();
        using var agencyB = await _factory.CreateAgencyUserClientAsync();
        var clientOfA = await agencyA.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "A müşterisi" });
        var leadOfA = await agencyA.Http.CreateAndReadIdAsync("/api/v1/crm/leads", NewLead("A adayı", null, null));
        var oppOfA = await agencyA.Http.CreateAndReadIdAsync("/api/v1/crm/opportunities", NewOpportunity(clientOfA, "A fırsatı", 10m));
        var contactOfA = await agencyA.Http.CreateAndReadIdAsync("/api/v1/crm/contacts", new ContactRequest(clientOfA, "Kişi", null, null, null, false, null));

        using var getLead = await agencyB.Http.GetPathAsync($"/api/v1/crm/leads/{leadOfA}");
        using var convert = await agencyB.Http.PostJsonAsync($"/api/v1/crm/leads/{leadOfA}/convert", new ConvertLeadRequest(null, false, null, null));
        using var stage = await agencyB.Http.PostJsonAsync($"/api/v1/crm/opportunities/{oppOfA}/stage", new StageRequest(OpportunityStage.Won, null));
        using var overview = await agencyB.Http.GetPathAsync($"/api/v1/crm/clients/{clientOfA}/overview");
        using var oppOnForeignClient = await agencyB.Http.PostJsonAsync("/api/v1/crm/opportunities", NewOpportunity(clientOfA, "x", 1m));
        using var activityOnForeign = await agencyB.Http.PostJsonAsync("/api/v1/crm/activities", NewActivity("x", opportunityId: oppOfA));
        using var deleteContact = await agencyB.Http.DeletePathAsync($"/api/v1/crm/contacts/{contactOfA}");
        var ownLead = await agencyB.Http.CreateAndReadIdAsync("/api/v1/crm/leads", NewLead("B adayı", null, null));
        using var convertIntoForeign = await agencyB.Http.PostJsonAsync($"/api/v1/crm/leads/{ownLead}/convert", new ConvertLeadRequest(clientOfA, false, null, null));
        var pipelineOfB = await (await agencyB.Http.GetPathAsync("/api/v1/crm/pipeline")).ReadAsync<PipelineResponse>();

        Assert.Equal(HttpStatusCode.NotFound, getLead.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, convert.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, stage.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, overview.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, oppOnForeignClient.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, activityOnForeign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deleteContact.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, convertIntoForeign.StatusCode);
        Assert.All(pipelineOfB.Stages, s => Assert.Equal(0, s.Count));
    }

    [Fact]
    public async Task Client_overview_shows_projects_websites_and_open_actions()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var clientId = await owner.Http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Müşteri " + Guid.NewGuid().ToString("N")[..6] });
        var projectId = await owner.Http.CreateAndReadIdAsync("/api/v1/projects", new { clientId, name = "Bakım" });
        var websiteId = await owner.Http.CreateAndReadIdAsync("/api/v1/websites", new { projectId, url = $"https://site-{Guid.NewGuid():N}.example" });

        using (var scope = _factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(owner.User.AgencyId);
            await scope.ServiceProvider.GetRequiredService<IFindingSink>().SyncAsync(
                websiteId,
                "ssl",
                [
                    new Finding("ssl.expired", FindingSeverity.Critical, "SSL bitti", "dün", "Yenileyin.", null),
                    new Finding("ssl.chain", FindingSeverity.Low, "Zincir", "x", "y", null),
                ],
                TestContext.Current.CancellationToken);
        }

        var overview = await (await owner.Http.GetPathAsync($"/api/v1/crm/clients/{clientId}/overview")).ReadAsync<ClientOverviewResponse>();

        var project = Assert.Single(overview.Projects);
        Assert.Equal(("Bakım", "Active"), (project.Name, project.Status));
        var site = Assert.Single(project.Websites);
        Assert.Equal((websiteId, 2, 1), (site.Id, site.OpenActions, site.CriticalOrHighActions));
    }

    private static LeadRequest NewLead(string name, string? company, decimal? value) =>
        new(name, company, null, null, LeadSource.Website, LeadStatus.New, null, value, null);

    private static OpportunityRequest NewOpportunity(Guid clientId, string title, decimal amount, string? currency = null) =>
        new(clientId, title, amount, currency, null, null, null, null);

    private static ActivityRequest NewActivity(string subject, Guid? leadId = null, Guid? opportunityId = null, Guid? clientId = null, Guid? contactId = null, DateTimeOffset? due = null, bool completed = false) =>
        new(ActivityType.Call, subject, null, due, completed, null, leadId, opportunityId, clientId, contactId);
}
