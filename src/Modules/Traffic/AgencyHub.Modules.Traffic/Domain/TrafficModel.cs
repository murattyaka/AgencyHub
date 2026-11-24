using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Traffic.Domain;

/// <summary>The agency's Google account link (GA4 + Search Console, read-only scopes). The refresh token is stored encrypted.</summary>
internal sealed class GoogleConnection : Entity, ITenantOwned, IAuditableEntity
{
    public const int ProtectedMaxLength = 4000;

    private GoogleConnection()
    {
    }

    public GoogleConnection(string refreshTokenProtected, string scopes, Guid? connectedBy, DateTimeOffset now)
    {
        RefreshTokenProtected = refreshTokenProtected;
        Scopes = scopes;
        ConnectedBy = connectedBy;
        ConnectedAtUtc = now;
    }

    public Guid AgencyId { get; private set; }

    public string RefreshTokenProtected { get; private set; } = string.Empty;

    public string Scopes { get; private set; } = string.Empty;

    public Guid? ConnectedBy { get; private set; }

    public DateTimeOffset ConnectedAtUtc { get; private set; }

    public string? LastError { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Replace(string refreshTokenProtected, string scopes, Guid? connectedBy, DateTimeOffset now)
    {
        RefreshTokenProtected = refreshTokenProtected;
        Scopes = scopes;
        ConnectedBy = connectedBy;
        ConnectedAtUtc = now;
        LastError = null;
    }

    public void RecordError(string? error) => LastError = error is null ? null : error.Length <= 300 ? error : error[..300];
}

/// <summary>Which analytics sources belong to a website. Clarity's API token is per project and stored encrypted.</summary>
internal sealed class TrafficSource : Entity, ITenantOwned, IAuditableEntity
{
    private TrafficSource()
    {
    }

    public TrafficSource(Guid websiteId)
    {
        WebsiteId = websiteId;
    }

    public Guid AgencyId { get; private set; }

    public Guid WebsiteId { get; private set; }

    /// <summary>"properties/123456789".</summary>
    public string? Ga4PropertyId { get; private set; }

    /// <summary>"https://www.example.com/" or "sc-domain:example.com".</summary>
    public string? SearchConsoleSite { get; private set; }

    public string? ClarityProjectId { get; private set; }

    public string? ClarityTokenProtected { get; private set; }

    public DateTimeOffset? LastCollectedAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public bool HasAnySource => Ga4PropertyId is not null || SearchConsoleSite is not null || ClarityTokenProtected is not null;

    public void SetGoogle(string? ga4PropertyId, string? searchConsoleSite)
    {
        Ga4PropertyId = string.IsNullOrWhiteSpace(ga4PropertyId) ? null : ga4PropertyId.Trim();
        SearchConsoleSite = string.IsNullOrWhiteSpace(searchConsoleSite) ? null : searchConsoleSite.Trim();
    }

    public void SetClarity(string? projectId, string? tokenProtected)
    {
        ClarityProjectId = string.IsNullOrWhiteSpace(projectId) ? null : projectId.Trim();
        ClarityTokenProtected = tokenProtected;
    }

    public void Collected(DateTimeOffset now) => LastCollectedAtUtc = now;
}

/// <summary>One collection run: last-28-day GA4 and Search Console summaries, Clarity live insights (last 3 days).</summary>
internal sealed class TrafficSnapshot : Entity, ITenantOwned
{
    private TrafficSnapshot()
    {
    }

    public TrafficSnapshot(Guid websiteId, DateTimeOffset capturedAtUtc, string? ga4Json, string? searchConsoleJson, string? clarityJson, string? errors)
    {
        WebsiteId = websiteId;
        CapturedAtUtc = capturedAtUtc;
        Ga4Json = ga4Json;
        SearchConsoleJson = searchConsoleJson;
        ClarityJson = clarityJson;
        Errors = errors is null ? null : errors.Length <= 1000 ? errors : errors[..1000];
    }

    public Guid AgencyId { get; private set; }

    public Guid WebsiteId { get; private set; }

    public DateTimeOffset CapturedAtUtc { get; private set; }

    public string? Ga4Json { get; private set; }

    public string? SearchConsoleJson { get; private set; }

    public string? ClarityJson { get; private set; }

    public string? Errors { get; private set; }
}
