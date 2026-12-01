using System.Net;
using Microsoft.Extensions.Options;

namespace AgencyHub.Infrastructure.Outbound;

public sealed class TrustedApiOptions
{
    public const string SectionName = "TrustedApis";

    /// <summary>Exact host names the platform may call as an API client (first-party services such as Google APIs).</summary>
    public string[] AllowedHosts { get; set; } =
    [
        "www.googleapis.com", "api.wordpress.org", "oauth2.googleapis.com", "analyticsdata.googleapis.com",
        "analyticsadmin.googleapis.com", "searchconsole.googleapis.com", "www.clarity.ms", "www.tcmb.gov.tr",
        "www.google.com", // reCAPTCHA siteverify (public forms)
    ];

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(90);
}

/// <summary>
/// Result of a trusted API call. <see cref="StatusCode"/> is null when no HTTP response arrived (network error or timeout);
/// <see cref="Error"/> then says why. Transport exceptions never escape, so modules need no System.Net.Http types.
/// </summary>
public sealed record TrustedApiResponse(int? StatusCode, string Body, string? Error = null);

/// <summary>
/// Client for fixed, trusted third-party APIs (e.g. PageSpeed Insights). Only HTTPS and only hosts from
/// <see cref="TrustedApiOptions.AllowedHosts"/>: user data may appear in the query string but can never
/// choose the host, so this cannot be turned into an SSRF primitive. User-supplied URLs must use SafeHttpClient.
/// </summary>
public sealed class TrustedApiClient : IDisposable
{
    private readonly HttpClient _client;
    private readonly IOptions<TrustedApiOptions> _options;

    public TrustedApiClient(IOptions<TrustedApiOptions> options)
    {
        _options = options;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = options.Value.Timeout };
    }

    /// <param name="uri">HTTPS URL on an allowed host.</param>
    /// <param name="headers">Extra request headers, e.g. an API key (kept out of the URL so it is never logged).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public Task<TrustedApiResponse> GetAsync(Uri uri, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, uri, null, headers, cancellationToken);

    /// <summary>POST a JSON body (e.g. GA4 runReport, Search Console query).</summary>
    public Task<TrustedApiResponse> PostJsonAsync(Uri uri, string json, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, uri, new StringContent(json, System.Text.Encoding.UTF8, "application/json"), headers, cancellationToken);

    /// <summary>POST an application/x-www-form-urlencoded body (OAuth token endpoint).</summary>
    public Task<TrustedApiResponse> PostFormAsync(Uri uri, IReadOnlyDictionary<string, string> form, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, uri, new FormUrlEncodedContent(form), null, cancellationToken);

    private async Task<TrustedApiResponse> SendAsync(HttpMethod method, Uri uri, HttpContent? content, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uri);
        using var requestBody = content;
        if (uri.Scheme != Uri.UriSchemeHttps || !_options.Value.AllowedHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Host '{uri.Host}' is not an allowed trusted API host.");
        }

        using var request = new HttpRequestMessage(method, uri) { Content = requestBody };
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        try
        {
            using var response = await _client.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return new TrustedApiResponse((int)response.StatusCode, body);
        }
        catch (HttpRequestException ex)
        {
            return new TrustedApiResponse(null, string.Empty, ex.Message);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new TrustedApiResponse(null, string.Empty, "The request timed out.");
        }
    }

    public void Dispose() => _client.Dispose();
}
