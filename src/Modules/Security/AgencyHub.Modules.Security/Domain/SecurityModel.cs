using System.Security.Cryptography;
using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Security.Domain;

internal enum VerificationStatus
{
    /// <summary>Token issued, the owner has not asked for a check yet.</summary>
    Pending = 1,
    /// <summary>A check was requested; the Worker picks it up within seconds.</summary>
    Checking = 2,
    Verified = 3,
    Failed = 4,
}

internal enum VerificationMethod
{
    DnsTxt = 1,
    File = 2,
}

internal enum ScanStatus
{
    Running = 1,
    Completed = 2,
    Failed = 3,
}

/// <summary>
/// Security profile of one website: ownership verification (prerequisite for any active request beyond the
/// home page), scan scheduling and the approved third-party script hosts (change-monitoring baseline).
/// </summary>
internal sealed class SecuritySite : Entity, ITenantOwned, IAuditableEntity
{
    public const int HostMaxLength = 253;
    public const int TokenLength = 32;
    public const int ErrorMaxLength = 500;
    public const int HostsMaxLength = 4000;
    public static readonly TimeSpan RecheckInterval = TimeSpan.FromDays(7);

    private SecuritySite()
    {
    }

    public SecuritySite(Guid websiteId, string name, string url)
    {
        WebsiteId = websiteId;
        IsEnabled = true;
        UpdateTarget(name, url);
        IssueToken();
    }

    public Guid AgencyId { get; private set; }

    public Guid WebsiteId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Url { get; private set; } = string.Empty;

    public string Host { get; private set; } = string.Empty;

    public bool IsEnabled { get; private set; }

    public string VerificationToken { get; private set; } = string.Empty;

    public VerificationStatus VerificationStatus { get; private set; }

    public VerificationMethod? VerificationMethod { get; private set; }

    public DateTimeOffset? VerificationRequestedAtUtc { get; private set; }

    public DateTimeOffset? VerifiedAtUtc { get; private set; }

    public DateTimeOffset? VerificationCheckedAtUtc { get; private set; }

    public string? VerificationError { get; private set; }

    /// <summary>Space-separated script hosts accepted by the agency. Null until the first snapshot sets the baseline.</summary>
    public string? ApprovedScriptHosts { get; private set; }

    public DateTimeOffset? ScanRequestedAtUtc { get; private set; }

    public DateTimeOffset? LastScanAtUtc { get; private set; }

    public DateTimeOffset? NextScanAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public bool IsVerified => VerificationStatus == VerificationStatus.Verified;

    public string ExpectedTxtValue => $"agencyhub-verification={VerificationToken}";

    /// <summary>
    /// Keeps name/URL in sync with the Website module. A different host invalidates the proof of ownership:
    /// verification starts over and the change-monitoring baseline is dropped.
    /// </summary>
    public void UpdateTarget(string name, string url)
    {
        var host = new Uri(url).Host.ToLowerInvariant();
        var hostChanged = Host.Length > 0 && !string.Equals(Host, host, StringComparison.Ordinal);
        Name = name;
        Url = url;
        Host = host;
        if (hostChanged)
        {
            IssueToken();
            ApprovedScriptHosts = null;
        }
    }

    public void Enable() => IsEnabled = true;

    public void Disable() => IsEnabled = false;

    /// <summary>New random token; any previous proof is void.</summary>
    public void IssueToken()
    {
        VerificationToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(TokenLength / 2));
        VerificationStatus = VerificationStatus.Pending;
        VerificationMethod = null;
        VerifiedAtUtc = null;
        VerificationError = null;
        VerificationRequestedAtUtc = null;
        NextScanAtUtc = null;
    }

    public void RequestVerificationCheck(DateTimeOffset now)
    {
        VerificationStatus = IsVerified ? VerificationStatus.Verified : VerificationStatus.Checking;
        VerificationRequestedAtUtc = now;
    }

    public void MarkVerified(VerificationMethod method, DateTimeOffset now)
    {
        var first = !IsVerified;
        VerificationStatus = VerificationStatus.Verified;
        VerificationMethod = method;
        VerifiedAtUtc = first ? now : VerifiedAtUtc;
        VerificationCheckedAtUtc = now;
        VerificationRequestedAtUtc = null;
        VerificationError = null;
        if (first)
        {
            NextScanAtUtc = now; // scan right after the first successful verification
        }
    }

    /// <summary>Also used when a weekly re-check no longer finds the proof: active scanning stops.</summary>
    public void MarkVerificationFailed(string error, DateTimeOffset now)
    {
        VerificationStatus = VerificationStatus.Failed;
        VerificationCheckedAtUtc = now;
        VerificationRequestedAtUtc = null;
        VerificationError = error.Length <= ErrorMaxLength ? error : error[..ErrorMaxLength];
        NextScanAtUtc = null;
        ScanRequestedAtUtc = null;
    }

    public bool NeedsVerificationCheck(DateTimeOffset now) =>
        IsEnabled && (VerificationRequestedAtUtc is not null
            || (IsVerified && (VerificationCheckedAtUtc is null || now - VerificationCheckedAtUtc >= RecheckInterval)));

    public void RequestScan(DateTimeOffset now) => ScanRequestedAtUtc = now;

    public bool IsScanDue(DateTimeOffset now) =>
        IsEnabled && IsVerified && (ScanRequestedAtUtc is not null || (NextScanAtUtc is { } next && next <= now));

    public void ScanFinished(DateTimeOffset now, TimeSpan interval)
    {
        LastScanAtUtc = now;
        NextScanAtUtc = now.Add(interval);
        ScanRequestedAtUtc = null;
    }

    public IReadOnlySet<string> ApprovedHosts() =>
        (ApprovedScriptHosts ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public bool HasBaseline => ApprovedScriptHosts is not null;

    public void ApproveScriptHosts(IEnumerable<string> hosts)
    {
        var joined = string.Join(' ', hosts.Select(h => h.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal));
        ApprovedScriptHosts = joined.Length <= HostsMaxLength ? joined : joined[..HostsMaxLength];
    }
}

