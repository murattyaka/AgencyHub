using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgencyHub.Infrastructure.NameResolution;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Security.Domain;
using AgencyHub.Modules.Security.Infrastructure;
using AngleSharp.Html.Parser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Security.Application;

internal sealed class SecurityOptions
{
    public const string SectionName = "Security";

    public int ScanIntervalHours { get; set; } = 168;

    /// <summary>Pause between probe requests (politeness; a scan is ~20 GETs).</summary>
    public int RequestDelayMilliseconds { get; set; } = 500;

    public int TickSeconds { get; set; } = 15;

    public int SyncSeconds { get; set; } = 300;
}

/// <summary>
/// Proves that the agency controls a website before any active request is made:
/// DNS TXT "agencyhub-verification=&lt;token&gt;" at _agencyhub-verification.&lt;host&gt; (or the host / its www-less form),
/// or the token in https://&lt;host&gt;/.well-known/agencyhub-verification.txt.
/// </summary>
internal sealed class OwnershipVerifier
{
    public const string FilePath = "/.well-known/agencyhub-verification.txt";
    public const string TxtPrefix = "_agencyhub-verification.";

    private readonly IDnsRecordResolver _dns;
    private readonly SafeHttpClient _http;

    public OwnershipVerifier(IDnsRecordResolver dns, SafeHttpClient http)
    {
        _dns = dns;
        _http = http;
    }

    public static IEnumerable<string> TxtNames(string host)
    {
        yield return TxtPrefix + host;
        yield return host;
        if (host.StartsWith("www.", StringComparison.Ordinal))
        {
            yield return TxtPrefix + host[4..];
            yield return host[4..];
        }
    }

    /// <returns>The method that proved ownership, or null with the reasons it failed.</returns>
    public async Task<(VerificationMethod? Method, string? Error)> VerifyAsync(SecuritySite site, CancellationToken cancellationToken)
    {
        var errors = new List<string>();

        foreach (var name in TxtNames(site.Host))
        {
            var txt = await _dns.GetTxtAsync(name, cancellationToken);
            if (txt.Records.Any(r => string.Equals(r.Trim(), site.ExpectedTxtValue, StringComparison.Ordinal)))
            {
                return (VerificationMethod.DnsTxt, null);
            }

            if (txt.Status == DnsQueryStatus.Failed)
            {
                errors.Add($"DNS sorgusu başarısız ({name}).");
            }
        }

        errors.Add("DNS TXT kaydı bulunamadı.");

        var uri = new Uri(new Uri(site.Url), FilePath);
        var response = await _http.GetProbeAsync(uri, 1024, cancellationToken);
        if (response.Completed && response.StatusCode == 200 && response.Body is { } body)
        {
            // A redirect to another host must not count: the proof has to come from the site itself.
            var sameHost = string.Equals(response.FinalUri.Host, site.Host, StringComparison.OrdinalIgnoreCase);
            if (sameHost && Encoding.UTF8.GetString(body).Trim() == site.VerificationToken)
            {
                return (VerificationMethod.File, null);
            }

            errors.Add(sameHost ? "Doğrulama dosyası bulundu ama içeriği eşleşmiyor." : "Doğrulama dosyası başka bir alan adına yönlendiriyor.");
        }
        else
        {
            errors.Add(response.Completed ? $"Doğrulama dosyası bulunamadı (HTTP {response.StatusCode})." : "Doğrulama dosyasına erişilemedi.");
        }

        return (null, string.Join(" ", errors));
    }
}

internal interface IWordPressReleases
{
    Task<string?> LatestAsync(CancellationToken cancellationToken);
}

/// <summary>Latest WordPress release from the official API (trusted host), cached for a day. Null when unknown.</summary>
internal sealed class WordPressReleases : IWordPressReleases
{
    private static readonly Uri VersionCheck = new("https://api.wordpress.org/core/version-check/1.7/");

    private readonly TrustedApiClient _api;
    private readonly TimeProvider _timeProvider;
    private (string? Version, DateTimeOffset FetchedAt) _cache;

    public WordPressReleases(TrustedApiClient api, TimeProvider timeProvider)
    {
        _api = api;
        _timeProvider = timeProvider;
    }

    public async Task<string?> LatestAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        if (_cache.Version is not null && now - _cache.FetchedAt < TimeSpan.FromDays(1))
        {
            return _cache.Version;
        }

