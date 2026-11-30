using AgencyHub.Infrastructure.Outbound;
using System.Globalization;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Monitoring.Domain;
using AgencyHub.Modules.Monitoring.Infrastructure;
using AgencyHub.Modules.Settings.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Monitoring.Application;

internal sealed class MonitoringOptions
{
    public const string SectionName = "Monitoring";

    /// <summary>Default check interval for new sites.</summary>
    public int DefaultIntervalSeconds { get; set; } = 300;

    /// <summary>How often the scheduler looks for due checks.</summary>
    public int TickSeconds { get; set; } = 15;

    /// <summary>How often the list of monitored sites is synchronised with the Website module.</summary>
    public int SyncSeconds { get; set; } = 60;

    /// <summary>Parallel checks per worker (protects the worker and the monitored sites).</summary>
    public int MaxConcurrentChecks { get; set; } = 10;

    /// <summary>Maximum due checks picked per tick.</summary>
    public int BatchSize { get; set; } = 200;

    public int SslCheckHours { get; set; } = 6;

    public int RetentionDays { get; set; } = 30;

    /// <summary>
    /// Well-known URLs that must be reachable before a network-type failure counts (Worker connectivity check).
    /// Empty = disabled. Production default in appsettings: Google and Cloudflare endpoints.
    /// </summary>
    public string[] CanaryUrls { get; set; } = [];
}

/// <summary>
/// Runs one check for one site. Must execute in a DI scope whose tenant is the site's agency:
/// all reads and writes go through the tenant filter and write guard like any user request.
/// </summary>
internal sealed partial class SiteCheckRunner
{
    private readonly MonitoringModuleDbContext _db;
    private readonly SafeHttpClient _http;
    private readonly TlsCertificateProbe _tlsProbe;
    private readonly IFindingSink _findings;
    private readonly MonitoringNotifier _notifier;
    private readonly NetworkCanary _canary;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<MonitoringOptions> _options;
    private readonly ILogger<SiteCheckRunner> _logger;
    private readonly IEnumerable<IAutomationEventPublisher> _automation;
    private readonly IEnumerable<ISettingsReader> _settings;

    public SiteCheckRunner(
        MonitoringModuleDbContext db,
        SafeHttpClient http,
        TlsCertificateProbe tlsProbe,
        IFindingSink findings,
        MonitoringNotifier notifier,
        NetworkCanary canary,
        TimeProvider timeProvider,
        IOptions<MonitoringOptions> options,
        ILogger<SiteCheckRunner> logger,
        IEnumerable<IAutomationEventPublisher> automation,
        IEnumerable<ISettingsReader> settings)
    {
        _settings = settings;
        _db = db;
        _http = http;
        _tlsProbe = tlsProbe;
        _findings = findings;
        _notifier = notifier;
        _canary = canary;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
        _automation = automation;
    }

    public async Task RunAsync(Guid monitoredSiteId, CancellationToken cancellationToken)
    {
        var site = await _db.Sites.SingleOrDefaultAsync(s => s.Id == monitoredSiteId && s.IsEnabled, cancellationToken);
        if (site is null)
        {
            return;
        }

        var response = await _http.GetAsync(new Uri(site.Url), cancellationToken);
        var outcome = ToOutcome(response);

        // A connection-level failure may be the Worker's own outage: only count it if the canary is reachable.
        if (!outcome.IsUp && outcome.Failure is CheckFailure.Timeout or CheckFailure.Unreachable or CheckFailure.DnsFailure
            && !await _canary.IsNetworkHealthyAsync(cancellationToken))
        {
            LogInconclusive(_logger, site.WebsiteId, outcome.Failure);
            return;
        }

        var now = _timeProvider.GetUtcNow();

        var transition = site.RecordCheck(outcome, now);
        _db.Checks.Add(new CheckResult(site.Id, outcome, now));

        ProbableCause? cause = outcome.IsUp ? null : ProbableCauseAnalyzer.Analyze(outcome.Failure, outcome.HttpStatus);
        Incident? incident = null;

        if (transition == StateTransition.WentDown)
        {
            incident = new Incident(site.Id, site.WebsiteId, outcome.Failure, outcome.HttpStatus, cause!.Cause, cause.Recommendation, now);
            _db.Incidents.Add(incident);
            site.AttachIncident(incident.Id);
        }
        else if (transition == StateTransition.Recovered && site.OpenIncidentId is { } openId)
        {
            incident = await _db.Incidents.SingleOrDefaultAsync(i => i.Id == openId, cancellationToken);
            incident?.Resolve(now);
            site.AttachIncident(null);
        }

        var sslProbed = await ProbeCertificateIfDueAsync(site, now, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        LogCheck(_logger, site.WebsiteId, outcome.IsUp, outcome.HttpStatus, outcome.ResponseTimeMs, outcome.Failure);

        await NotifyAsync(site, incident, transition, now, cancellationToken);
        await PublishTransitionAsync(site, incident, transition, cancellationToken);
        await ReportFindingsAsync(site, response, cause, sslProbed, now, cancellationToken);
    }

    private async Task<bool> ProbeCertificateIfDueAsync(MonitoredSite site, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!site.IsHttps)
        {
            return false;
        }

        var due = site.SslCheckedAtUtc is null || now - site.SslCheckedAtUtc > TimeSpan.FromHours(_options.Value.SslCheckHours);
        if (!due)
        {
            return false;
        }

        var certificate = await _tlsProbe.ProbeAsync(site.Host, cancellationToken);
        site.RecordCertificate(certificate.Reachable, certificate.Valid, certificate.NotAfterUtc, certificate.Issuer, certificate.Protocol, certificate.Error, now);
        return certificate.Reachable;
    }

