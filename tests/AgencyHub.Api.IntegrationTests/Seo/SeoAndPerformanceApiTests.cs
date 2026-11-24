using System.Net;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Performance.Application;
using AgencyHub.Modules.Performance.Domain;
using AgencyHub.Modules.Performance.Infrastructure;
using AgencyHub.Modules.Seo.Application;
using AgencyHub.Modules.Seo.Domain;
using AgencyHub.Modules.Seo.Infrastructure;
using AgencyHub.SharedKernel.Pagination;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Api.IntegrationTests.Seo;

public sealed class SeoAndPerformanceApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public SeoAndPerformanceApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Seo_endpoints_return_the_current_crawl_of_the_callers_agency()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var websiteId = await SeedCrawlAsync(owner.User.AgencyId);

        var overview = await (await owner.Http.GetPathAsync("/api/v1/seo/overview")).ReadAsync<SeoOverviewResponse>();
        var sites = await (await owner.Http.GetPathAsync("/api/v1/seo/sites")).ReadAsync<List<SeoSiteResponse>>();
        var issues = await (await owner.Http.GetPathAsync($"/api/v1/seo/sites/{websiteId}/issues?category=content")).ReadAsync<List<SeoIssueResponse>>();
        var pages = await (await owner.Http.GetPathAsync($"/api/v1/seo/sites/{websiteId}/pages?onlyWithIssues=true")).ReadAsync<PagedResult<SeoPageResponse>>();

        Assert.Equal(1, overview.CrawledSites);
        var site = Assert.Single(sites);
        Assert.Equal(CrawlStatus.Completed, site.Current!.Status);
        Assert.Equal(site.Current.SeoScore, overview.AverageSeoScore);
        Assert.Equal("content.thin", Assert.Single(issues).RuleKey);
        Assert.Equal(2, pages.TotalCount);
    }

    [Fact]
    public async Task Another_agency_cannot_read_or_trigger_seo_and_performance_of_foreign_sites()
    {
        using var agencyA = await _factory.CreateAgencyUserClientAsync();
        using var agencyB = await _factory.CreateAgencyUserClientAsync();
        var websiteOfA = await SeedCrawlAsync(agencyA.User.AgencyId);
        await SeedPerformanceAsync(agencyA.User.AgencyId, websiteOfA);

        var seoSitesOfB = await (await agencyB.Http.GetPathAsync("/api/v1/seo/sites")).ReadAsync<List<SeoSiteResponse>>();
        var perfSitesOfB = await (await agencyB.Http.GetPathAsync("/api/v1/performance/sites")).ReadAsync<List<PerformanceSiteResponse>>();
        using var issues = await agencyB.Http.GetPathAsync($"/api/v1/seo/sites/{websiteOfA}/issues");
        using var pages = await agencyB.Http.GetPathAsync($"/api/v1/seo/sites/{websiteOfA}/pages");
        using var history = await agencyB.Http.GetPathAsync($"/api/v1/performance/sites/{websiteOfA}/history");
        using var crawlNow = await agencyB.Http.PostJsonAsync($"/api/v1/seo/sites/{websiteOfA}/crawl-now", new { });
        using var runNow = await agencyB.Http.PostJsonAsync($"/api/v1/performance/sites/{websiteOfA}/run-now", new { });

        Assert.Empty(seoSitesOfB);
        Assert.Empty(perfSitesOfB);
        Assert.Equal(HttpStatusCode.NotFound, issues.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, pages.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, history.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, crawlNow.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, runNow.StatusCode);
    }

    [Fact]
    public async Task Performance_endpoints_summarise_latest_runs_and_core_web_vitals()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var websiteId = Guid.NewGuid();
        await SeedPerformanceAsync(owner.User.AgencyId, websiteId);

        var overview = await (await owner.Http.GetPathAsync("/api/v1/performance/overview")).ReadAsync<PerformanceOverviewResponse>();
        var site = Assert.Single(await (await owner.Http.GetPathAsync("/api/v1/performance/sites")).ReadAsync<List<PerformanceSiteResponse>>());
        var history = await (await owner.Http.GetPathAsync($"/api/v1/performance/sites/{websiteId}/history?days=30")).ReadAsync<List<ScorePoint>>();

        Assert.Equal(1, overview.TestedSites);
        Assert.Equal(42, overview.AverageMobileScore);
        Assert.Equal(88, overview.AverageDesktopScore);
        Assert.Equal(new VitalsSummary(0, 0, 1), overview.Lcp);   // field LCP 4.5 s → poor
        Assert.Equal(new VitalsSummary(1, 0, 0), overview.Cls);
        Assert.Equal(42, site.Mobile!.Score);
        Assert.Equal("Görselleri sıkıştırın", Assert.Single(site.Mobile.Opportunities).Title);
        Assert.Null(site.LastFailure);
        Assert.Equal(2, history.Count);
    }

    [Fact]
    public async Task Crawl_now_and_run_now_require_editor_role()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var viewer = await _factory.CreateAgencyUserClientAsync(AgencyRole.Viewer, owner.User.AgencyId);
        var websiteId = await SeedCrawlAsync(owner.User.AgencyId);
        await SeedPerformanceAsync(owner.User.AgencyId, websiteId);

        using var crawlAsViewer = await viewer.Http.PostJsonAsync($"/api/v1/seo/sites/{websiteId}/crawl-now", new { });
        using var runAsViewer = await viewer.Http.PostJsonAsync($"/api/v1/performance/sites/{websiteId}/run-now", new { });
        using var crawlAsOwner = await owner.Http.PostJsonAsync($"/api/v1/seo/sites/{websiteId}/crawl-now", new { });
        using var runAsOwner = await owner.Http.PostJsonAsync($"/api/v1/performance/sites/{websiteId}/run-now", new { });

        Assert.Equal(HttpStatusCode.Forbidden, crawlAsViewer.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, runAsViewer.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, crawlAsOwner.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, runAsOwner.StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/seo/overview")]
    [InlineData("/api/v1/seo/sites")]
    [InlineData("/api/v1/performance/overview")]
    [InlineData("/api/v1/performance/sites")]
    public async Task Anonymous_callers_get_401(string path)
    {
        using var http = _factory.CreateHttpsClient();

        using var response = await http.GetPathAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private async Task<Guid> SeedCrawlAsync(Guid agencyId)
    {
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<SeoModuleDbContext>();
        var websiteId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        var site = new SeoSite(websiteId, "Örnek site", "https://ornek.example/", now);
        db.Sites.Add(site);
        var crawl = new SeoCrawl(websiteId, now);
        db.Crawls.Add(crawl);

        var pages = new[]
        {
            TestPages.Good("https://ornek.example/", depth: 0),
            TestPages.Good("https://ornek.example/hakkinda", depth: 1) with { WordCount = 40, ContentHash = "A" },
        };
        var summary = SeoRules.Evaluate(pages, new SiteFacts("https://ornek.example/", true, false, 0, true));
        foreach (var facts in pages)
        {
            db.Pages.Add(new SeoPage(crawl.Id, facts) { IssueCount = 1 });
        }

        foreach (var issue in summary.Issues)
        {
            db.Issues.Add(new SeoIssue(crawl.Id, websiteId, issue));
        }

        crawl.Complete(summary, now);
        site.CrawlCompleted(crawl.Id, now, TimeSpan.FromDays(7));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return websiteId;
    }

    private async Task SeedPerformanceAsync(Guid agencyId, Guid websiteId)
    {
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<PerformanceModuleDbContext>();
        var now = DateTimeOffset.UtcNow;

        db.Sites.Add(new PerformanceSite(websiteId, "Örnek site", "https://ornek.example/", now));
        var mobile = new PsiMeasurement(42, 5200, 0.02, 900, 2100, 6100, 300, 4500, 250, 0.05, "SLOW",
            [new Opportunity("uses-optimized-images", "Görselleri sıkıştırın", 1800)]);
        var desktop = mobile with { Score = 88, FieldCategory = "AVERAGE", Opportunities = [] };
        db.Runs.Add(PerformanceRun.Completed(websiteId, Strategy.Mobile, now.AddMinutes(-1), mobile,
            """[{"Id":"uses-optimized-images","Title":"Görselleri sıkıştırın","SavingsMs":1800}]"""));
        db.Runs.Add(PerformanceRun.Completed(websiteId, Strategy.Desktop, now.AddMinutes(-1), desktop, "[]"));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}

internal static class TestPages
{
    public static PageFacts Good(string url, int depth) => new(
        url, 200, 120, depth, IsHtml: true,
        Title: "İyi bir sayfa başlığı " + depth.ToString(System.Globalization.CultureInfo.InvariantCulture),
        MetaDescription: "Sayfayı yeterince ayrıntılı anlatan, elli karakterden uzun bir açıklama metni " + depth.ToString(System.Globalization.CultureInfo.InvariantCulture),
        H1s: ["Başlık"], HeadingLevels: [1, 2], CanonicalUrl: url, IsNoIndex: false, Lang: "tr", HasViewport: true,
        HasOpenGraph: true, HasStructuredData: true, ImageCount: 1, ImagesWithoutAlt: 0, WordCount: 500,
        ContentHash: "H" + depth.ToString(System.Globalization.CultureInfo.InvariantCulture), InternalLinks: []);
}
