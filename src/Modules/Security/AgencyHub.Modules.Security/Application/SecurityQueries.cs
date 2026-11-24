using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Security.Domain;
using AgencyHub.Modules.Security.Infrastructure;
using AgencyHub.Modules.Website.Contracts;
using AgencyHub.SharedKernel.Errors;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Security.Application;

internal sealed record VerificationInfo(
    VerificationStatus Status,
    VerificationMethod? Method,
    string Token,
    string TxtName,
    string TxtValue,
    string FileUrl,
    DateTimeOffset? VerifiedAtUtc,
    DateTimeOffset? CheckedAtUtc,
    string? Error);

internal sealed record ScanInfo(
    Guid Id,
    ScanStatus Status,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    int RequestCount,
    int FindingCount,
    string? Cms,
    string? CmsVersion,
    string? ServerHeader,
    string? PoweredBy,
    string? FailureReason);

internal sealed record SeverityCounts(int Critical, int High, int Medium, int Low);

internal sealed record SecuritySiteResponse(
    Guid WebsiteId,
    string Name,
    string Url,
    int RiskScore,
    SeverityCounts OpenFindings,
    VerificationInfo? Verification,
    ScanInfo? LastScan,
    DateTimeOffset? NextScanAtUtc,
    bool ScanRequested,
    IReadOnlyList<string> UnapprovedScriptHosts);

internal sealed record SecurityOverviewResponse(int Sites, int VerifiedSites, int AverageRiskScore, int CriticalFindings, int HighFindings);

internal sealed record SnapshotResponse(Guid Id, DateTimeOffset CapturedAtUtc, string? Title, IReadOnlyList<string> ScriptHosts, string? ChangeSummary);

internal sealed record SecurityFindingResponse(Guid ActionId, string Source, FindingSeverity Severity, string Title, string Evidence, string Recommendation);

/// <summary>API side of the Security Center (read models + owner commands). Tenant-scoped through query filters.</summary>
internal sealed class SecurityQueries
{
    private readonly SecurityModuleDbContext _db;
    private readonly IWebsiteDirectory _websites;
    private readonly IActionDirectory _actions;
    private readonly TimeProvider _timeProvider;

    public SecurityQueries(SecurityModuleDbContext db, IWebsiteDirectory websites, IActionDirectory actions, TimeProvider timeProvider)
    {
        _db = db;
        _websites = websites;
        _actions = actions;
        _timeProvider = timeProvider;
    }

    public async Task<IReadOnlyList<SecuritySiteResponse>> SitesAsync(CancellationToken cancellationToken)
    {
        var websites = await _websites.GetSummariesAsync(null, cancellationToken);
        var sites = await _db.Sites.AsNoTracking().ToDictionaryAsync(s => s.WebsiteId, cancellationToken);
        var lastScans = await _db.Scans.AsNoTracking()
            .GroupBy(s => s.WebsiteId)
            .Select(g => g.OrderByDescending(s => s.StartedAtUtc).First())
            .ToDictionaryAsync(s => s.WebsiteId, cancellationToken);
        var latestSnapshots = await _db.Snapshots.AsNoTracking()
            .GroupBy(s => s.WebsiteId)
            .Select(g => g.OrderByDescending(s => s.CapturedAtUtc).First())
            .ToDictionaryAsync(s => s.WebsiteId, cancellationToken);
        var findings = await OpenSecurityFindingsAsync(cancellationToken);

        return websites.Select(w =>
        {
            sites.TryGetValue(w.Id, out var site);
            lastScans.TryGetValue(w.Id, out var scan);
            latestSnapshots.TryGetValue(w.Id, out var snapshot);
            var open = findings.Where(f => f.WebsiteId == w.Id).Select(f => f.Severity).ToList();
            var unapproved = site is { HasBaseline: true } && snapshot is not null
                ? snapshot.Hosts().Where(h => !site.ApprovedHosts().Contains(h)).ToList()
                : [];

            return new SecuritySiteResponse(
                w.Id,
                w.Name,
                w.Url,
                RiskScore.Calculate(open),
                Count(open),
                site is null ? null : ToVerification(site),
                scan is null ? null : new ScanInfo(scan.Id, scan.Status, scan.StartedAtUtc, scan.CompletedAtUtc, scan.RequestCount, scan.FindingCount, scan.Cms, scan.CmsVersion, scan.ServerHeader, scan.PoweredBy, scan.FailureReason),
                site?.NextScanAtUtc,
                site?.ScanRequestedAtUtc is not null,
                unapproved);
        }).ToList();
    }