    private async Task NotifyAsync(MonitoredSite site, Incident? incident, StateTransition transition, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (incident is null || transition == StateTransition.None)
        {
            return;
        }

        try
        {
            if (transition == StateTransition.WentDown)
            {
                await _notifier.SiteDownAsync(site, incident, cancellationToken);
                incident.MarkDownNotified(now);
            }
            else
            {
                await _notifier.SiteRecoveredAsync(site, incident, cancellationToken);
                incident.MarkRecoveryNotified(now);
            }

            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A failing mail server must never stop monitoring; the incident stays visible in the panel.
            LogNotificationFailed(_logger, ex, site.WebsiteId);
        }
    }

    /// <summary>Down / recovery as workflow triggers (Automation); keyed by incident so a replay is stored once.</summary>
    private async Task PublishTransitionAsync(MonitoredSite site, Incident? incident, StateTransition transition, CancellationToken cancellationToken)
    {
        if (incident is null || transition == StateTransition.None)
        {
            return;
        }

        var wentDown = transition == StateTransition.WentDown;
        var data = new Dictionary<string, string?>
        {
            ["websiteId"] = site.WebsiteId.ToString(),
            ["websiteName"] = site.Name,
            ["url"] = site.Url,
            ["cause"] = incident.Cause,
            ["siteStatus"] = wentDown ? SiteAutomationData.Down : SiteAutomationData.Up,
        };
        if (wentDown)
        {
            data["httpStatus"] = incident.HttpStatus?.ToString(CultureInfo.InvariantCulture);
            data["recommendation"] = incident.Recommendation;
        }
        else
        {
            var minutes = ((incident.ResolvedAtUtc ?? incident.StartedAtUtc) - incident.StartedAtUtc).TotalMinutes;
            data["downtimeMinutes"] = Math.Round(minutes).ToString(CultureInfo.InvariantCulture);
        }

        var type = wentDown ? AutomationEventTypes.WebsiteDown : AutomationEventTypes.WebsiteRecovered;
        var key = (wentDown ? "incident-down:" : "incident-up:") + incident.Id.ToString();
        foreach (var publisher in _automation)
        {
            await publisher.PublishAsync(new AutomationEvent(type, key, data), cancellationToken);
        }
    }

    /// <summary>The agency's own threshold (ADR-048); the built-in default when settings are unavailable.</summary>
    private async Task<int> SslWarningDaysAsync(CancellationToken cancellationToken) =>
        _settings.FirstOrDefault() is { } reader
            ? (await reader.GetAsync(cancellationToken)).GetInt(SettingKeys.MonitoringSslWarningDays, SslExpiryEvent.WarningDays)
            : SslExpiryEvent.WarningDays;

    private async Task ReportFindingsAsync(
        MonitoredSite site,
        OutboundResponse response,
        ProbableCause? cause,
        bool sslProbed,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await _findings.SyncAsync(site.WebsiteId, FindingSources.Uptime, FindingRules.Uptime(site, cause), cancellationToken);

        if (sslProbed || !site.IsHttps)
        {
            await _findings.SyncAsync(site.WebsiteId, FindingSources.Ssl, FindingRules.Ssl(site, now), cancellationToken);
        }

        if (sslProbed && SslExpiryEvent.Build(site, now, await SslWarningDaysAsync(cancellationToken)) is { } expiring)
        {
            foreach (var publisher in _automation)
            {
                await publisher.PublishAsync(expiring, cancellationToken);
            }
        }

        // Headers can only be judged from a real response; while the site is down the previous findings stay.
        if (response.Completed && response.StatusCode is < 400)
        {
            await _findings.SyncAsync(site.WebsiteId, FindingSources.SecurityHeaders, FindingRules.SecurityHeaders(site, response.Headers), cancellationToken);
        }
    }

    internal static CheckOutcome ToOutcome(OutboundResponse response)
    {
        var elapsed = (int)Math.Min(int.MaxValue, response.ElapsedMilliseconds);
        if (!response.Completed)
        {
            return new CheckOutcome(false, null, elapsed, (CheckFailure)(int)response.Failure);
        }

        var isUp = response.StatusCode is >= 200 and < 400;
        return new CheckOutcome(isUp, response.StatusCode, elapsed, isUp ? CheckFailure.None : CheckFailure.HttpError);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Check of website {WebsiteId} ignored ({Failure}): the Worker's network canary is down")]
    private static partial void LogInconclusive(ILogger logger, Guid websiteId, CheckFailure failure);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Checked website {WebsiteId}: up={IsUp} status={Status} {ElapsedMs} ms failure={Failure}")]
    private static partial void LogCheck(ILogger logger, Guid websiteId, bool isUp, int? status, int elapsedMs, CheckFailure failure);

    [LoggerMessage(Level = LogLevel.Error, Message = "Sending monitoring notification failed for website {WebsiteId}")]
    private static partial void LogNotificationFailed(ILogger logger, Exception exception, Guid websiteId);
}
