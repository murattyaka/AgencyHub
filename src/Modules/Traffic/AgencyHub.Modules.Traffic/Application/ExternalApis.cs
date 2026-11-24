using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgencyHub.Infrastructure.Outbound;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Traffic.Application;

internal sealed class GoogleOAuthOptions
{
    public const string SectionName = "Google";

    /// <summary>OAuth client of the platform (Google Cloud Console → Credentials → Web application).</summary>
    public string? ClientId { get; set; }

    /// <summary>Secret: environment variable Google__ClientSecret or user-secrets only.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>Must be registered in the Google OAuth client. Default: WebClient:BaseUrl + /api/v1/traffic/google/callback.</summary>
    public string? RedirectUri { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

internal sealed record NamedCount(string Name, double Value);

internal sealed record Ga4Summary(
    double Sessions,
    double ActiveUsers,
    double EngagementRate,
    double AverageSessionSeconds,
    IReadOnlyList<NamedCount> Countries,
    IReadOnlyList<NamedCount> Devices,
    IReadOnlyList<NamedCount> Channels,
    IReadOnlyList<NamedCount> TopPages);

internal sealed record SearchConsoleSummary(double Clicks, double Impressions, double Ctr, double Position, IReadOnlyList<SearchQueryRow> TopQueries);

internal sealed record SearchQueryRow(string Query, double Clicks, double Impressions, double Position);

internal sealed record ClaritySummary(double? Sessions, double? AverageScrollDepth, double? RageClickPercent, double? DeadClickPercent, double? ActiveTimeSeconds);

internal sealed record GoogleProperty(string Id, string Name);

internal sealed record ApiOutcome<T>(T? Value, string? Error)
{
    public static ApiOutcome<T> Ok(T value) => new(value, null);

    public static ApiOutcome<T> Fail(string error) => new(default, error);
}

/// <summary>Google OAuth + GA4 Data/Admin + Search Console. Read-only scopes. Abstracted for tests.</summary>
internal interface IGoogleApi
{
    Task<ApiOutcome<(string RefreshToken, string Scopes)>> ExchangeCodeAsync(string code, string redirectUri, CancellationToken cancellationToken);

    Task<ApiOutcome<string>> AccessTokenAsync(string refreshToken, CancellationToken cancellationToken);

    Task<ApiOutcome<IReadOnlyList<GoogleProperty>>> Ga4PropertiesAsync(string accessToken, CancellationToken cancellationToken);

    Task<ApiOutcome<IReadOnlyList<GoogleProperty>>> SearchConsoleSitesAsync(string accessToken, CancellationToken cancellationToken);

    Task<ApiOutcome<Ga4Summary>> Ga4ReportAsync(string accessToken, string propertyId, CancellationToken cancellationToken);

    Task<ApiOutcome<SearchConsoleSummary>> SearchConsoleAsync(string accessToken, string siteUrl, DateOnly today, CancellationToken cancellationToken);
}

internal interface IClarityApi
{
    Task<ApiOutcome<ClaritySummary>> LiveInsightsAsync(string apiToken, CancellationToken cancellationToken);
}

internal sealed class GoogleApi : IGoogleApi
{
    public const string Scopes = "https://www.googleapis.com/auth/analytics.readonly https://www.googleapis.com/auth/webmasters.readonly";

    private static readonly Uri TokenEndpoint = new("https://oauth2.googleapis.com/token");

    private readonly TrustedApiClient _api;
    private readonly IOptions<GoogleOAuthOptions> _options;

    public GoogleApi(TrustedApiClient api, IOptions<GoogleOAuthOptions> options)
    {
        _api = api;
        _options = options;
    }

    public async Task<ApiOutcome<(string RefreshToken, string Scopes)>> ExchangeCodeAsync(string code, string redirectUri, CancellationToken cancellationToken)
    {
        var response = await _api.PostFormAsync(TokenEndpoint, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = _options.Value.ClientId ?? string.Empty,
            ["client_secret"] = _options.Value.ClientSecret ?? string.Empty,
            ["redirect_uri"] = redirectUri,
        }, cancellationToken);
        if (response.StatusCode != 200)
        {
            return ApiOutcome<(string, string)>.Fail(Describe(response));
        }

        using var json = JsonDocument.Parse(response.Body);
        return json.RootElement.TryGetProperty("refresh_token", out var refresh) && refresh.GetString() is { Length: > 0 } token
            ? ApiOutcome<(string, string)>.Ok((token, json.RootElement.TryGetProperty("scope", out var s) ? s.GetString() ?? Scopes : Scopes))
            : ApiOutcome<(string, string)>.Fail("Google bir yenileme anahtarı (refresh token) döndürmedi; bağlantıyı yeniden deneyin.");
    }

    public async Task<ApiOutcome<string>> AccessTokenAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var response = await _api.PostFormAsync(TokenEndpoint, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = _options.Value.ClientId ?? string.Empty,
            ["client_secret"] = _options.Value.ClientSecret ?? string.Empty,
        }, cancellationToken);
        if (response.StatusCode != 200)
        {
            return ApiOutcome<string>.Fail(response.StatusCode == 400 ? "Google erişimi geri alınmış veya süresi dolmuş; hesabı yeniden bağlayın." : Describe(response));
        }