        var response = await _api.GetAsync(VersionCheck, null, cancellationToken);
        if (response.StatusCode != 200)
        {
            return _cache.Version;
        }

        try
        {
            using var json = JsonDocument.Parse(response.Body);
            var version = json.RootElement.GetProperty("offers")[0].GetProperty("current").GetString();
            _cache = (version, now);
            return version;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return _cache.Version;
        }
    }
}

internal sealed record ScanOutcome(int Requests, IReadOnlyList<Finding> Findings, CmsInfo? Cms, string? Server, string? PoweredBy, string? Title, string ContentHash, IReadOnlyList<string> ScriptHosts, string? Error);

/// <summary>Performs the requests of one scan through the SSRF-safe client and evaluates the rules.</summary>
internal sealed class SecurityScanner
{
    private const int HomeMaxBytes = 1024 * 1024;
    private const int ProbeMaxBytes = 4096;

    private readonly SafeHttpClient _http;
    private readonly IWordPressReleases _wordPress;
    private readonly IOptions<SecurityOptions> _options;
    private readonly TimeProvider _timeProvider;

    public SecurityScanner(SafeHttpClient http, IWordPressReleases wordPress, IOptions<SecurityOptions> options, TimeProvider timeProvider)
    {
        _http = http;
        _wordPress = wordPress;
        _options = options;
        _timeProvider = timeProvider;
    }

    public async Task<ScanOutcome> ScanAsync(SecuritySite site, CancellationToken cancellationToken)
    {
        var root = new Uri(site.Url);
        var home = await _http.GetDocumentAsync(root, HomeMaxBytes, cancellationToken);
        var requests = 1;
        if (!home.Completed || home.StatusCode is null or >= 500)
        {
            return new ScanOutcome(requests, [], null, null, null, null, string.Empty, [], home.FailureDetail ?? $"Ana sayfa yanıt vermedi (HTTP {home.StatusCode}).");
        }

        var html = home.Body is null ? string.Empty : Encoding.UTF8.GetString(home.Body);
        var cms = SecurityRules.DetectCms(html, home.Headers);
        var probes = new List<ProbeResult>();

        // Probes are resolved against the final (post-redirect) origin, so http→https redirects are not re-done 20 times.
        var origin = new Uri(home.FinalUri.GetLeftPart(UriPartial.Authority));
        var definitions = SecurityRules.Probes.Concat(cms?.Name == "WordPress" ? SecurityRules.WordPressProbes : []);
        foreach (var definition in definitions)
        {
            if (_options.Value.RequestDelayMilliseconds > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(_options.Value.RequestDelayMilliseconds), _timeProvider, cancellationToken);
            }

            var response = await _http.GetProbeAsync(new Uri(origin, definition.Path), ProbeMaxBytes, cancellationToken);
            requests++;
            var sameOrigin = string.Equals(response.FinalUri.Host, origin.Host, StringComparison.OrdinalIgnoreCase);
            probes.Add(new ProbeResult(
                definition.Path,
                sameOrigin ? response.StatusCode : null, // content served by another host is not this site's exposure
                response.Body is null ? string.Empty : Encoding.Latin1.GetString(response.Body),
                response.ContentType));
        }

