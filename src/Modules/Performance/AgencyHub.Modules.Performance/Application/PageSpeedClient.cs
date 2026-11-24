using System.Globalization;
using System.Net;
using System.Text.Json;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Modules.Performance.Domain;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Performance.Application;

internal sealed class PerformanceOptions
{
    public const string SectionName = "Performance";

    public int TickSeconds { get; set; } = 30;

    public int SyncSeconds { get; set; } = 300;

    /// <summary>Automatic re-test interval (daily by default).</summary>
    public int RunIntervalHours { get; set; } = 24;

    public int RetryAfterFailureHours { get; set; } = 3;

    /// <summary>Pause between two sites; keyless PageSpeed Insights has a small shared quota.</summary>
    public int DelayBetweenSitesSeconds { get; set; } = 20;

    /// <summary>After a quota error (HTTP 429) no test is started for this long.</summary>
    public int QuotaBackoffMinutes { get; set; } = 60;

    /// <summary>
    /// Optional Google API key. Leave empty to use the keyless quota. Set it only through user-secrets or an
    /// environment variable (Performance__PageSpeedApiKey), never in a committed file.
    /// </summary>
    public string? PageSpeedApiKey { get; set; }

    public int KeepRunsPerStrategy { get; set; } = 90;
}

internal enum PsiFailure
{
    None = 0,
    QuotaExceeded = 1,
    Unreachable = 2,
    Rejected = 3,
}

internal sealed record PsiResult(PsiMeasurement? Measurement, PsiFailure Failure, string? Detail);

/// <summary>
/// Google PageSpeed Insights v5. The request goes to the fixed Google host through <see cref="TrustedApiClient"/>;
/// the customer URL is only a query parameter (Google fetches the site, not us).
/// </summary>
internal sealed class PageSpeedClient
{
    private const string Endpoint = "https://www.googleapis.com/pagespeedonline/v5/runPagespeed";
    private const int MaxOpportunities = 8;

    private readonly TrustedApiClient _client;
    private readonly IOptions<PerformanceOptions> _options;

    public PageSpeedClient(TrustedApiClient client, IOptions<PerformanceOptions> options)
    {
        _client = client;
        _options = options;
    }

    public async Task<PsiResult> RunAsync(string siteUrl, Strategy strategy, CancellationToken cancellationToken)
    {
        var query = $"?url={Uri.EscapeDataString(siteUrl)}&strategy={(strategy == Strategy.Mobile ? "mobile" : "desktop")}&category=performance&locale=tr";
        var key = _options.Value.PageSpeedApiKey;
        var headers = string.IsNullOrWhiteSpace(key) ? null : new Dictionary<string, string> { ["X-goog-api-key"] = key };

        var response = await _client.GetAsync(new Uri(Endpoint + query), headers, cancellationToken);
        if (response.StatusCode is null)
        {
            return new PsiResult(null, PsiFailure.Unreachable, "PageSpeed Insights'a ulaşılamadı: " + response.Error);
        }

        if (response.StatusCode == (int)HttpStatusCode.TooManyRequests)
        {
            return new PsiResult(null, PsiFailure.QuotaExceeded, "PageSpeed Insights kotası doldu (HTTP 429). Bir API anahtarı tanımlanabilir.");
        }

        if (response.StatusCode != (int)HttpStatusCode.OK)
        {
            return new PsiResult(null, PsiFailure.Rejected, string.Create(CultureInfo.InvariantCulture,
                $"PageSpeed Insights isteği reddetti (HTTP {response.StatusCode}): {ErrorMessage(response.Body)}"));
        }

        return Parse(response.Body) is { } measurement
            ? new PsiResult(measurement, PsiFailure.None, null)
            : new PsiResult(null, PsiFailure.Rejected, "PageSpeed Insights yanıtında performans skoru yok.");
    }

    internal static PsiMeasurement? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("lighthouseResult", out var lighthouse)
            || !lighthouse.TryGetProperty("categories", out var categories)
            || !categories.TryGetProperty("performance", out var performance)
            || !performance.TryGetProperty("score", out var scoreElement)
            || scoreElement.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        lighthouse.TryGetProperty("audits", out var audits);
        double? Audit(string id) =>
            audits.ValueKind == JsonValueKind.Object && audits.TryGetProperty(id, out var audit)
            && audit.TryGetProperty("numericValue", out var value) && value.ValueKind == JsonValueKind.Number
                ? value.GetDouble()
                : null;

        double? fieldLcp = null, fieldInp = null, fieldCls = null;
        string? fieldCategory = null;
        if (root.TryGetProperty("loadingExperience", out var field) && field.TryGetProperty("metrics", out var metrics))
        {
            fieldLcp = Percentile(metrics, "LARGEST_CONTENTFUL_PAINT_MS");
            fieldInp = Percentile(metrics, "INTERACTION_TO_NEXT_PAINT");
            fieldCls = Percentile(metrics, "CUMULATIVE_LAYOUT_SHIFT_SCORE") / 100.0; // reported ×100
            fieldCategory = field.TryGetProperty("overall_category", out var category) ? category.GetString() : null;
        }

        return new PsiMeasurement(
            (int)Math.Round(scoreElement.GetDouble() * 100),
            Audit("largest-contentful-paint"),
            Audit("cumulative-layout-shift"),
            Audit("total-blocking-time"),
            Audit("first-contentful-paint"),
            Audit("speed-index"),
            Audit("server-response-time"),
            fieldLcp,
            fieldInp,
            fieldCls,
            fieldCategory,
            Opportunities(audits));
    }

    private static List<Opportunity> Opportunities(JsonElement audits)
    {
        var list = new List<Opportunity>();
        if (audits.ValueKind != JsonValueKind.Object)
        {
            return list;
        }

        foreach (var audit in audits.EnumerateObject())
        {
            var value = audit.Value;
            if (value.TryGetProperty("details", out var details)
                && details.TryGetProperty("type", out var type) && type.GetString() == "opportunity"
                && details.TryGetProperty("overallSavingsMs", out var savings) && savings.ValueKind == JsonValueKind.Number
                && savings.GetDouble() >= 100
                && value.TryGetProperty("title", out var title))
            {
                list.Add(new Opportunity(audit.Name, title.GetString() ?? audit.Name, Math.Round(savings.GetDouble())));
            }
        }

        return list.OrderByDescending(o => o.SavingsMs).Take(MaxOpportunities).ToList();
    }

    private static double? Percentile(JsonElement metrics, string name) =>
        metrics.TryGetProperty(name, out var metric) && metric.TryGetProperty("percentile", out var p) && p.ValueKind == JsonValueKind.Number
            ? p.GetDouble()
            : null;

    private static string ErrorMessage(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("error", out var error) && error.TryGetProperty("message", out var message))
            {
                var text = message.GetString() ?? string.Empty;
                return text.Length <= 200 ? text : text[..200];
            }
        }
        catch (JsonException)
        {
        }

        return "ayrıntı yok";
    }
}
