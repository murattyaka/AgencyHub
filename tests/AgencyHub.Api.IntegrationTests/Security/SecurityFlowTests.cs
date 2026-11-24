using System.Collections.Concurrent;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Api.IntegrationTests.Monitoring;
using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.NameResolution;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Modules.Actions;
using AgencyHub.Modules.Actions.Domain;
using AgencyHub.Modules.Actions.Infrastructure;
using AgencyHub.Modules.Identity;
using AgencyHub.Modules.Security;
using AgencyHub.Modules.Security.Application;
using AgencyHub.Modules.Security.Domain;
using AgencyHub.Modules.Security.Infrastructure;
using AgencyHub.Modules.Website;
using AgencyHub.Modules.Website.Contracts;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Security;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AgencyHub.Api.IntegrationTests.Security;

/// <summary>
/// The Worker's security pipeline against a deliberately vulnerable local site: no request beyond verification
/// before ownership is proven, signature-based findings (no soft-404 false positives), change monitoring with an
/// approval baseline, and revocation when the proof disappears.
/// </summary>
public sealed class SecurityFlowTests : IAsyncLifetime
{
    private readonly SqlServerTestDatabase _database;
    private VulnerableSite _site = null!;
    private ServiceProvider _services = null!;

    public SecurityFlowTests(SqlServerTestDatabase database)
    {
        _database = database;
    }