        using var json = JsonDocument.Parse(response.Body);
        return ApiOutcome<string>.Ok(json.RootElement.GetProperty("access_token").GetString()!);
    }

    public async Task<ApiOutcome<IReadOnlyList<GoogleProperty>>> Ga4PropertiesAsync(string accessToken, CancellationToken cancellationToken)
    {
        var response = await _api.GetAsync(new Uri("https://analyticsadmin.googleapis.com/v1beta/accountSummaries?pageSize=200"), Bearer(accessToken), cancellationToken);
        return response.StatusCode == 200 ? ApiOutcome<IReadOnlyList<GoogleProperty>>.Ok(TrafficParsers.Ga4Properties(response.Body)) : ApiOutcome<IReadOnlyList<GoogleProperty>>.Fail(Describe(response));
    }

    public async Task<ApiOutcome<IReadOnlyList<GoogleProperty>>> SearchConsoleSitesAsync(string accessToken, CancellationToken cancellationToken)
    {
        var response = await _api.GetAsync(new Uri("https://searchconsole.googleapis.com/webmasters/v3/sites"), Bearer(accessToken), cancellationToken);
        return response.StatusCode == 200 ? ApiOutcome<IReadOnlyList<GoogleProperty>>.Ok(TrafficParsers.SearchConsoleSites(response.Body)) : ApiOutcome<IReadOnlyList<GoogleProperty>>.Fail(Describe(response));
    }

    public async Task<ApiOutcome<Ga4Summary>> Ga4ReportAsync(string accessToken, string propertyId, CancellationToken cancellationToken)
    {
        if (!TrafficParsers.IsGa4PropertyId(propertyId))
        {
            return ApiOutcome<Ga4Summary>.Fail("Geçersiz GA4 mülk kimliği.");
        }

        var response = await _api.PostJsonAsync(new Uri($"https://analyticsdata.googleapis.com/v1beta/{propertyId}:batchRunReports"), TrafficParsers.Ga4BatchRequest(), Bearer(accessToken), cancellationToken);
        return response.StatusCode == 200 ? ApiOutcome<Ga4Summary>.Ok(TrafficParsers.Ga4(response.Body)) : ApiOutcome<Ga4Summary>.Fail(Describe(response));
    }

    public async Task<ApiOutcome<SearchConsoleSummary>> SearchConsoleAsync(string accessToken, string siteUrl, DateOnly today, CancellationToken cancellationToken)
    {
        // Search Console data lags ~2 days; the window is the 28 days before that.
        var end = today.AddDays(-3);
        var start = end.AddDays(-27);
        var uri = new Uri($"https://searchconsole.googleapis.com/webmasters/v3/sites/{Uri.EscapeDataString(siteUrl)}/searchAnalytics/query");
        string Body(string? dimension) => new JsonObject
        {
            ["startDate"] = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["endDate"] = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["dimensions"] = dimension is null ? new JsonArray() : new JsonArray(dimension),
            ["rowLimit"] = 10,
        }.ToJsonString();

        var totals = await _api.PostJsonAsync(uri, Body(null), Bearer(accessToken), cancellationToken);
        if (totals.StatusCode != 200)
        {
            return ApiOutcome<SearchConsoleSummary>.Fail(Describe(totals));
        }

        var queries = await _api.PostJsonAsync(uri, Body("query"), Bearer(accessToken), cancellationToken);
        return ApiOutcome<SearchConsoleSummary>.Ok(TrafficParsers.SearchConsole(totals.Body, queries.StatusCode == 200 ? queries.Body : null));
    }

    private static Dictionary<string, string> Bearer(string token) => new() { ["Authorization"] = $"Bearer {token}" };

    private static string Describe(TrustedApiResponse response) => response.StatusCode switch
    {
        null => $"Google'a ulaşılamadı: {response.Error}",
        401 or 403 => "Google erişim izni yok (hesabın bu mülke yetkisi veya API etkin değil).",
        429 => "Google kota sınırı aşıldı.",
        _ => $"Google hata döndürdü (HTTP {response.StatusCode}).",
    };
}

