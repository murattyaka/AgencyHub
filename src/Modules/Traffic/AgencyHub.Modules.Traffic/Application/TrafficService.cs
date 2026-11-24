using System.Security.Cryptography;
using System.Text.Json;
using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Insights.Contracts;
using AgencyHub.Modules.Traffic.Domain;
using AgencyHub.Modules.Traffic.Infrastructure;
using AgencyHub.Modules.Website.Contracts;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Security;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Traffic.Application;

internal sealed record TrafficStatusResponse(bool GoogleConfigured, bool GoogleConnected, DateTimeOffset? ConnectedAtUtc, string? LastError);

internal sealed record ConnectResponse(string Url);

internal sealed record GooglePropertiesResponse(IReadOnlyList<GoogleProperty> Ga4, IReadOnlyList<GoogleProperty> SearchConsole);

/// <param name="Ga4PropertyId">"properties/123456789" or empty.</param>
/// <param name="SearchConsoleSite">Search Console property URL or "sc-domain:…".</param>
/// <param name="ClarityProjectId">Clarity project id (for the dashboard link).</param>
/// <param name="ClarityToken">Write-only. Null/empty keeps the stored token; "-" removes it.</param>
internal sealed record TrafficSourceRequest(string? Ga4PropertyId, string? SearchConsoleSite, string? ClarityProjectId, string? ClarityToken);

internal sealed record TrafficSiteResponse(
    Guid WebsiteId,
    string Name,
    string Url,
    string? Ga4PropertyId,
    string? SearchConsoleSite,
    string? ClarityProjectId,
    bool ClarityConnected,
    DateTimeOffset? CapturedAtUtc,
    Ga4Summary? Ga4,
    SearchConsoleSummary? SearchConsole,
    ClaritySummary? Clarity,
    string? Errors);

/// <summary>Encrypts Google refresh tokens, Clarity tokens and the OAuth state (one key ring for API and Worker).</summary>
internal sealed class TrafficSecrets
{
    private readonly IDataProtector _tokens;
    private readonly ITimeLimitedDataProtector _state;

    public TrafficSecrets(IDataProtectionProvider provider)
    {
        _tokens = provider.CreateProtector("AgencyHub.Traffic.Token.v1");
        _state = provider.CreateProtector("AgencyHub.Traffic.OAuthState.v1").ToTimeLimitedDataProtector();
    }

    public string Protect(string value) => _tokens.Protect(value);

    public string? Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            return _tokens.Unprotect(value);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>10-minute state bound to agency and user; tampered or expired states are rejected.</summary>
    public string CreateState(Guid agencyId, Guid userId) =>
        _state.Protect($"{agencyId:N}|{userId:N}|{Convert.ToHexString(RandomNumberGenerator.GetBytes(8))}", TimeSpan.FromMinutes(10));

