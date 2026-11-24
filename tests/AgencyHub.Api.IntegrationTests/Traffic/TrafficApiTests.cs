using System.Net;
using System.Web;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Traffic.Application;
using AgencyHub.Modules.Traffic.Infrastructure;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgencyHub.Api.IntegrationTests.Traffic;

public sealed class TrafficApiTests : IDisposable
{
    private readonly FakeGoogle _google = new();
    private readonly ApiFactory _factory;

    public TrafficApiTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(
            database.ConnectionString,
            settings: new Dictionary<string, string?>
            {
                ["Google:ClientId"] = "test-client.apps.googleusercontent.com",
                ["Google:ClientSecret"] = "test-secret",
                ["WebClient:BaseUrl"] = "https://app.example",
            },
            configureTestServices: services =>
            {
                services.Replace(ServiceDescriptor.Scoped<IGoogleApi>(_ => _google));
                services.Replace(ServiceDescriptor.Scoped<IClarityApi>(_ => new FakeClarity()));
            });
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Google_connection_source_mapping_and_collection()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        var websiteId = await CreateWebsiteAsync(owner.Http);

        // 1. Connect: the URL carries client id, read-only scopes, offline access and an encrypted state.
        var connect = await (await owner.Http.PostJsonAsync("/api/v1/traffic/google/connect", new { })).ReadAsync<ConnectResponse>();
        var query = HttpUtility.ParseQueryString(new Uri(connect.Url).Query);
        Assert.StartsWith("https://accounts.google.com/", connect.Url, StringComparison.Ordinal);
        Assert.Equal("offline", query["access_type"]);
        Assert.Contains("analytics.readonly", query["scope"], StringComparison.Ordinal);
        Assert.Equal("https://app.example/api/v1/traffic/google/callback", query["redirect_uri"]);

        // 2. Google redirects back (anonymous): the code is exchanged and the token stored encrypted.
        using var anonymous = _factory.CreateHttpsClient();
        using var callback = await anonymous.GetPathAsync($"/api/v1/traffic/google/callback?code=auth-code&state={Uri.EscapeDataString(query["state"]!)}");
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("https://app.example/traffic?google=connected", callback.Headers.Location?.ToString());
        using (var scope = Scope(owner.User.AgencyId))
        {
            var stored = await scope.ServiceProvider.GetRequiredService<TrafficModuleDbContext>().Connections.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.DoesNotContain("refresh-1", stored.RefreshTokenProtected, StringComparison.Ordinal);
        }

        // 3. Map sources (Clarity token is write-only) and collect.
        var properties = await (await owner.Http.GetPathAsync("/api/v1/traffic/google/properties")).ReadAsync<GooglePropertiesResponse>();
        (await owner.Http.PutJsonAsync($"/api/v1/traffic/sites/{websiteId}/sources", new
        {
            ga4PropertyId = properties.Ga4[0].Id,
            searchConsoleSite = properties.SearchConsole[0].Id,
            clarityProjectId = "abc123",
            clarityToken = "clarity-secret-token",
        })).EnsureSuccessStatusCode();
        (await owner.Http.PostJsonAsync($"/api/v1/traffic/sites/{websiteId}/refresh", new { })).EnsureSuccessStatusCode();