/// <summary>Microsoft Clarity Data Export API (project API token; max 10 calls/day per project).</summary>
internal sealed class ClarityApi : IClarityApi
{
    private readonly TrustedApiClient _api;

    public ClarityApi(TrustedApiClient api)
    {
        _api = api;
    }

    public async Task<ApiOutcome<ClaritySummary>> LiveInsightsAsync(string apiToken, CancellationToken cancellationToken)
    {
        var response = await _api.GetAsync(
            new Uri("https://www.clarity.ms/export-data/api/v1/project-live-insights?numOfDays=3"),
            new Dictionary<string, string> { ["Authorization"] = $"Bearer {apiToken}" },
            cancellationToken);
        return response.StatusCode switch
        {
            200 => ApiOutcome<ClaritySummary>.Ok(TrafficParsers.Clarity(response.Body)),
            401 or 403 => ApiOutcome<ClaritySummary>.Fail("Clarity API anahtarı geçersiz."),
            429 => ApiOutcome<ClaritySummary>.Fail("Clarity günlük istek sınırı (10) doldu."),
            null => ApiOutcome<ClaritySummary>.Fail($"Clarity'ye ulaşılamadı: {response.Error}"),
            _ => ApiOutcome<ClaritySummary>.Fail($"Clarity hata döndürdü (HTTP {response.StatusCode})."),
        };
    }
}

/// <summary>Request builders and defensive response parsers (pure; unit tested with recorded payload shapes).</summary>
internal static class TrafficParsers
{
    public static bool IsGa4PropertyId(string value) =>
        value.StartsWith("properties/", StringComparison.Ordinal) && value.Length > 11 && value[11..].All(char.IsAsciiDigit);

    public static string Ga4BatchRequest()
    {
        static JsonObject Report(string? dimension, string metric, int limit)
        {
            var report = new JsonObject
            {
                ["dateRanges"] = new JsonArray(new JsonObject { ["startDate"] = "28daysAgo", ["endDate"] = "yesterday" }),
                ["metrics"] = dimension is null
                    ? new JsonArray(Metric("sessions"), Metric("activeUsers"), Metric("engagementRate"), Metric("averageSessionDuration"))
                    : new JsonArray(Metric(metric)),
            };
            if (dimension is not null)
            {
                report["dimensions"] = new JsonArray(new JsonObject { ["name"] = dimension });
                report["orderBys"] = new JsonArray(new JsonObject { ["metric"] = new JsonObject { ["metricName"] = metric }, ["desc"] = true });
                report["limit"] = limit;
            }

            return report;
        }

        static JsonObject Metric(string name) => new() { ["name"] = name };

        return new JsonObject
        {
            ["requests"] = new JsonArray(
                Report(null, "sessions", 1),
                Report("country", "sessions", 5),
                Report("deviceCategory", "sessions", 5),
                Report("sessionDefaultChannelGroup", "sessions", 6),
                Report("pagePath", "screenPageViews", 10)),
        }.ToJsonString();
    }