    public async ValueTask InitializeAsync()
    {
        _site = await VulnerableSite.StartAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _database.ConnectionString,
            ["Outbound:AllowedPorts:0"] = _site.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Outbound:RequestTimeout"] = "00:00:05",
            ["Security:RequestDelayMilliseconds"] = "0",
        }).Build();

        _services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConfiguration>(configuration)
            .AddSingleton<IOutboundAddressPolicy, LoopbackOnlyPolicy>()
            .AddSingleton<IDnsRecordResolver, NoDns>()
            .AddSingleton<IWordPressReleases>(new FixedWordPress("6.8.1"))
            .AddPersistenceCore()
            .AddScoped<ICurrentUser, SystemCurrentUser>()
            .AddOutboundAccess()
            .AddIdentityModule()
            .AddWebsiteModule()
            .AddActionsModule()
            .AddSecurityModule()
            .AddSecurityEngine()
            .BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _site.DisposeAsync();
    }

    [Fact]
    public async Task Verified_site_is_scanned_monitored_for_new_scripts_and_revoked_when_the_proof_disappears()
    {
        var ct = TestContext.Current.CancellationToken;
        var agencyId = Guid.NewGuid();
        var websiteId = await CreateSiteAsync(agencyId);
        var scheduler = _services.GetRequiredService<SecurityScheduler>();

        // 1. Not verified: scans are refused and nothing but the verification file is ever requested.
        await InScope(agencyId, async q =>
        {
            await Assert.ThrowsAsync<BusinessRuleException>(() => q.RequestScanAsync(websiteId, ct));
            await q.RequestVerificationCheckAsync(websiteId, ct);
        });
        await scheduler.TickAsync(ct, synchronize: false);
        await scheduler.TickAsync(ct, synchronize: false);

        var site = await SiteAsync(agencyId);
        Assert.Equal(VerificationStatus.Failed, site.VerificationStatus);
        Assert.Contains("bulunamadı", site.VerificationError, StringComparison.Ordinal);
        Assert.All(_site.Requests, path => Assert.Equal(OwnershipVerifier.FilePath, path));

        // 2. The owner publishes the token: verified, then scanned on the next tick.
        _site.VerificationToken = site.VerificationToken;
        await InScope(agencyId, q => q.RequestVerificationCheckAsync(websiteId, ct));
        await scheduler.TickAsync(ct, synchronize: false);
        Assert.Equal(VerificationStatus.Verified, (await SiteAsync(agencyId)).VerificationStatus);
        await scheduler.TickAsync(ct, synchronize: false);

        var rules = await OpenSecurityRulesAsync(agencyId, websiteId);
        Assert.Equal(
            [
                "security.cms-version", "security.directory-listing", "security.env-exposed", "security.git-exposed",
                "security.php-eol", "security.powered-by", "security.server-version", "security.wordpress-outdated",
                "security.wp-user-enum", "security.xmlrpc",
            ],
            rules);

        using (var scope = TenantScope(agencyId))
        {
            var db = scope.ServiceProvider.GetRequiredService<SecurityModuleDbContext>();
            var scan = await db.Scans.AsNoTracking().SingleAsync(ct);
            Assert.Equal(ScanStatus.Completed, scan.Status);
            Assert.Equal(("WordPress", "5.8.1"), (scan.Cms, scan.CmsVersion));
            Assert.InRange(scan.RequestCount, 15, 25); // a bounded, polite number of GETs
            var siteRow = await db.Sites.AsNoTracking().SingleAsync(ct);
            Assert.Equal("cdn.example.com", siteRow.ApprovedScriptHosts); // first scan = baseline

            var overview = (await Queries(scope).SitesAsync(ct)).Single();
            Assert.Equal(0, overview.RiskScore); // two criticals and more: 100 - 60 - 30 - ... floors at 0
            Assert.Equal(2, overview.OpenFindings.Critical);
        }

        // 3. A new third-party script appears: High finding + change history; approving it closes the finding.
        _site.ExtraScriptHost = "skimmer.example.net";
        await InScope(agencyId, q => q.RequestScanAsync(websiteId, ct));
        await scheduler.TickAsync(ct, synchronize: false);
        Assert.Contains("security.new-script-host", await OpenSecurityRulesAsync(agencyId, websiteId));
        await InScope(agencyId, async q =>
        {
            var changes = await q.ChangesAsync(websiteId, ct);
            Assert.Contains("skimmer.example.net", changes[0].ChangeSummary, StringComparison.Ordinal);
            Assert.Equal(["skimmer.example.net"], (await q.SitesAsync(ct)).Single().UnapprovedScriptHosts);
            await q.ApproveScriptsAsync(websiteId, ct);
        });
        await scheduler.TickAsync(ct, synchronize: false);
        Assert.DoesNotContain("security.new-script-host", await OpenSecurityRulesAsync(agencyId, websiteId));

        // 4. The proof is removed: the weekly re-check revokes verification and scanning stops.
        _site.VerificationToken = null;
        await InScope(agencyId, q => q.RequestVerificationCheckAsync(websiteId, ct));
        await scheduler.TickAsync(ct, synchronize: false);
        var revoked = await SiteAsync(agencyId);
        Assert.Equal(VerificationStatus.Failed, revoked.VerificationStatus);
        Assert.Null(revoked.NextScanAtUtc);
        await InScope(agencyId, async q => await Assert.ThrowsAsync<BusinessRuleException>(() => q.RequestScanAsync(websiteId, ct)));

        // Another agency sees none of it.
        using var other = TenantScope(Guid.NewGuid());
        Assert.Equal(0, await other.ServiceProvider.GetRequiredService<SecurityModuleDbContext>().Scans.CountAsync(ct));
        Assert.Equal(0, await other.ServiceProvider.GetRequiredService<SecurityModuleDbContext>().Snapshots.CountAsync(ct));
    }

    [Fact]
    public async Task Verification_file_served_through_a_redirect_to_another_host_is_rejected()
    {
        // The site is registered as "localhost"; its verification file redirects to 127.0.0.1 (another host name).
        // The proof must come from the registered host itself, otherwise anyone could "verify" via a redirect.
        var ct = TestContext.Current.CancellationToken;
        var otherHostAgency = Guid.NewGuid();
        var otherWebsite = await CreateSiteAsync(otherHostAgency, new Uri($"http://localhost:{_site.Port}/"));
        _site.RedirectVerificationTo127 = true;
        _site.VerificationToken = (await SiteAsync(otherHostAgency)).VerificationToken;
        await InScope(otherHostAgency, q => q.RequestVerificationCheckAsync(otherWebsite, ct));
        await _services.GetRequiredService<SecurityScheduler>().TickAsync(ct, synchronize: false);

        var rejected = await SiteAsync(otherHostAgency);
        Assert.NotEqual(VerificationStatus.Verified, rejected.VerificationStatus);
    }

    private async Task<Guid> CreateSiteAsync(Guid agencyId, Uri? url = null)
    {
        using var scope = TenantScope(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<SecurityModuleDbContext>();
        var websiteId = Guid.NewGuid();
        db.Sites.Add(new SecuritySite(websiteId, "Zafiyetli test sitesi", (url ?? _site.Url("/")).AbsoluteUri));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return websiteId;
    }

    private async Task<SecuritySite> SiteAsync(Guid agencyId)
    {
        using var scope = TenantScope(agencyId);
        return await scope.ServiceProvider.GetRequiredService<SecurityModuleDbContext>().Sites.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
    }

    private async Task<List<string>> OpenSecurityRulesAsync(Guid agencyId, Guid websiteId)
    {
        using var scope = TenantScope(agencyId);
        return await scope.ServiceProvider.GetRequiredService<ActionsModuleDbContext>().Actions.AsNoTracking()
            .Where(a => a.WebsiteId == websiteId && a.Source == SecurityRules.Source && a.Status == ActionStatus.Open)
            .Select(a => a.RuleKey)
            .OrderBy(r => r)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    private async Task InScope(Guid agencyId, Func<SecurityQueries, Task> action)
    {
        using var scope = TenantScope(agencyId);
        await action(Queries(scope));
    }

    private static SecurityQueries Queries(IServiceScope scope) =>
        new(
            scope.ServiceProvider.GetRequiredService<SecurityModuleDbContext>(),
            new SingleWebsite(scope.ServiceProvider.GetRequiredService<SecurityModuleDbContext>()),
            scope.ServiceProvider.GetRequiredService<AgencyHub.Modules.Actions.Contracts.IActionDirectory>(),
            TimeProvider.System);

    private IServiceScope TenantScope(Guid agencyId)
    {
        var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        return scope;
    }

    /// <summary>The sites are created directly in the security schema; the "website" is the security site itself.</summary>
    private sealed class SingleWebsite(SecurityModuleDbContext db) : IWebsiteDirectory
    {
        public Task<bool> AnyForProjectAsync(Guid projectId, CancellationToken cancellationToken) => Task.FromResult(false);

        public async Task<IReadOnlyList<WebsiteSummary>> GetSummariesAsync(IReadOnlyCollection<Guid>? ids, CancellationToken cancellationToken) =>
            await db.Sites.AsNoTracking()
                .Where(s => ids == null || ids.Contains(s.WebsiteId))
                .Select(s => new WebsiteSummary(s.WebsiteId, s.Name, s.Url, Guid.Empty))
                .ToListAsync(cancellationToken);
    }

    private sealed class NoDns : IDnsRecordResolver
    {
        public Task<DnsQueryResult> GetTxtAsync(string name, CancellationToken cancellationToken) => Task.FromResult(DnsQueryResult.NotFound);

        public Task<(DnsQueryStatus Status, IReadOnlyList<MxRecord> Records)> GetMxAsync(string name, CancellationToken cancellationToken) =>
            Task.FromResult<(DnsQueryStatus, IReadOnlyList<MxRecord>)>((DnsQueryStatus.NotFound, []));

        public Task<DnsQueryResult> GetNsAsync(string name, CancellationToken cancellationToken) => Task.FromResult(DnsQueryResult.NotFound);
    }

    private sealed class FixedWordPress(string version) : IWordPressReleases
    {
        public Task<string?> LatestAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(version);
    }
}

/// <summary>A deliberately vulnerable WordPress-like site. Unknown paths return a "soft 404" (200 + HTML).</summary>
internal sealed class VulnerableSite : IAsyncDisposable
{
    private readonly WebApplication _app;

    private VulnerableSite(WebApplication app, int port)
    {
        _app = app;
        Port = port;
    }

    public int Port { get; }

    public ConcurrentQueue<string> Requests { get; } = new();

    public string? VerificationToken { get; set; }

    public string? ExtraScriptHost { get; set; }

    public bool RedirectVerificationTo127 { get; set; }

    public Uri Url(string path) => new($"http://127.0.0.1:{Port}{path}");

    public static async Task<VulnerableSite> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["AllowedHosts"] = "*";
        builder.Logging.ClearProviders();
        var app = builder.Build();
        VulnerableSite? site = null;

        app.Use(async (ctx, next) =>
        {
            site!.Requests.Enqueue(ctx.Request.Path.Value ?? "/");
            await next();
        });

        app.MapGet("/", (HttpContext ctx) =>
        {
            ctx.Response.Headers.Server = "Apache/2.4.29 (Ubuntu)";
            ctx.Response.Headers["X-Powered-By"] = "PHP/7.4.3";
            var extra = site!.ExtraScriptHost is { } host ? $"<script src=\"https://{host}/x.js\"></script>" : string.Empty;
            return Results.Content(
                $"""
                <!doctype html><html><head><title>Örnek Mağaza</title>
                <meta name="generator" content="WordPress 5.8.1">
                <script src="/wp-includes/js/jquery.js"></script>
                <script src="https://cdn.example.com/lib.js"></script>{extra}
                </head><body><h1>Hoş geldiniz</h1><p>Ürünler</p></body></html>
                """,
                "text/html; charset=utf-8");
        });
        app.MapGet("/.git/HEAD", () => Results.Text("ref: refs/heads/main\n"));
        app.MapGet("/.env", () => Results.Bytes("APP_KEY=base64:abc\nDB_PASSWORD=secret\n"u8.ToArray(), "application/octet-stream"));
        app.MapGet("/uploads/", () => Results.Content("<html><head><title>Index of /uploads</title></head><body><h1>Index of /uploads</h1></body></html>", "text/html"));
        app.MapGet("/wp-json/wp/v2/users", () => Results.Content("[{\"id\":1,\"name\":\"admin\",\"slug\":\"admin\"}]", "application/json"));
        app.MapGet("/xmlrpc.php", () => Results.Text("XML-RPC server accepts POST requests only."));
        app.MapGet("/.well-known/agencyhub-verification.txt", (HttpContext ctx) =>
        {
            if (site!.RedirectVerificationTo127 && ctx.Request.Host.Host == "localhost")
            {
                return Results.Redirect($"http://127.0.0.1:{site.Port}/.well-known/agencyhub-verification.txt");
            }

            return site.VerificationToken is { } token ? Results.Text(token) : Results.NotFound();
        });

        // Soft 404: every other path answers 200 with an HTML error page (common on shared hosting).
        app.MapFallback(() => Results.Content("<!doctype html><html><head><title>Sayfa bulunamadı</title></head><body>404 - [core] PHP Version DB_PASSWORD</body></html>", "text/html"));

        await app.StartAsync();
        site = new VulnerableSite(app, new Uri(app.Urls.First()).Port);
        return site;
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
