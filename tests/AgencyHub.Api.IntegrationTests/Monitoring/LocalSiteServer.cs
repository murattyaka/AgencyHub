using System.Net;
using AgencyHub.Infrastructure.Outbound;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Api.IntegrationTests.Monitoring;

/// <summary>
/// A real HTTP server on 127.0.0.1 that plays "monitored website". The production address policy blocks loopback,
/// so tests use <see cref="LoopbackOnlyPolicy"/>, which allows exactly 127.0.0.1 and nothing else
/// (redirects to 127.0.0.2 must still be blocked).
/// </summary>
public sealed class LocalSiteServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private LocalSiteServer(WebApplication app, int port)
    {
        _app = app;
        Port = port;
    }

    public int Port { get; }

    /// <summary>Status code returned by /toggle (tests flip it to simulate an outage).</summary>
    public int ToggleStatus { get; set; } = 200;

    public Uri Url(string path) => new($"http://127.0.0.1:{Port}{path}");

    public static async Task<LocalSiteServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        // The test output folder contains the API's appsettings.Production.json (restricted AllowedHosts); not for this fake site.
        builder.Configuration["AllowedHosts"] = "*";
        builder.Logging.ClearProviders();
        var app = builder.Build();

        LocalSiteServer? server = null;
        app.MapGet("/ok", (HttpContext ctx) =>
        {
            ctx.Response.Headers["Strict-Transport-Security"] = "max-age=31536000";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return Results.Text("ok");
        });
        app.MapGet("/fail", () => Results.StatusCode(500));
        app.MapGet("/toggle", () => Results.StatusCode(server!.ToggleStatus));
        app.MapGet("/redirect-private", () => Results.Redirect($"http://127.0.0.2:{server!.Port}/ok"));
        app.MapGet("/redirect-loop", () => Results.Redirect("/redirect-loop"));
        app.MapGet("/redirect-ok", () => Results.Redirect("/ok"));
        app.MapGet("/slow", async (CancellationToken ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return Results.Text("late");
        });

        MapSmallWebsite(app, () => server!.Port);

        await app.StartAsync();
        var port = new Uri(app.Urls.First()).Port;
        server = new LocalSiteServer(app, port);
        return server;
    }

    public SafeHttpClient CreateClient(TimeSpan? timeout = null)
    {
        var options = Options.Create(new OutboundOptions
        {
            AllowedPorts = [80, 443, Port],
            RequestTimeout = timeout ?? TimeSpan.FromSeconds(5),
            ConnectTimeout = TimeSpan.FromSeconds(3),
        });
        return new SafeHttpClient(new OutboundConnector(new LoopbackOnlyPolicy(), options), options);
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    /// <summary>
    /// A tiny website with known SEO problems for crawler tests: thin and duplicate pages, a broken link, a missing
    /// meta description, an image without alt, a robots.txt that disallows /private and a sitemap with an extra page.
    /// </summary>
    private static void MapSmallWebsite(WebApplication app, Func<int> port)
    {
        static string Words(int count) => string.Join(' ', Enumerable.Range(0, count).Select(i => "kelime" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        static IResult Html(string title, string? description, string body, string? canonical = null, string extraHead = "") =>
            Results.Content(
                $"""
                <!doctype html>
                <html lang="tr">
                <head>
                  <meta charset="utf-8">
                  <meta name="viewport" content="width=device-width, initial-scale=1">
                  <title>{title}</title>
                  {(description is null ? string.Empty : $"<meta name=\"description\" content=\"{description}\">")}
                  {(canonical is null ? string.Empty : $"<link rel=\"canonical\" href=\"{canonical}\">")}
                  <meta property="og:title" content="{title}">
                  {extraHead}
                </head>
                <body>{body}</body>
                </html>
                """,
                "text/html; charset=utf-8");

        const string LongDescription = "Yerel test sitesinin açıklaması; arama sonuçlarında görünecek kadar uzun bir metin.";

        app.MapGet("/", () => Html(
            "Ana sayfa — Yerel test sitesi",
            LongDescription,
            $"""
            <h1>Hoş geldiniz</h1>
            <p>{Words(320)}</p>
            <img src="/logo.png">
            <a href="/about">Hakkımızda</a> <a href="/thin">Kısa</a> <a href="/dup-1">Kopya 1</a> <a href="/dup-2">Kopya 2</a>
            <a href="/missing">Kırık</a> <a href="/private/secret">Gizli</a> <a href="https://example.com/dis">Dış</a>
            <a href="/logo.pdf">PDF</a> <a href="#top">Çapa</a>
            """,
            canonical: "/",
            extraHead: """<script type="application/ld+json">{"@type":"Organization"}</script>"""));
        app.MapGet("/about", () => Html("Hakkımızda — Yerel test sitesi", "Hakkımızda sayfası: ekibimiz, hikâyemiz ve çalışma şeklimiz hakkında bilgi.",
            $"<h1>Hakkımızda</h1><h3>Atlanan seviye</h3><p>{Words(400)}</p>", canonical: "/about"));
        app.MapGet("/thin", () => Html("Kısa sayfa — Yerel test sitesi", null, "<h1>Kısa</h1><p>Sadece birkaç kelime.</p>", canonical: "/thin"));
        app.MapGet("/dup-1", () => Html("Kopya sayfa", LongDescription, $"<h1>Kopya</h1><p>{Words(350)}</p>", canonical: "/dup-1"));
        app.MapGet("/dup-2", () => Html("Kopya sayfa", LongDescription, $"<h1>Kopya</h1><p>{Words(350)}</p>", canonical: "/dup-2"));
        app.MapGet("/from-sitemap", () => Html("Sitemap sayfası — Yerel test sitesi", LongDescription, $"<h1>Sitemap</h1><p>{Words(310)}</p>", canonical: "/from-sitemap"));
        app.MapGet("/private/secret", () => Html("Gizli", null, "<h1>Gizli</h1>"));
        app.MapGet("/robots.txt", () => Results.Text(
            $"User-agent: *\nDisallow: /private\n\nSitemap: http://127.0.0.1:{port()}/sitemap.xml\n", "text/plain"));
        app.MapGet("/sitemap.xml", () => Results.Content(
            $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
              <url><loc>http://127.0.0.1:{port()}/</loc></url>
              <url><loc>http://127.0.0.1:{port()}/from-sitemap</loc></url>
              <url><loc>https://other.example/elsewhere</loc></url>
            </urlset>
            """,
            "application/xml"));
    }
}

/// <summary>Test policy: only 127.0.0.1. Everything else, including 127.0.0.2, is blocked.</summary>
public sealed class LoopbackOnlyPolicy : IOutboundAddressPolicy
{
    public bool IsAllowed(IPAddress address) => address.Equals(IPAddress.Loopback);
}