    public (Guid AgencyId, Guid UserId)? ReadState(string? state)
    {
        if (string.IsNullOrEmpty(state) || state.Length > 2048)
        {
            return null;
        }

        try
        {
            var parts = _state.Unprotect(state).Split('|');
            return parts.Length == 3 && Guid.TryParseExact(parts[0], "N", out var agency) && Guid.TryParseExact(parts[1], "N", out var user) ? (agency, user) : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>Traffic and behaviour (V4): Google connection, per-site source mapping, collection and read model.</summary>
internal sealed partial class TrafficService
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly TrafficModuleDbContext _db;
    private readonly IGoogleApi _google;
    private readonly IClarityApi _clarity;
    private readonly TrafficSecrets _secrets;
    private readonly IWebsiteDirectory _websites;
    private readonly ICurrentUser _currentUser;
    private readonly ITenantContext _tenant;
    private readonly ITenantContextSetter _tenantSetter;
    private readonly IOptions<GoogleOAuthOptions> _oauth;
    private readonly IOptions<WebClientOptions> _web;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TrafficService> _logger;

    public TrafficService(
        TrafficModuleDbContext db,
        IGoogleApi google,
        IClarityApi clarity,
        TrafficSecrets secrets,
        IWebsiteDirectory websites,
        ICurrentUser currentUser,
        ITenantContext tenant,
        ITenantContextSetter tenantSetter,
        IOptions<GoogleOAuthOptions> oauth,
        IOptions<WebClientOptions> web,
        TimeProvider timeProvider,
        ILogger<TrafficService> logger)
    {
        _db = db;
        _google = google;
        _clarity = clarity;
        _secrets = secrets;
        _websites = websites;
        _currentUser = currentUser;
        _tenant = tenant;
        _tenantSetter = tenantSetter;
        _oauth = oauth;
        _web = web;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    private string RedirectUri => string.IsNullOrWhiteSpace(_oauth.Value.RedirectUri) ? _web.Value.Link("api/v1/traffic/google/callback") : _oauth.Value.RedirectUri;

    public async Task<TrafficStatusResponse> StatusAsync(CancellationToken cancellationToken)
    {
        var connection = await _db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return new TrafficStatusResponse(_oauth.Value.IsConfigured, connection is not null, connection?.ConnectedAtUtc, connection?.LastError);
    }

    public ConnectResponse ConnectUrl()
    {
        if (!_oauth.Value.IsConfigured)
        {
            throw new BusinessRuleException("Google OAuth is not configured on the server (Google:ClientId / Google:ClientSecret).");
        }

        var state = _secrets.CreateState(_tenant.AgencyId ?? throw new ForbiddenAccessException(), _currentUser.UserId ?? throw new AuthenticationFailedException());
        var query = string.Join('&', new Dictionary<string, string>
        {
            ["client_id"] = _oauth.Value.ClientId!,
            ["redirect_uri"] = RedirectUri,
            ["response_type"] = "code",
            ["scope"] = GoogleApi.Scopes,
            ["access_type"] = "offline",
            ["prompt"] = "consent",
            ["include_granted_scopes"] = "true",
            ["state"] = state,
        }.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
        return new ConnectResponse($"https://accounts.google.com/o/oauth2/v2/auth?{query}");
    }

    /// <summary>
    /// Anonymous browser redirect from Google. The encrypted state proves which agency/admin started the flow;
    /// the result is always a redirect into the web client, never data.
    /// </summary>
    public async Task<string> CompleteAsync(string? code, string? state, string? error, CancellationToken cancellationToken)
    {
        var target = _web.Value.Link("traffic");
        var parsed = _secrets.ReadState(state);
        if (parsed is null)
        {
            return target + "?google=invalid";
        }

        if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code) || code.Length > 1024)
        {
            return target + "?google=denied";
        }

        _tenantSetter.SetTenant(parsed.Value.AgencyId);
        var exchanged = await _google.ExchangeCodeAsync(code, RedirectUri, cancellationToken);
        if (exchanged.Error is not null)
        {
            LogExchangeFailed(_logger, parsed.Value.AgencyId, exchanged.Error ?? "unknown");
            return target + "?google=failed";
        }

        var (refreshToken, scopes) = exchanged.Value;
        var now = _timeProvider.GetUtcNow();
        var connection = await _db.Connections.SingleOrDefaultAsync(cancellationToken);
        if (connection is null)
        {
            _db.Connections.Add(new GoogleConnection(_secrets.Protect(refreshToken), scopes, parsed.Value.UserId, now));
        }
        else
        {
            connection.Replace(_secrets.Protect(refreshToken), scopes, parsed.Value.UserId, now);
        }

        await _db.SaveChangesAsync(cancellationToken);
        LogConnected(_logger, parsed.Value.AgencyId, parsed.Value.UserId);
        return target + "?google=connected";
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        var connection = await _db.Connections.SingleOrDefaultAsync(cancellationToken);
        if (connection is not null)
        {
            _db.Connections.Remove(connection);
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<GooglePropertiesResponse> PropertiesAsync(CancellationToken cancellationToken)
    {
        var token = await AccessTokenAsync(cancellationToken) ?? throw new BusinessRuleException("Connect a Google account first.");
        var ga4 = await _google.Ga4PropertiesAsync(token, cancellationToken);
        var sc = await _google.SearchConsoleSitesAsync(token, cancellationToken);
        return new GooglePropertiesResponse(ga4.Value ?? [], sc.Value ?? []);
    }

    public async Task SetSourcesAsync(Guid websiteId, TrafficSourceRequest request, CancellationToken cancellationToken)
    {
        if ((await _websites.GetSummariesAsync([websiteId], cancellationToken)).Count == 0)
        {
            throw new NotFoundException("Website", websiteId);
        }

        if (!string.IsNullOrWhiteSpace(request.Ga4PropertyId) && !TrafficParsers.IsGa4PropertyId(request.Ga4PropertyId.Trim()))
        {
            throw new BusinessRuleException("The GA4 property must look like properties/123456789.");
        }

        if (request.SearchConsoleSite is { Length: > 300 } || request.ClarityProjectId is { Length: > 50 } || request.ClarityToken is { Length: > 2000 })
        {
            throw new BusinessRuleException("A value is too long.");
        }

        var source = await _db.Sources.SingleOrDefaultAsync(s => s.WebsiteId == websiteId, cancellationToken);
        if (source is null)
        {
            source = new TrafficSource(websiteId);
            _db.Sources.Add(source);
        }

        source.SetGoogle(request.Ga4PropertyId, request.SearchConsoleSite);
        var token = request.ClarityToken switch
        {
            null or "" => source.ClarityTokenProtected,
            "-" => null,
            var t => _secrets.Protect(t.Trim()),
        };
        source.SetClarity(request.ClarityProjectId, token);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TrafficSiteResponse>> SitesAsync(CancellationToken cancellationToken)
    {
        var websites = await _websites.GetSummariesAsync(null, cancellationToken);
        var sources = await _db.Sources.AsNoTracking().ToDictionaryAsync(s => s.WebsiteId, cancellationToken);
        var latest = await _db.Snapshots.AsNoTracking()
            .GroupBy(s => s.WebsiteId)
            .Select(g => g.OrderByDescending(s => s.CapturedAtUtc).First())
            .ToDictionaryAsync(s => s.WebsiteId, cancellationToken);

        return websites.Select(w =>
        {
            sources.TryGetValue(w.Id, out var source);
            latest.TryGetValue(w.Id, out var snapshot);
            return new TrafficSiteResponse(
                w.Id, w.Name, w.Url,
                source?.Ga4PropertyId, source?.SearchConsoleSite, source?.ClarityProjectId, source?.ClarityTokenProtected is not null,
                snapshot?.CapturedAtUtc,
                Read<Ga4Summary>(snapshot?.Ga4Json), Read<SearchConsoleSummary>(snapshot?.SearchConsoleJson), Read<ClaritySummary>(snapshot?.ClarityJson),
                snapshot?.Errors);
        }).ToList();
    }

    /// <summary>Collects one website now (API "refresh" and the Worker's daily run).</summary>
    public async Task CollectAsync(Guid websiteId, CancellationToken cancellationToken)
    {
        var source = await _db.Sources.SingleOrDefaultAsync(s => s.WebsiteId == websiteId, cancellationToken);
        if (source is null || !source.HasAnySource)
        {
            throw new BusinessRuleException("No traffic source is configured for this website.");
        }

        var errors = new List<string>();
        string? ga4Json = null, scJson = null, clarityJson = null;
        if (source.Ga4PropertyId is not null || source.SearchConsoleSite is not null)
        {
            var token = await AccessTokenAsync(cancellationToken);
            if (token is null)
            {
                errors.Add("Google hesabı bağlı değil veya erişim yenilenemedi.");
            }
            else
            {
                if (source.Ga4PropertyId is { } property)
                {
                    var ga4 = await _google.Ga4ReportAsync(token, property, cancellationToken);
                    ga4Json = ga4.Value is null ? null : JsonSerializer.Serialize(ga4.Value, Json);
                    AddError(errors, "GA4", ga4.Error);
                }

                if (source.SearchConsoleSite is { } site)
                {
                    var sc = await _google.SearchConsoleAsync(token, site, DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime), cancellationToken);
                    scJson = sc.Value is null ? null : JsonSerializer.Serialize(sc.Value, Json);
                    AddError(errors, "Search Console", sc.Error);
                }
            }
        }

        if (_secrets.Unprotect(source.ClarityTokenProtected) is { } clarityToken)
        {
            var clarity = await _clarity.LiveInsightsAsync(clarityToken, cancellationToken);
            clarityJson = clarity.Value is null ? null : JsonSerializer.Serialize(clarity.Value, Json);
            AddError(errors, "Clarity", clarity.Error);
        }

        var now = _timeProvider.GetUtcNow();
        _db.Snapshots.Add(new TrafficSnapshot(websiteId, now, ga4Json, scJson, clarityJson, errors.Count == 0 ? null : string.Join(" ", errors)));
        source.Collected(now);
        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<string?> AccessTokenAsync(CancellationToken cancellationToken)
    {
        var connection = await _db.Connections.SingleOrDefaultAsync(cancellationToken);
        var refresh = _secrets.Unprotect(connection?.RefreshTokenProtected);
        if (connection is null || refresh is null)
        {
            return null;
        }

        var token = await _google.AccessTokenAsync(refresh, cancellationToken);
        connection.RecordError(token.Error);
        await _db.SaveChangesAsync(cancellationToken);
        return token.Value;
    }

    private static void AddError(List<string> errors, string source, string? error)
    {
        if (error is not null)
        {
            errors.Add($"{source}: {error}");
        }
    }

    private static T? Read<T>(string? json) where T : class => json is null ? null : JsonSerializer.Deserialize<T>(json, Json);

    [LoggerMessage(Level = LogLevel.Information, Message = "Google account connected for agency {AgencyId} by {UserId}")]
    private static partial void LogConnected(ILogger logger, Guid agencyId, Guid userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Google OAuth code exchange failed for agency {AgencyId}: {Error}")]
    private static partial void LogExchangeFailed(ILogger logger, Guid agencyId, string error);
}

/// <summary>Sessions and organic clicks (last 28 days) for reports and the advisor.</summary>
internal sealed class TrafficMetrics : ISiteMetricsProvider
{
    private readonly TrafficModuleDbContext _db;

    public TrafficMetrics(TrafficModuleDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<SiteMetric>> GetMetricsAsync(CancellationToken cancellationToken)
    {
        var latest = await _db.Snapshots.AsNoTracking()
            .GroupBy(s => s.WebsiteId)
            .Select(g => g.OrderByDescending(s => s.CapturedAtUtc).First())
            .ToListAsync(cancellationToken);

        return latest.SelectMany(s => new[]
        {
            new SiteMetric(s.WebsiteId, "traffic.sessions28d", "Oturum (28 gün)", s.Ga4Json is null ? null : JsonSerializer.Deserialize<Ga4Summary>(s.Ga4Json, TrafficService.Json)?.Sessions, null, true),
            new SiteMetric(s.WebsiteId, "search.clicks28d", "Organik tıklama (28 gün)", s.SearchConsoleJson is null ? null : JsonSerializer.Deserialize<SearchConsoleSummary>(s.SearchConsoleJson, TrafficService.Json)?.Clicks, null, true),
        }).ToList();
    }
}

/// <summary>Worker-only: collects every configured site once a day (Clarity allows only 10 API calls per day).</summary>
internal sealed partial class TrafficScheduler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TrafficScheduler> _logger;

    public TrafficScheduler(IServiceScopeFactory scopes, TimeProvider timeProvider, ILogger<TrafficScheduler> logger)
    {
        _scopes = scopes;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15), _timeProvider);
        do
        {
            try
            {
                var cutoff = _timeProvider.GetUtcNow().AddHours(-24);
                List<(Guid WebsiteId, Guid AgencyId)> due;
                using (var scope = _scopes.CreateScope())
                {
                    // SECURITY REVIEWED: platform scheduler reads ids/timing across tenants; collection runs per tenant.
                    due = await scope.ServiceProvider.GetRequiredService<TrafficModuleDbContext>().Sources
                        .IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName]).AsNoTracking()
                        .Where(s => (s.Ga4PropertyId != null || s.SearchConsoleSite != null || s.ClarityTokenProtected != null)
                            && (s.LastCollectedAtUtc == null || s.LastCollectedAtUtc < cutoff))
                        .Take(20)
                        .Select(s => new ValueTuple<Guid, Guid>(s.WebsiteId, s.AgencyId))
                        .ToListAsync(stoppingToken);
                }

                foreach (var (websiteId, agencyId) in due)
                {
                    try
                    {
                        using var scope = _scopes.CreateScope();
                        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
                        await scope.ServiceProvider.GetRequiredService<TrafficService>().CollectAsync(websiteId, stoppingToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        LogCollectFailed(_logger, ex, websiteId);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogTickFailed(_logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Traffic collection for website {WebsiteId} failed")]
    private static partial void LogCollectFailed(ILogger logger, Exception exception, Guid websiteId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Traffic scheduler tick failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);
}
