using AgencyHub.Infrastructure.Outbound;
using Microsoft.Extensions.Options;

namespace AgencyHub.Api.IntegrationTests.Monitoring;

/// <summary>SSRF-safe outbound client against a real local HTTP server.</summary>
public sealed class SafeHttpClientTests : IAsyncLifetime
{
    private LocalSiteServer _server = null!;

    public async ValueTask InitializeAsync() => _server = await LocalSiteServer.StartAsync();

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Successful_request_returns_status_timing_and_security_headers()
    {
        using var client = _server.CreateClient();

        var response = await client.GetAsync(_server.Url("/ok"), TestContext.Current.CancellationToken);

        Assert.True(response.Completed);
        Assert.Equal(200, response.StatusCode);
        Assert.Equal("nosniff", response.Headers["X-Content-Type-Options"]);
        Assert.True(response.ElapsedMilliseconds >= 0);
    }

    [Fact]
    public async Task Server_errors_are_reported_as_completed_responses()
    {
        using var client = _server.CreateClient();

        var response = await client.GetAsync(_server.Url("/fail"), TestContext.Current.CancellationToken);

        Assert.True(response.Completed);
        Assert.Equal(500, response.StatusCode);
    }

    [Fact]
    public async Task Same_site_redirects_are_followed_and_counted()
    {
        using var client = _server.CreateClient();

        var response = await client.GetAsync(_server.Url("/redirect-ok"), TestContext.Current.CancellationToken);

        Assert.Equal(200, response.StatusCode);
        Assert.Equal(1, response.RedirectCount);
        Assert.Equal("/ok", response.FinalUri.AbsolutePath);
    }

    [Fact]
    public async Task Redirect_to_an_internal_address_is_blocked_at_connect_time()
    {
        // SSRF via open redirect: the public site redirects to an internal address.
        using var client = _server.CreateClient();

        var response = await client.GetAsync(_server.Url("/redirect-private"), TestContext.Current.CancellationToken);

        Assert.False(response.Completed);
        Assert.Equal(OutboundFailureKind.BlockedAddress, response.Failure);
        Assert.Equal("127.0.0.2", response.FinalUri.Host);
    }

    [Fact]
    public async Task Redirect_loops_stop_after_the_limit()
    {
        using var client = _server.CreateClient();

        var response = await client.GetAsync(_server.Url("/redirect-loop"), TestContext.Current.CancellationToken);

        Assert.Equal(OutboundFailureKind.TooManyRedirects, response.Failure);
    }

    [Fact]
    public async Task Slow_servers_time_out()
    {
        using var client = _server.CreateClient(TimeSpan.FromSeconds(1));

        var response = await client.GetAsync(_server.Url("/slow"), TestContext.Current.CancellationToken);

        Assert.Equal(OutboundFailureKind.Timeout, response.Failure);
    }

    [Fact]
    public async Task Production_policy_blocks_loopback_and_cloud_metadata()
    {
        var options = Options.Create(new OutboundOptions { AllowedPorts = [80, 443, _server.Port] });
        using var client = new SafeHttpClient(new OutboundConnector(new PublicInternetAddressPolicy(), options), options);

        var loopback = await client.GetAsync(_server.Url("/ok"), TestContext.Current.CancellationToken);
        var metadata = await client.GetAsync(new Uri("http://169.254.169.254/latest/meta-data/"), TestContext.Current.CancellationToken);
        var localhostName = await client.GetAsync(new Uri($"http://localhost:{_server.Port}/ok"), TestContext.Current.CancellationToken);

        Assert.Equal(OutboundFailureKind.BlockedAddress, loopback.Failure);
        Assert.Equal(OutboundFailureKind.BlockedAddress, metadata.Failure);
        Assert.Equal(OutboundFailureKind.BlockedAddress, localhostName.Failure);
    }

    [Fact]
    public async Task Non_allowed_ports_are_blocked()
    {
        var options = Options.Create(new OutboundOptions()); // 80/443 only
        using var client = new SafeHttpClient(new OutboundConnector(new LoopbackOnlyPolicy(), options), options);

        var response = await client.GetAsync(_server.Url("/ok"), TestContext.Current.CancellationToken);

        Assert.Equal(OutboundFailureKind.BlockedAddress, response.Failure);
    }

    [Fact]
    public async Task Unknown_domains_are_dns_failures()
    {
        using var client = _server.CreateClient();

        // .invalid is reserved (RFC 2606) and never resolves.
        var response = await client.GetAsync(new Uri("http://does-not-exist.invalid/"), TestContext.Current.CancellationToken);

        Assert.Equal(OutboundFailureKind.DnsFailure, response.Failure);
    }

    [Fact]
    public async Task Closed_ports_are_connection_refused()
    {
        var closedPort = GetFreePort();
        var options = Options.Create(new OutboundOptions { AllowedPorts = [closedPort], ConnectTimeout = TimeSpan.FromSeconds(3) });
        using var client = new SafeHttpClient(new OutboundConnector(new LoopbackOnlyPolicy(), options), options);

        var response = await client.GetAsync(new Uri($"http://127.0.0.1:{closedPort}/"), TestContext.Current.CancellationToken);

        Assert.Equal(OutboundFailureKind.ConnectionRefused, response.Failure);
    }

    private static int GetFreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }
}