/// <summary>One active scan run and what it observed about the server/CMS.</summary>
internal sealed class SecurityScan : Entity, ITenantOwned
{
    public const int TextMaxLength = 200;

    private SecurityScan()
    {
    }

    public SecurityScan(Guid websiteId, DateTimeOffset startedAtUtc)
    {
        WebsiteId = websiteId;
        StartedAtUtc = startedAtUtc;
        Status = ScanStatus.Running;
    }

    public Guid AgencyId { get; private set; }

    public Guid WebsiteId { get; private set; }

    public ScanStatus Status { get; private set; }

    public DateTimeOffset StartedAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    public int RequestCount { get; private set; }

    public int FindingCount { get; private set; }

    public string? Cms { get; private set; }

    public string? CmsVersion { get; private set; }

    public string? ServerHeader { get; private set; }

    public string? PoweredBy { get; private set; }

    public string? FailureReason { get; private set; }

    public void Complete(DateTimeOffset now, int requests, int findings, string? cms, string? cmsVersion, string? server, string? poweredBy)
    {
        Status = ScanStatus.Completed;
        CompletedAtUtc = now;
        RequestCount = requests;
        FindingCount = findings;
        Cms = Cut(cms);
        CmsVersion = Cut(cmsVersion);
        ServerHeader = Cut(server);
        PoweredBy = Cut(poweredBy);
    }

    public void Fail(DateTimeOffset now, int requests, string reason)
    {
        Status = ScanStatus.Failed;
        CompletedAtUtc = now;
        RequestCount = requests;
        FailureReason = Cut(reason);
    }

    private static string? Cut(string? value) => value is null ? null : value.Length <= TextMaxLength ? value : value[..TextMaxLength];
}

/// <summary>Home page fingerprint per scan, for change monitoring (content hash, title, external script hosts).</summary>
internal sealed class SiteSnapshot : Entity, ITenantOwned
{
    public const int TitleMaxLength = 300;
    public const int SummaryMaxLength = 1000;

    private SiteSnapshot()
    {
    }

    public SiteSnapshot(Guid websiteId, DateTimeOffset capturedAtUtc, string? title, string contentHash, IEnumerable<string> scriptHosts, string? changeSummary)
    {
        WebsiteId = websiteId;
        CapturedAtUtc = capturedAtUtc;
        Title = title is null ? null : title.Length <= TitleMaxLength ? title : title[..TitleMaxLength];
        ContentHash = contentHash;
        var hosts = string.Join(' ', scriptHosts.Order(StringComparer.Ordinal));
        ScriptHosts = hosts.Length <= SecuritySite.HostsMaxLength ? hosts : hosts[..SecuritySite.HostsMaxLength];
        ChangeSummary = changeSummary is null ? null : changeSummary.Length <= SummaryMaxLength ? changeSummary : changeSummary[..SummaryMaxLength];
    }

    public Guid AgencyId { get; private set; }

    public Guid WebsiteId { get; private set; }

    public DateTimeOffset CapturedAtUtc { get; private set; }

    public string? Title { get; private set; }

    public string ContentHash { get; private set; } = string.Empty;

    public string ScriptHosts { get; private set; } = string.Empty;

    /// <summary>Null when nothing changed since the previous snapshot.</summary>
    public string? ChangeSummary { get; private set; }

    public IReadOnlyList<string> Hosts() => ScriptHosts.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
