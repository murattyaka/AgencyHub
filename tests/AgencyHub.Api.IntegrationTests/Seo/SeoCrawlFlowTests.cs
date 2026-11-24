using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Api.IntegrationTests.Monitoring;
using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Modules.Actions;
using AgencyHub.Modules.Actions.Domain;
using AgencyHub.Modules.Actions.Infrastructure;
using AgencyHub.Modules.Identity;
using AgencyHub.Modules.Seo;
using AgencyHub.Modules.Seo.Application;
using AgencyHub.Modules.Seo.Domain;
using AgencyHub.Modules.Seo.Infrastructure;
using AgencyHub.Modules.Website;
using AgencyHub.SharedKernel.Security;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Api.IntegrationTests.Seo;

/// <summary>
/// The Worker's SEO pipeline composed with the real modules and SQL Server, crawling a local website with known
/// problems: robots.txt, sitemap, rules, scores, stored pages/issues and Action Center items, all tenant-scoped.
/// </summary>
public sealed class SeoCrawlFlowTests : IAsyncLifetime
{
    private readonly SqlServerTestDatabase _database;
    private LocalSiteServer _server = null!;
    private ServiceProvider _services = null!;

    public SeoCrawlFlowTests(SqlServerTestDatabase database)
    {
        _database = database;
    }

