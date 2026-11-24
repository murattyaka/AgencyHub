using System.Net;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Modules.Actions.Application;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Monitoring.Application;
using AgencyHub.Modules.Monitoring.Domain;
using AgencyHub.Modules.Monitoring.Infrastructure;
using AgencyHub.SharedKernel.Pagination;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Api.IntegrationTests.Monitoring;

public sealed class MonitoringApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public MonitoringApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Sites_overview_and_checks_reflect_recorded_monitoring_data()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var websiteId = await SeedSiteAsync(owner.User.AgencyId, upChecks: 3, downChecks: 1);

        var sites = await (await owner.Http.GetPathAsync("/api/v1/monitoring/sites")).ReadAsync<List<MonitoredSiteResponse>>();
        var overview = await (await owner.Http.GetPathAsync("/api/v1/monitoring/overview")).ReadAsync<MonitoringOverviewResponse>();
        var checks = await (await owner.Http.GetPathAsync($"/api/v1/monitoring/sites/{websiteId}/checks?hours=24")).ReadAsync<List<CheckPoint>>();

        var site = Assert.Single(sites);
        Assert.Equal(websiteId, site.WebsiteId);
        Assert.Equal(75, site.Uptime24hPercent);
        Assert.Equal(1, overview.MonitoredSites);
        Assert.Equal(75, overview.Uptime30dPercent);
        Assert.Equal(4, checks.Count);
    }

    [Fact]
    public async Task Another_agency_cannot_see_or_trigger_checks_for_foreign_sites()
    {
        using var agencyA = await _factory.CreateAgencyUserClientAsync();
        using var agencyB = await _factory.CreateAgencyUserClientAsync();
        var websiteOfA = await SeedSiteAsync(agencyA.User.AgencyId, upChecks: 1, downChecks: 0);

        var sitesOfB = await (await agencyB.Http.GetPathAsync("/api/v1/monitoring/sites")).ReadAsync<List<MonitoredSiteResponse>>();
        using var checks = await agencyB.Http.GetPathAsync($"/api/v1/monitoring/sites/{websiteOfA}/checks");
        using var checkNow = await agencyB.Http.PostJsonAsync($"/api/v1/monitoring/sites/{websiteOfA}/check-now", new { });

        Assert.Empty(sitesOfB);
        Assert.Equal(HttpStatusCode.NotFound, checks.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, checkNow.StatusCode);
    }

    [Fact]
    public async Task Check_now_requires_editor_role()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var viewer = await _factory.CreateAgencyUserClientAsync(AgencyRole.Viewer, owner.User.AgencyId);
        var websiteId = await SeedSiteAsync(owner.User.AgencyId, upChecks: 1, downChecks: 0);

        using var asViewer = await viewer.Http.PostJsonAsync($"/api/v1/monitoring/sites/{websiteId}/check-now", new { });
        using var asOwner = await owner.Http.PostJsonAsync($"/api/v1/monitoring/sites/{websiteId}/check-now", new { });

        Assert.Equal(HttpStatusCode.Forbidden, asViewer.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, asOwner.StatusCode);
    }

    [Fact]
    public async Task Action_center_lists_summarises_and_updates_findings_per_agency()
    {
        using var agencyA = await _factory.CreateAgencyUserClientAsync();
        using var agencyB = await _factory.CreateAgencyUserClientAsync();
        var websiteId = Guid.NewGuid();
        // Reported in "wrong" order on purpose; Low vs Medium catches alphabetical sorting of the text column.
        await ReportFindingsAsync(agencyA.User.AgencyId, websiteId,
            new Finding("headers.referrer", FindingSeverity.Low, "Referrer-Policy eksik", "Başlık yok", "Ekleyin"),
            new Finding("headers.csp", FindingSeverity.Medium, "CSP eksik", "Başlık yok", "CSP ekleyin"),
            new Finding("ssl.no-https", FindingSeverity.High, "HTTPS yok", "HTTP", "Sertifika kurun"),
            new Finding("ssl.expiring", FindingSeverity.Critical, "SSL bitiyor", "5 gün kaldı", "Yenileyin"));

        var list = await (await agencyA.Http.GetPathAsync("/api/v1/actions?onlyOpen=true")).ReadAsync<PagedResult<ActionItemResponse>>();
        var summary = await (await agencyA.Http.GetPathAsync("/api/v1/actions/summary")).ReadAsync<ActionSummaryResponse>();
        var listOfB = await (await agencyB.Http.GetPathAsync("/api/v1/actions")).ReadAsync<PagedResult<ActionItemResponse>>();

        Assert.Equal(["ssl.expiring", "ssl.no-https", "headers.csp", "headers.referrer"], list.Items.Select(a => a.RuleKey)); // most severe first
        Assert.Equal(4, summary.Open);
        Assert.Equal(1, summary.Critical);
        Assert.Equal(0, listOfB.TotalCount);

        var actionId = list.Items[0].Id;
        using var foreignUpdate = await agencyB.Http.PutJsonAsync($"/api/v1/actions/{actionId}/status", new { status = "Dismissed" });
        using var update = await agencyA.Http.PutJsonAsync($"/api/v1/actions/{actionId}/status", new { status = "InProgress" });

        Assert.Equal(HttpStatusCode.NotFound, foreignUpdate.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
    }

    [Fact]
    public async Task Fixed_findings_are_resolved_automatically_and_reappearing_ones_open_a_new_action()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var websiteId = Guid.NewGuid();
        var csp = new Finding("headers.csp", FindingSeverity.Medium, "CSP eksik", "Başlık yok", "CSP ekleyin");

        await ReportFindingsAsync(owner.User.AgencyId, websiteId, csp);
        await ReportFindingsAsync(owner.User.AgencyId, websiteId, csp); // detected again: same action
        await ReportFindingsAsync(owner.User.AgencyId, websiteId);      // fixed: auto-resolved
        await ReportFindingsAsync(owner.User.AgencyId, websiteId, csp); // regression: new action

        var all = await (await owner.Http.GetPathAsync("/api/v1/actions")).ReadAsync<PagedResult<ActionItemResponse>>();

        Assert.Equal(2, all.TotalCount);
        Assert.Single(all.Items, a => a.Status.ToString() == "Open");
        Assert.Single(all.Items, a => a.Status.ToString() == "Resolved" && a.ResolvedAutomatically);
    }

    [Theory]
    [InlineData("/api/v1/monitoring/overview")]
    [InlineData("/api/v1/monitoring/sites")]
    [InlineData("/api/v1/actions")]
    public async Task Anonymous_callers_get_401(string path)
    {
        using var http = _factory.CreateHttpsClient();

        using var response = await http.GetPathAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private async Task<Guid> SeedSiteAsync(Guid agencyId, int upChecks, int downChecks)
    {
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<MonitoringModuleDbContext>();
        var websiteId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var site = new MonitoredSite(websiteId, "Örnek site", "https://ornek.example", "ornek.example", 300, now);
        db.Sites.Add(site);

        for (var i = 0; i < upChecks + downChecks; i++)
        {
            var up = i < upChecks;
            var outcome = new CheckOutcome(up, up ? 200 : 503, 100 + i, up ? CheckFailure.None : CheckFailure.HttpError);
            site.RecordCheck(outcome, now.AddMinutes(-10 + i));
            db.Checks.Add(new CheckResult(site.Id, outcome, now.AddMinutes(-10 + i)));
        }

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return websiteId;
    }

    private async Task ReportFindingsAsync(Guid agencyId, Guid websiteId, params Finding[] findings)
    {
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        await scope.ServiceProvider.GetRequiredService<IFindingSink>().SyncAsync(websiteId, "test", findings, TestContext.Current.CancellationToken);
    }
}