        using var sitesResponse = await owner.Http.GetPathAsync("/api/v1/traffic/sites");
        var raw = await sitesResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var site = (await sitesResponse.ReadAsync<List<TrafficSiteResponse>>()).Single(s => s.WebsiteId == websiteId);
        Assert.Equal(1500, site.Ga4!.Sessions);
        Assert.Equal(42, site.SearchConsole!.Clicks);
        Assert.Equal(300, site.Clarity!.Sessions);
        Assert.True(site.ClarityConnected);
        Assert.Null(site.Errors);
        Assert.DoesNotContain("clarity-secret-token", raw, StringComparison.Ordinal);
        Assert.Equal("refresh-1", _google.LastRefreshToken); // the decrypted token was used for Google calls
    }

    [Fact]
    public async Task Forged_or_missing_state_is_rejected_without_storing_anything()
    {
        using var anonymous = _factory.CreateHttpsClient();

        using var forged = await anonymous.GetPathAsync("/api/v1/traffic/google/callback?code=x&state=not-a-real-state");
        using var denied = await anonymous.GetPathAsync("/api/v1/traffic/google/callback?error=access_denied");

        Assert.Equal("https://app.example/traffic?google=invalid", forged.Headers.Location?.ToString());
        Assert.Equal("https://app.example/traffic?google=invalid", denied.Headers.Location?.ToString());
        Assert.Equal(0, _google.Exchanges);
    }

    [Fact]
    public async Task Members_cannot_connect_and_agencies_cannot_map_foreign_sites()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);
        using var foreign = await _factory.CreateAgencyUserClientAsync();
        var websiteId = await CreateWebsiteAsync(owner.Http);

        using var memberConnect = await member.Http.PostJsonAsync("/api/v1/traffic/google/connect", new { });
        using var foreignMap = await foreign.Http.PutJsonAsync($"/api/v1/traffic/sites/{websiteId}/sources", new { ga4PropertyId = "properties/1" });
        using var badProperty = await owner.Http.PutJsonAsync($"/api/v1/traffic/sites/{websiteId}/sources", new { ga4PropertyId = "properties/../admin" });

        Assert.Equal(HttpStatusCode.Forbidden, memberConnect.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignMap.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badProperty.StatusCode);
    }

    private IServiceScope Scope(Guid agencyId)
    {
        var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
        return scope;
    }

    private static async Task<Guid> CreateWebsiteAsync(HttpClient http)
    {
        var clientId = await http.CreateAndReadIdAsync("/api/v1/clients", new { name = "Müşteri " + Guid.NewGuid().ToString("N")[..6] });
        var projectId = await http.CreateAndReadIdAsync("/api/v1/projects", new { clientId, name = "Web" });
        return await http.CreateAndReadIdAsync("/api/v1/websites", new { projectId, url = $"https://site-{Guid.NewGuid():N}.example" });
    }

    private sealed class FakeGoogle : IGoogleApi
    {
        public int Exchanges { get; private set; }

        public string? LastRefreshToken { get; private set; }

        public Task<ApiOutcome<(string RefreshToken, string Scopes)>> ExchangeCodeAsync(string code, string redirectUri, CancellationToken cancellationToken)
        {
            Exchanges++;
            return Task.FromResult(code == "auth-code"
                ? ApiOutcome<(string, string)>.Ok(("refresh-1", GoogleApi.Scopes))
                : ApiOutcome<(string, string)>.Fail("invalid_grant"));
        }

        public Task<ApiOutcome<string>> AccessTokenAsync(string refreshToken, CancellationToken cancellationToken)
        {
            LastRefreshToken = refreshToken;
            return Task.FromResult(ApiOutcome<string>.Ok("access-1"));
        }

        public Task<ApiOutcome<IReadOnlyList<GoogleProperty>>> Ga4PropertiesAsync(string accessToken, CancellationToken cancellationToken) =>
            Task.FromResult(ApiOutcome<IReadOnlyList<GoogleProperty>>.Ok([new GoogleProperty("properties/123456", "Site (Ajans)")]));

        public Task<ApiOutcome<IReadOnlyList<GoogleProperty>>> SearchConsoleSitesAsync(string accessToken, CancellationToken cancellationToken) =>
            Task.FromResult(ApiOutcome<IReadOnlyList<GoogleProperty>>.Ok([new GoogleProperty("sc-domain:site.example", "sc-domain:site.example")]));

        public Task<ApiOutcome<Ga4Summary>> Ga4ReportAsync(string accessToken, string propertyId, CancellationToken cancellationToken) =>
            Task.FromResult(ApiOutcome<Ga4Summary>.Ok(new Ga4Summary(1500, 1100, 0.6, 80, [new NamedCount("Turkey", 1200)], [], [], [])));

        public Task<ApiOutcome<SearchConsoleSummary>> SearchConsoleAsync(string accessToken, string siteUrl, DateOnly today, CancellationToken cancellationToken) =>
            Task.FromResult(ApiOutcome<SearchConsoleSummary>.Ok(new SearchConsoleSummary(42, 2000, 0.021, 14.2, [])));
    }

    private sealed class FakeClarity : IClarityApi
    {
        public Task<ApiOutcome<ClaritySummary>> LiveInsightsAsync(string apiToken, CancellationToken cancellationToken) =>
            Task.FromResult(apiToken == "clarity-secret-token"
                ? ApiOutcome<ClaritySummary>.Ok(new ClaritySummary(300, 55, 2, 4, 60))
                : ApiOutcome<ClaritySummary>.Fail("wrong token"));
    }
}