    public async ValueTask InitializeAsync()
    {
        _server = await LocalSiteServer.StartAsync();

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _database.ConnectionString,
            ["Outbound:AllowedPorts:0"] = _server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Outbound:RequestTimeout"] = "00:00:05",
            ["Seo:RequestDelayMilliseconds"] = "0",
        }).Build();

        _services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConfiguration>(configuration)
            .AddSingleton<IOutboundAddressPolicy, LoopbackOnlyPolicy>()
            .AddPersistenceCore()
            .AddScoped<ICurrentUser, SystemCurrentUser>()
            .AddOutboundAccess()
            .AddIdentityModule()
            .AddWebsiteModule()
            .AddActionsModule()
            .AddSeoModule()
            .AddSeoEngine()
            .BuildServiceProvider();
    }

    [Fact]
    public async Task Crawl_finds_known_problems_scores_them_and_opens_actions()
    {
        var ct = TestContext.Current.CancellationToken;
        var agencyId = Guid.NewGuid();
        var (siteId, websiteId) = await CreateSiteAsync(agencyId, _server.Url("/"));

        await RunCrawlAsync(agencyId, siteId);

        using var scope = TenantScope(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<SeoModuleDbContext>();
        var crawl = await db.Crawls.AsNoTracking().SingleAsync(ct);
        Assert.Equal(CrawlStatus.Completed, crawl.Status);
        Assert.True(crawl.RobotsTxtFound);
        Assert.True(crawl.SitemapFound);
        Assert.Equal(2, crawl.SitemapUrlCount); // the other-host URL is ignored

        var urls = await db.Pages.AsNoTracking().Select(p => p.Url).ToListAsync(ct);
        Assert.Contains(_server.Url("/from-sitemap").AbsoluteUri, urls);       // discovered through the sitemap
        Assert.DoesNotContain(urls, u => u.Contains("/private", StringComparison.Ordinal)); // robots.txt disallow
        Assert.DoesNotContain(urls, u => u.Contains("example.com", StringComparison.Ordinal)); // other host
        Assert.DoesNotContain(urls, u => u.EndsWith(".pdf", StringComparison.Ordinal));
        Assert.Equal(7, urls.Count);
        Assert.Equal(urls.Count, crawl.PagesCrawled);

        var rules = await db.Issues.AsNoTracking().Select(i => i.RuleKey).ToListAsync(ct);
        Assert.Equal(
            [
                "content.duplicate", "content.thin", "seo.broken-links", "seo.heading-order", "seo.image-alt",
                "seo.meta-description-duplicate", "seo.meta-description-missing", "seo.title-duplicate",
            ],
            rules.Order(StringComparer.Ordinal));

        Assert.InRange(crawl.SeoScore!.Value, 1, 99);
        Assert.InRange(crawl.ContentScore!.Value, 1, 99);

        var site = await db.Sites.AsNoTracking().SingleAsync(ct);
        Assert.Equal(crawl.Id, site.LastCrawlId);
        Assert.True(site.NextCrawlAtUtc > DateTimeOffset.UtcNow.AddDays(6));

        // Findings reach the Action Center under their own sources.
        var actions = await scope.ServiceProvider.GetRequiredService<ActionsModuleDbContext>().Actions.AsNoTracking()
            .Where(a => a.WebsiteId == websiteId).ToListAsync(ct);
        Assert.Equal(6, actions.Count(a => a.Source == FindingSources.Seo));
        Assert.Equal(2, actions.Count(a => a.Source == FindingSources.Content));
        Assert.All(actions, a => Assert.Equal(ActionStatus.Open, a.Status));

        // Read side.
        var queries = scope.ServiceProvider.GetRequiredService<SeoQueries>();
        var overview = await queries.OverviewAsync(ct);
        Assert.Equal(1, overview.CrawledSites);
        Assert.Equal(1, overview.ThinContentPages);
        Assert.Equal(2, overview.DuplicateContentPages);
        var content = await queries.IssuesAsync(websiteId, IssueCategory.Content, ct);
        Assert.Equal(2, content.Count);
        var withIssues = await queries.PagesAsync(websiteId, new SeoPageQuery(1, 50, OnlyWithIssues: true), ct);
        Assert.Contains(withIssues.Items, p => p.Url.EndsWith("/thin", StringComparison.Ordinal));

        // Another agency sees nothing.
        using var other = TenantScope(Guid.NewGuid());
        Assert.Equal(0, await other.ServiceProvider.GetRequiredService<SeoModuleDbContext>().Crawls.CountAsync(ct));
        Assert.Equal(0, await other.ServiceProvider.GetRequiredService<SeoModuleDbContext>().Pages.CountAsync(ct));
        Assert.Equal(0, await other.ServiceProvider.GetRequiredService<ActionsModuleDbContext>().Actions.CountAsync(ct));
    }

    [Fact]
    public async Task Unreachable_home_page_fails_the_crawl_and_schedules_a_retry()
    {
        var ct = TestContext.Current.CancellationToken;
        var agencyId = Guid.NewGuid();
        var (siteId, _) = await CreateSiteAsync(agencyId, _server.Url("/fail"));

        await RunCrawlAsync(agencyId, siteId);

        using var scope = TenantScope(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<SeoModuleDbContext>();
        var crawl = await db.Crawls.AsNoTracking().SingleAsync(ct);
        Assert.Equal(CrawlStatus.Failed, crawl.Status);
        Assert.Contains("HTTP 500", crawl.FailureReason, StringComparison.Ordinal);
        var site = await db.Sites.AsNoTracking().SingleAsync(ct);
        Assert.Null(site.LastCrawlId);
        Assert.True(site.NextCrawlAtUtc < DateTimeOffset.UtcNow.AddDays(1));
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<ActionsModuleDbContext>().Actions.CountAsync(ct));
    }

    [Fact]
    public async Task Crawler_never_leaves_the_allowed_address_space()
    {
        var ct = TestContext.Current.CancellationToken;
        var agencyId = Guid.NewGuid();
        var (siteId, _) = await CreateSiteAsync(agencyId, _server.Url("/redirect-private"));

        await RunCrawlAsync(agencyId, siteId);

        using var scope = TenantScope(agencyId);
        var crawl = await scope.ServiceProvider.GetRequiredService<SeoModuleDbContext>().Crawls.AsNoTracking().SingleAsync(ct);
        Assert.Equal(CrawlStatus.Failed, crawl.Status);
        Assert.Contains(nameof(OutboundFailureKind.BlockedAddress), crawl.FailureReason, StringComparison.Ordinal);
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _server.DisposeAsync();
    }

    private IServiceScope TenantScope(Guid agencyId)
    {
        var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        return scope;
    }

    private async Task<(Guid SiteId, Guid WebsiteId)> CreateSiteAsync(Guid agencyId, Uri url)
    {
        using var scope = TenantScope(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<SeoModuleDbContext>();
        var websiteId = Guid.NewGuid();
        var site = new SeoSite(websiteId, "Yerel test sitesi", url.AbsoluteUri, DateTimeOffset.UtcNow);
        db.Sites.Add(site);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return (site.Id, websiteId);
    }

    private async Task RunCrawlAsync(Guid agencyId, Guid siteId)
    {
        using var scope = TenantScope(agencyId);
        await scope.ServiceProvider.GetRequiredService<SeoCrawlRunner>().RunAsync(siteId, TestContext.Current.CancellationToken);
    }
}
