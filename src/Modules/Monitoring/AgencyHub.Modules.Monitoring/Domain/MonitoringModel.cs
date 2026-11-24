using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Monitoring.Domain;

internal enum SiteState
{
    Unknown = 0,
    Up = 1,
    Down = 2,
}

/// <summary>Why a check failed (mirrors the outbound layer; the domain stays free of infrastructure types).</summary>
internal enum CheckFailure
{
    None = 0,
    DnsFailure = 1,
    BlockedAddress = 2,
    ConnectionRefused = 3,
    Unreachable = 4,
    Timeout = 5,
    TlsError = 6,
    TooManyRedirects = 7,
    RedirectBlocked = 8,
    ProtocolError = 9,
    HttpError = 10,
}

internal enum StateTransition
{
    None,
    WentDown,
    Recovered,
}

internal sealed record CheckOutcome(bool IsUp, int? HttpStatus, int ResponseTimeMs, CheckFailure Failure);

/// <summary>Monitoring state of one website. Copied fields (name, URL) are kept in sync by the scheduler.</summary>
internal sealed class MonitoredSite : Entity, ITenantOwned
{
    /// <summary>Consecutive failed checks before a site is declared down (avoids alarms on a single blip).</summary>
    public const int FailureThreshold = 2;

    /// <summary>While down, re-check at least this often so recovery is noticed quickly.</summary>
    public static readonly TimeSpan DownRecheckInterval = TimeSpan.FromSeconds(60);

    private MonitoredSite()
    {
    }

    public MonitoredSite(Guid websiteId, string name, string url, string host, int intervalSeconds, DateTimeOffset now)
    {
        WebsiteId = websiteId;
        UpdateTarget(name, url, host);
        IntervalSeconds = intervalSeconds;
        IsEnabled = true;
        NextCheckAtUtc = now;
    }

    public Guid AgencyId { get; private set; }

    public Guid WebsiteId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Url { get; private set; } = string.Empty;

    public string Host { get; private set; } = string.Empty;

    public bool IsEnabled { get; private set; }

    public int IntervalSeconds { get; private set; }

    public DateTimeOffset NextCheckAtUtc { get; private set; }

    public DateTimeOffset? LastCheckedAtUtc { get; private set; }

    public SiteState State { get; private set; }

    public int ConsecutiveFailures { get; private set; }

    public int? LastHttpStatus { get; private set; }

    public int? LastResponseTimeMs { get; private set; }

    public CheckFailure LastFailure { get; private set; }

    public Guid? OpenIncidentId { get; private set; }

    public DateTimeOffset? SslCheckedAtUtc { get; private set; }

    public DateTimeOffset? SslNotAfterUtc { get; private set; }

    public bool? SslValid { get; private set; }

    public string? SslIssuer { get; private set; }

    public string? SslProtocol { get; private set; }

    public string? SslError { get; private set; }

    public bool IsHttps => Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    public void UpdateTarget(string name, string url, string host)
    {
        Name = name;
        Url = url;
        Host = host;
    }

    public void Enable(DateTimeOffset now)
    {
        if (!IsEnabled)
        {
            IsEnabled = true;
            NextCheckAtUtc = now;
        }
    }

    public void Disable() => IsEnabled = false;

    public void RequestImmediateCheck(DateTimeOffset now) => NextCheckAtUtc = now;

    /// <summary>Applies a check result and reports whether the site went down or recovered.</summary>
    public StateTransition RecordCheck(CheckOutcome outcome, DateTimeOffset now)
    {
        LastCheckedAtUtc = now;
        LastHttpStatus = outcome.HttpStatus;
        LastResponseTimeMs = outcome.ResponseTimeMs;
        LastFailure = outcome.Failure;

        var transition = StateTransition.None;
        if (outcome.IsUp)
        {
            ConsecutiveFailures = 0;
            if (State == SiteState.Down)
            {
                transition = StateTransition.Recovered;
            }

            State = SiteState.Up;
        }
        else
        {
            ConsecutiveFailures++;
            if (ConsecutiveFailures >= FailureThreshold && State != SiteState.Down)
            {
                State = SiteState.Down;
                transition = StateTransition.WentDown;
            }
        }

        var interval = TimeSpan.FromSeconds(IntervalSeconds);
        if (State == SiteState.Down || ConsecutiveFailures > 0)
        {
            interval = interval < DownRecheckInterval ? interval : DownRecheckInterval;
        }

        NextCheckAtUtc = now.Add(interval);
        return transition;
    }

    public void AttachIncident(Guid? incidentId) => OpenIncidentId = incidentId;

    public void RecordCertificate(bool reachable, bool valid, DateTimeOffset? notAfter, string? issuer, string? protocol, string? error, DateTimeOffset now)
    {
        SslCheckedAtUtc = now;
        SslValid = reachable ? valid : null;
        SslNotAfterUtc = notAfter;
        SslIssuer = issuer;
        SslProtocol = protocol;
        SslError = error;
    }
}

internal sealed class CheckResult : Entity, ITenantOwned
{
    private CheckResult()
    {
    }

    public CheckResult(Guid monitoredSiteId, CheckOutcome outcome, DateTimeOffset now)
    {
        MonitoredSiteId = monitoredSiteId;
        CheckedAtUtc = now;
        IsUp = outcome.IsUp;
        HttpStatus = outcome.HttpStatus;
        ResponseTimeMs = outcome.ResponseTimeMs;
        Failure = outcome.Failure;
    }

    public Guid AgencyId { get; private set; }

    public Guid MonitoredSiteId { get; private set; }

    public DateTimeOffset CheckedAtUtc { get; private set; }

    public bool IsUp { get; private set; }

    public int? HttpStatus { get; private set; }

    public int ResponseTimeMs { get; private set; }

    public CheckFailure Failure { get; private set; }
}

internal sealed class Incident : Entity, ITenantOwned
{
    public const int TextMaxLength = 500;

    private Incident()
    {
    }

    public Incident(Guid monitoredSiteId, Guid websiteId, CheckFailure failure, int? httpStatus, string cause, string recommendation, DateTimeOffset startedAt)
    {
        MonitoredSiteId = monitoredSiteId;
        WebsiteId = websiteId;
        Failure = failure;
        HttpStatus = httpStatus;
        Cause = cause;
        Recommendation = recommendation;
        StartedAtUtc = startedAt;
    }

    public Guid AgencyId { get; private set; }

    public Guid MonitoredSiteId { get; private set; }

    public Guid WebsiteId { get; private set; }

    public DateTimeOffset StartedAtUtc { get; private set; }

    public DateTimeOffset? ResolvedAtUtc { get; private set; }

    public CheckFailure Failure { get; private set; }

    public int? HttpStatus { get; private set; }

    public string Cause { get; private set; } = string.Empty;

    public string Recommendation { get; private set; } = string.Empty;

    public DateTimeOffset? DownNotifiedAtUtc { get; private set; }

    public DateTimeOffset? RecoveryNotifiedAtUtc { get; private set; }

    public void Resolve(DateTimeOffset now) => ResolvedAtUtc = now;

    public void MarkDownNotified(DateTimeOffset now) => DownNotifiedAtUtc = now;

    public void MarkRecoveryNotified(DateTimeOffset now) => RecoveryNotifiedAtUtc = now;
}