    public async Task<SecurityOverviewResponse> OverviewAsync(CancellationToken cancellationToken)
    {
        var websites = await _websites.GetSummariesAsync(null, cancellationToken);
        var verified = await _db.Sites.CountAsync(s => s.VerificationStatus == VerificationStatus.Verified, cancellationToken);
        var findings = await OpenSecurityFindingsAsync(cancellationToken);
        var scores = websites.Select(w => RiskScore.Calculate(findings.Where(f => f.WebsiteId == w.Id).Select(f => f.Severity))).ToList();
        return new SecurityOverviewResponse(
            websites.Count,
            verified,
            scores.Count == 0 ? 0 : (int)Math.Round(scores.Average()),
            findings.Count(f => f.Severity == FindingSeverity.Critical),
            findings.Count(f => f.Severity == FindingSeverity.High));
    }

    public async Task<IReadOnlyList<SecurityFindingResponse>> FindingsAsync(Guid websiteId, CancellationToken cancellationToken) =>
        (await OpenSecurityFindingsAsync(cancellationToken))
            .Where(f => f.WebsiteId == websiteId)
            .Select(f => new SecurityFindingResponse(f.Id, f.Source, f.Severity, f.Title, f.Evidence, f.Recommendation))
            .ToList();

    public async Task<IReadOnlyList<SnapshotResponse>> ChangesAsync(Guid websiteId, CancellationToken cancellationToken)
    {
        await EnsureWebsiteAsync(websiteId, cancellationToken);
        var snapshots = await _db.Snapshots.AsNoTracking()
            .Where(s => s.WebsiteId == websiteId)
            .OrderByDescending(s => s.CapturedAtUtc)
            .Take(30)
            .ToListAsync(cancellationToken);
        return snapshots.Select(s => new SnapshotResponse(s.Id, s.CapturedAtUtc, s.Title, s.Hosts(), s.ChangeSummary)).ToList();
    }