        var latestWordPress = cms is { Name: "WordPress", Version: not null } ? await _wordPress.LatestAsync(cancellationToken) : null;
        var today = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);
        var findings = SecurityRules.Evaluate(new ScanObservations(home.Headers, html, probes, latestWordPress, today)).ToList();

        var (title, text, scriptHosts) = Fingerprint(html, origin);
        if (ChangeDetector.UnapprovedScripts(site, scriptHosts) is { } scriptFinding)
        {
            findings.Add(scriptFinding);
        }

        return new ScanOutcome(
            requests,
            findings,
            cms,
            home.Headers.TryGetValue("Server", out var server) ? server : null,
            home.Headers.TryGetValue("X-Powered-By", out var poweredBy) ? poweredBy : null,
            title,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),
            scriptHosts,
            null);
    }

    /// <summary>Title, visible text (for the content hash) and the hosts of external scripts.</summary>
    internal static (string? Title, string Text, IReadOnlyList<string> ScriptHosts) Fingerprint(string html, Uri origin)
    {
        var document = new HtmlParser().ParseDocument(html);
        var title = document.Title?.Trim();
        var hosts = document.QuerySelectorAll("script[src]")
            .Select(s => s.GetAttribute("src"))
            .Select(src => Uri.TryCreate(origin, src, out var u) ? u : null)
            .Where(u => u is not null && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
            .Select(u => u!.Host.ToLowerInvariant())
            .Where(h => !string.Equals(h, origin.Host, StringComparison.OrdinalIgnoreCase))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        foreach (var node in document.QuerySelectorAll("script, style, noscript").ToList())
        {
            node.Remove();
        }

        // Collapse whitespace so formatting-only deploys do not count as content changes.
        var text = string.Join(' ', (document.Body?.TextContent ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return (title, text, hosts);
    }
}

/// <summary>Runs one scan in the current tenant scope: persists scan + snapshot and syncs findings to the Action Center.</summary>
internal sealed partial class SecurityScanRunner
{
    private readonly SecurityModuleDbContext _db;
    private readonly SecurityScanner _scanner;
    private readonly IFindingSink _findings;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<SecurityOptions> _options;
    private readonly ILogger<SecurityScanRunner> _logger;

    public SecurityScanRunner(
        SecurityModuleDbContext db,
        SecurityScanner scanner,
        IFindingSink findings,
        TimeProvider timeProvider,
        IOptions<SecurityOptions> options,
        ILogger<SecurityScanRunner> logger)
    {
        _db = db;
        _scanner = scanner;
        _findings = findings;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
    }

    public async Task RunAsync(Guid securitySiteId, CancellationToken cancellationToken)
    {
        var site = await _db.Sites.SingleOrDefaultAsync(s => s.Id == securitySiteId, cancellationToken);
        if (site is null || !site.IsVerified || !site.IsEnabled)
        {
            return; // verification may have been revoked meanwhile: never scan an unverified site
        }

        var started = _timeProvider.GetUtcNow();
        var scan = new SecurityScan(site.WebsiteId, started);
        _db.Scans.Add(scan);
        await _db.SaveChangesAsync(cancellationToken);

        ScanOutcome outcome;
        try
        {
            outcome = await _scanner.ScanAsync(site, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogScanCrashed(_logger, ex, site.WebsiteId);
            outcome = new ScanOutcome(0, [], null, null, null, null, string.Empty, [], "Tarama beklenmeyen bir hatayla durdu.");
        }

        var now = _timeProvider.GetUtcNow();
        if (outcome.Error is not null)
        {
            // Unreachable site: keep existing findings (we learned nothing new) and try again at the next interval.
            scan.Fail(now, outcome.Requests, outcome.Error);
            site.ScanFinished(now, TimeSpan.FromHours(_options.Value.ScanIntervalHours));
            await _db.SaveChangesAsync(cancellationToken);
            return;
        }

        var previous = await _db.Snapshots.Where(s => s.WebsiteId == site.WebsiteId).OrderByDescending(s => s.CapturedAtUtc).FirstOrDefaultAsync(cancellationToken);
        var summary = ChangeDetector.Summarize(previous, outcome.Title, outcome.ContentHash, outcome.ScriptHosts);
        _db.Snapshots.Add(new SiteSnapshot(site.WebsiteId, now, outcome.Title, outcome.ContentHash, outcome.ScriptHosts, summary));
        if (!site.HasBaseline)
        {
            site.ApproveScriptHosts(outcome.ScriptHosts); // first scan: today's scripts are the baseline
        }

        await _findings.SyncAsync(site.WebsiteId, SecurityRules.Source, outcome.Findings, cancellationToken);
        scan.Complete(now, outcome.Requests, outcome.Findings.Count, outcome.Cms?.Name, outcome.Cms?.Version, outcome.Server, outcome.PoweredBy);
        site.ScanFinished(now, TimeSpan.FromHours(_options.Value.ScanIntervalHours));
        await _db.SaveChangesAsync(cancellationToken);
        LogScanCompleted(_logger, site.WebsiteId, outcome.Requests, outcome.Findings.Count);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Security scan of website {WebsiteId} completed: {Requests} requests, {Findings} findings")]
    private static partial void LogScanCompleted(ILogger logger, Guid websiteId, int requests, int findings);

    [LoggerMessage(Level = LogLevel.Error, Message = "Security scan of website {WebsiteId} crashed")]
    private static partial void LogScanCrashed(ILogger logger, Exception exception, Guid websiteId);
}