    public static Ga4Summary Ga4(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var reports = doc.RootElement.TryGetProperty("reports", out var r) ? r.EnumerateArray().ToList() : [];
        double Total(int metricIndex) =>
            reports.Count > 0 && reports[0].TryGetProperty("rows", out var rows) && rows.GetArrayLength() > 0
                ? Number(rows[0].GetProperty("metricValues")[metricIndex])
                : 0;

        IReadOnlyList<NamedCount> Breakdown(int index) =>
            reports.Count > index && reports[index].TryGetProperty("rows", out var rows)
                ? rows.EnumerateArray().Select(row => new NamedCount(row.GetProperty("dimensionValues")[0].GetProperty("value").GetString() ?? "(yok)", Number(row.GetProperty("metricValues")[0]))).ToList()
                : [];

        return new Ga4Summary(Total(0), Total(1), Math.Round(Total(2), 4), Math.Round(Total(3), 1), Breakdown(1), Breakdown(2), Breakdown(3), Breakdown(4));
    }

    public static SearchConsoleSummary SearchConsole(string totalsJson, string? queriesJson)
    {
        using var totals = JsonDocument.Parse(totalsJson);
        var row = totals.RootElement.TryGetProperty("rows", out var rows) && rows.GetArrayLength() > 0 ? rows[0] : (JsonElement?)null;
        static double Field(JsonElement? e, string name) => e is { } el && el.TryGetProperty(name, out var v) ? v.GetDouble() : 0;

        var top = new List<SearchQueryRow>();
        if (queriesJson is not null)
        {
            using var queries = JsonDocument.Parse(queriesJson);
            if (queries.RootElement.TryGetProperty("rows", out var q))
            {
                top.AddRange(q.EnumerateArray().Select(x => new SearchQueryRow(x.GetProperty("keys")[0].GetString() ?? string.Empty, Field(x, "clicks"), Field(x, "impressions"), Math.Round(Field(x, "position"), 1))));
            }
        }

        return new SearchConsoleSummary(Field(row, "clicks"), Field(row, "impressions"), Math.Round(Field(row, "ctr"), 4), Math.Round(Field(row, "position"), 1), top);
    }

    public static ClaritySummary Clarity(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement? Info(string metric) => doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.EnumerateArray()
                .Where(m => m.TryGetProperty("metricName", out var n) && string.Equals(n.GetString(), metric, StringComparison.OrdinalIgnoreCase))
                .Select(m => m.TryGetProperty("information", out var i) && i.GetArrayLength() > 0 ? i[0] : (JsonElement?)null)
                .FirstOrDefault()
            : null;
        static double? Value(JsonElement? e, string name) => e is { } el && el.TryGetProperty(name, out var v) ? Number(v) : null;

        return new ClaritySummary(
            Value(Info("Traffic"), "totalSessionCount"),
            Value(Info("ScrollDepth"), "averageScrollDepth"),
            Value(Info("RageClickCount"), "sessionsWithMetricPercentage"),
            Value(Info("DeadClickCount"), "sessionsWithMetricPercentage"),
            Value(Info("EngagementTime"), "activeTime"));
    }

    public static IReadOnlyList<GoogleProperty> Ga4Properties(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("accountSummaries", out var accounts))
        {
            return [];
        }

        return accounts.EnumerateArray()
            .SelectMany(a => a.TryGetProperty("propertySummaries", out var p)
                ? p.EnumerateArray().Select(x => new GoogleProperty(x.GetProperty("property").GetString()!, $"{x.GetProperty("displayName").GetString()} ({a.GetProperty("displayName").GetString()})"))
                : [])
            .ToList();
    }

    public static IReadOnlyList<GoogleProperty> SearchConsoleSites(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("siteEntry", out var sites)
            ? sites.EnumerateArray()
                .Where(s => s.TryGetProperty("permissionLevel", out var p) && p.GetString() != "siteUnverifiedUser")
                .Select(s => new GoogleProperty(s.GetProperty("siteUrl").GetString()!, s.GetProperty("siteUrl").GetString()!))
                .ToList()
            : [];
    }

    /// <summary>GA4 returns metric values as strings ("1234", "0.53"); Clarity mixes strings and numbers.</summary>
    private static double Number(JsonElement element)
    {
        var value = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("value", out var inner) ? inner : element;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
            _ => 0,
        };
    }
}