    public async Task<IReadOnlyList<ScanInfo>> ScansAsync(Guid websiteId, CancellationToken cancellationToken)
    {
        await EnsureWebsiteAsync(websiteId, cancellationToken);
        return await _db.Scans.AsNoTracking()
            .Where(s => s.WebsiteId == websiteId)
            .OrderByDescending(s => s.StartedAtUtc)
            .Take(20)
            .Select(s => new ScanInfo(s.Id, s.Status, s.StartedAtUtc, s.CompletedAtUtc, s.RequestCount, s.FindingCount, s.Cms, s.CmsVersion, s.ServerHeader, s.PoweredBy, s.FailureReason))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Returns (and creates on first call) the verification instructions for a website.</summary>
    public async Task<VerificationInfo> GetOrCreateVerificationAsync(Guid websiteId, CancellationToken cancellationToken)
    {
        var site = await GetOrCreateSiteAsync(websiteId, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        return ToVerification(site);
    }

    public async Task<VerificationInfo> RequestVerificationCheckAsync(Guid websiteId, CancellationToken cancellationToken)
    {
        var site = await GetOrCreateSiteAsync(websiteId, cancellationToken);
        site.RequestVerificationCheck(_timeProvider.GetUtcNow());
        await _db.SaveChangesAsync(cancellationToken);
        return ToVerification(site);
    }

    /// <summary>Issues a new token. Use when the old one leaked or the site changed hands: scanning stops until re-verified.</summary>
    public async Task<VerificationInfo> ResetVerificationAsync(Guid websiteId, CancellationToken cancellationToken)
    {
        var site = await GetOrCreateSiteAsync(websiteId, cancellationToken);
        site.IssueToken();
        await _db.SaveChangesAsync(cancellationToken);
        return ToVerification(site);
    }

    public async Task RequestScanAsync(Guid websiteId, CancellationToken cancellationToken)
    {
        var site = await _db.Sites.SingleOrDefaultAsync(s => s.WebsiteId == websiteId, cancellationToken);
        if (site is null)
        {
            await EnsureWebsiteAsync(websiteId, cancellationToken);
        }

        if (site is not { IsVerified: true })
        {
            throw new BusinessRuleException("Active scans run only on websites whose ownership is verified.");
        }

        site.RequestScan(_timeProvider.GetUtcNow());
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Accepts the script hosts of the latest snapshot as legitimate and re-scans to close the finding.</summary>
    public async Task ApproveScriptsAsync(Guid websiteId, CancellationToken cancellationToken)
    {
        var site = await _db.Sites.SingleOrDefaultAsync(s => s.WebsiteId == websiteId, cancellationToken)
            ?? throw new NotFoundException("Website", websiteId);
        var latest = await _db.Snapshots.AsNoTracking().Where(s => s.WebsiteId == websiteId).OrderByDescending(s => s.CapturedAtUtc).FirstOrDefaultAsync(cancellationToken)
            ?? throw new BusinessRuleException("There is no scan result to approve yet.");

        site.ApproveScriptHosts(site.ApprovedHosts().Concat(latest.Hosts()));
        if (site.IsVerified)
        {
            site.RequestScan(_timeProvider.GetUtcNow());
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<SecuritySite> GetOrCreateSiteAsync(Guid websiteId, CancellationToken cancellationToken)
    {
        var site = await _db.Sites.SingleOrDefaultAsync(s => s.WebsiteId == websiteId, cancellationToken);
        if (site is not null)
        {
            return site;
        }

        // The Website module is the source of truth (and tenant-scoped: foreign ids are "not found").
        var website = await EnsureWebsiteAsync(websiteId, cancellationToken);
        site = new SecuritySite(website.Id, website.Name, website.Url);
        _db.Sites.Add(site);
        return site;
    }

    private async Task<WebsiteSummary> EnsureWebsiteAsync(Guid websiteId, CancellationToken cancellationToken) =>
        (await _websites.GetSummariesAsync([websiteId], cancellationToken)).SingleOrDefault()
        ?? throw new NotFoundException("Website", websiteId);

    private async Task<IReadOnlyList<ActionReference>> OpenSecurityFindingsAsync(CancellationToken cancellationToken) =>
        (await _actions.ListOpenAsync(500, cancellationToken)).Where(a => RiskScore.Sources.Contains(a.Source)).ToList();

    private static SeverityCounts Count(IReadOnlyCollection<FindingSeverity> severities) =>
        new(
            severities.Count(s => s == FindingSeverity.Critical),
            severities.Count(s => s == FindingSeverity.High),
            severities.Count(s => s == FindingSeverity.Medium),
            severities.Count(s => s == FindingSeverity.Low));

    private static VerificationInfo ToVerification(SecuritySite site) =>
        new(
            site.VerificationStatus,
            site.VerificationMethod,
            site.VerificationToken,
            OwnershipVerifier.TxtPrefix + site.Host,
            site.ExpectedTxtValue,
            new Uri(new Uri(site.Url), OwnershipVerifier.FilePath).ToString(),
            site.VerifiedAtUtc,
            site.VerificationCheckedAtUtc,
            site.VerificationError);
}
