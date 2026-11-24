using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;

namespace AgencyHub.Infrastructure.Outbound;

public sealed class WebhookOptions
{
    public const string SectionName = "Webhooks";

    /// <summary>
    /// Host names (exact or as a dot-suffix) that notification webhooks may target: Microsoft Teams (Workflows /
    /// Power Automate and legacy connectors) and the Telegram Bot API. Anything else is rejected before connecting.
    /// </summary>
    public string[] AllowedHostSuffixes { get; set; } =
    [
        "webhook.office.com",
        "logic.azure.com",
        "api.powerplatform.com",
        "api.telegram.org",
    ];

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);
}

/// <summary>
/// POSTs JSON to user-configured notification webhooks. The URL comes from the user, so: HTTPS on port 443 only,
/// host restricted to <see cref="WebhookOptions.AllowedHostSuffixes"/>, no redirects, and the TCP connection goes
/// through <see cref="OutboundConnector"/> (public addresses only, no DNS rebinding). URLs often contain secrets
/// (webhook signatures, bot tokens): they are never logged or returned in errors.
/// </summary>
public sealed class WebhookClient : IDisposable
{
    private readonly HttpClient _client;
    private readonly IOptions<WebhookOptions> _options;

    public WebhookClient(OutboundConnector connector, IOptions<WebhookOptions> options)
    {
        _options = options;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = async (context, cancellationToken) =>
            {
                var socket = await connector.ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, cancellationToken);
                return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
            },
        };
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = options.Value.Timeout };
    }

    public bool IsAllowed(Uri uri) => IsAllowed(uri, _options.Value.AllowedHostSuffixes);

    public static bool IsAllowed(Uri uri, IEnumerable<string> suffixes)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return uri.IsAbsoluteUri
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.Port == 443
            && string.IsNullOrEmpty(uri.UserInfo)
            && suffixes.Any(s => uri.Host.Equals(s, StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith("." + s, StringComparison.OrdinalIgnoreCase));
    }

    /// <returns>Status and a short body excerpt; transport errors are returned, never thrown.</returns>
    public async Task<TrustedApiResponse> PostJsonAsync(Uri uri, string json, CancellationToken cancellationToken)
    {
        if (!IsAllowed(uri))
        {
            return new TrustedApiResponse(null, string.Empty, "Webhook address is not allowed.");
        }

        using var content = new StringContent(json, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        try
        {
            using var response = await _client.PostAsync(uri, content, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return new TrustedApiResponse((int)response.StatusCode, body.Length <= 500 ? body : body[..500]);
        }
        catch (HttpRequestException ex)
        {
            return new TrustedApiResponse(null, string.Empty, SafeHttpClient.Classify(ex) switch
            {
                OutboundFailureKind.BlockedAddress => "The webhook host resolves to a blocked address.",
                OutboundFailureKind.DnsFailure => "The webhook host could not be resolved.",
                OutboundFailureKind.TlsError => "TLS error while connecting to the webhook.",
                _ => "The webhook could not be reached.",
            });
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new TrustedApiResponse(null, string.Empty, "The webhook did not answer in time.");
        }
    }

    /// <summary>
    /// Workflow webhooks (Akış Stüdyosu): any host, but HTTPS on port 443 only, no credentials in the URL, no
    /// redirects, and the connection still goes through <see cref="OutboundConnector"/> (public addresses only, no
    /// DNS rebinding). At most 2 KB of the answer is read. The URL is never logged or returned in errors.
    /// </summary>
    /// <param name="uri">Target chosen by the agency admin.</param>
    /// <param name="json">Request body.</param>
    /// <param name="headers">Extra request headers (signature, delivery id).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Status and a short body excerpt; transport errors are returned, never thrown.</returns>
    public async Task<TrustedApiResponse> PostJsonToPublicHostAsync(Uri uri, string json, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(headers);
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return new TrustedApiResponse(null, string.Empty, "Webhook address is not allowed.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        request.Content = new StringContent(json, Encoding.UTF8);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        try
        {
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var buffer = new byte[2048];
            var total = 0;
            int read;
            while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken)) > 0)
            {
                total += read;
            }

            var body = Encoding.UTF8.GetString(buffer, 0, total);
            return new TrustedApiResponse((int)response.StatusCode, body.Length <= 500 ? body : body[..500]);
        }
        catch (HttpRequestException ex)
        {
            return new TrustedApiResponse(null, string.Empty, SafeHttpClient.Classify(ex) switch
            {
                OutboundFailureKind.BlockedAddress => "The webhook host resolves to a blocked address.",
                OutboundFailureKind.DnsFailure => "The webhook host could not be resolved.",
                OutboundFailureKind.TlsError => "TLS error while connecting to the webhook.",
                _ => "The webhook could not be reached.",
            });
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new TrustedApiResponse(null, string.Empty, "The webhook did not answer in time.");
        }
    }

    public void Dispose() => _client.Dispose();
}
