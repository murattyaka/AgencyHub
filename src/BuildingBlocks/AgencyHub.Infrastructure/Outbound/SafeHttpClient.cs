using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Microsoft.Extensions.Options;

namespace AgencyHub.Infrastructure.Outbound;

/// <summary>Why an outbound request failed. Drives "probable cause" analysis in monitoring.</summary>
public enum OutboundFailureKind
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
}

public sealed record OutboundResponse(
    bool Completed,
    int? StatusCode,
    long ElapsedMilliseconds,
    Uri FinalUri,
    int RedirectCount,
    IReadOnlyDictionary<string, string> Headers,
    OutboundFailureKind Failure,
    string? FailureDetail,
    byte[]? Body = null,
    string? ContentType = null);

/// <summary>
/// The ONLY way platform code may call user-supplied URLs (enforced by architecture tests).
/// SSRF protections: policy-checked connect (no rebinding), manual redirect validation, allowed ports,
/// no proxy, no cookies, no decompression, header-only reads and strict timeouts.
/// Expected failures are returned as <see cref="OutboundFailureKind"/>, not thrown.
/// </summary>
public sealed class SafeHttpClient : IDisposable
{
    private static readonly string[] CapturedHeaders =
    [
        "Strict-Transport-Security", "Content-Security-Policy", "X-Content-Type-Options", "X-Frame-Options",
        "Referrer-Policy", "Permissions-Policy", "Server", "X-Powered-By", "Location", "X-Robots-Tag",
        "X-AspNet-Version", "X-AspNetMvc-Version", "X-Generator",
    ];

    private readonly HttpClient _client;
    private readonly IOptions<OutboundOptions> _options;

    public SafeHttpClient(OutboundConnector connector, IOptions<OutboundOptions> options)
    {
        _options = options;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = options.Value.ConnectTimeout,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var socket = await connector.ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            },
        };

        _client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(options.Value.UserAgent);
    }

    /// <summary>Status, timing and selected headers; the body is never downloaded.</summary>
    public Task<OutboundResponse> GetAsync(Uri uri, CancellationToken cancellationToken) =>
        SendAsync(uri, maxBodyBytes: 0, cancellationToken);

    /// <summary>
    /// Like <see cref="GetAsync"/> but also reads the body of HTML, XML and plain-text responses, at most
    /// <paramref name="maxBodyBytes"/> bytes (larger bodies are cut). Other content types return no body.
    /// </summary>
    public Task<OutboundResponse> GetDocumentAsync(Uri uri, int maxBodyBytes, CancellationToken cancellationToken) =>
        SendAsync(uri, maxBodyBytes, cancellationToken);

    /// <summary>
    /// Reads at most <paramref name="maxBodyBytes"/> (capped at 256 KB) of ANY content type, for signature checks of
    /// exposed files (.git/HEAD, .env, backups) that servers often deliver as application/octet-stream.
    /// </summary>
    public Task<OutboundResponse> GetProbeAsync(Uri uri, int maxBodyBytes, CancellationToken cancellationToken) =>
        SendAsync(uri, Math.Clamp(maxBodyBytes, 1, 256 * 1024), cancellationToken, anyContentType: true);

    private async Task<OutboundResponse> SendAsync(Uri uri, int maxBodyBytes, CancellationToken cancellationToken, bool anyContentType = false)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var options = _options.Value;
        var stopwatch = Stopwatch.StartNew();
        var current = uri;
        var redirects = 0;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.RequestTimeout);

        try
        {
            while (true)
            {
                if (!IsAllowedTarget(current, options))
                {
                    return Failed(redirects == 0 ? OutboundFailureKind.BlockedAddress : OutboundFailureKind.RedirectBlocked, "Target URL is not allowed.");
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                var status = (int)response.StatusCode;

                if (status is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    if (++redirects > options.MaxRedirects)
                    {
                        return Failed(OutboundFailureKind.TooManyRedirects, $"More than {options.MaxRedirects} redirects.");
                    }

                    current = location.IsAbsoluteUri ? location : new Uri(current, location);
                    continue;
                }

                var contentType = response.Content.Headers.ContentType?.MediaType;
                byte[]? body = null;
                if (maxBodyBytes > 0 && (anyContentType || IsTextual(contentType)))
                {
                    body = await ReadLimitedAsync(response.Content, maxBodyBytes, timeout.Token);
                }

                return new OutboundResponse(true, status, stopwatch.ElapsedMilliseconds, current, redirects, ReadHeaders(response), OutboundFailureKind.None, null, body, contentType);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed(OutboundFailureKind.Timeout, "The request timed out.");
        }
        catch (HttpRequestException ex)
        {
            return Failed(Classify(ex), ex.InnerException?.Message ?? ex.Message);
        }

        OutboundResponse Failed(OutboundFailureKind kind, string detail) =>
            new(false, null, stopwatch.ElapsedMilliseconds, current, redirects, new Dictionary<string, string>(), kind, Truncate(detail));
    }

    public void Dispose() => _client.Dispose();

    internal static OutboundFailureKind Classify(HttpRequestException exception)
    {
        for (Exception? inner = exception; inner is not null; inner = inner.InnerException)
        {
            switch (inner)
            {
                case OutboundAddressBlockedException:
                    return OutboundFailureKind.BlockedAddress;
                case AuthenticationException:
                    return OutboundFailureKind.TlsError;
                case TimeoutException:
                    return OutboundFailureKind.Timeout;
                case SocketException socket:
                    return socket.SocketErrorCode switch
                    {
                        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => OutboundFailureKind.DnsFailure,
                        SocketError.ConnectionRefused => OutboundFailureKind.ConnectionRefused,
                        SocketError.TimedOut => OutboundFailureKind.Timeout,
                        _ => OutboundFailureKind.Unreachable,
                    };
            }
        }

        return exception.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => OutboundFailureKind.DnsFailure,
            HttpRequestError.SecureConnectionError => OutboundFailureKind.TlsError,
            HttpRequestError.ConnectionError => OutboundFailureKind.Unreachable,
            _ => OutboundFailureKind.ProtocolError,
        };
    }

    private static bool IsTextual(string? mediaType) =>
        mediaType is not null
        && (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase));

    private static async Task<byte[]> ReadLimitedAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[maxBytes];
        var total = 0;
        int read;
        while (total < maxBytes && (read = await stream.ReadAsync(buffer.AsMemory(total, maxBytes - total), cancellationToken)) > 0)
        {
            total += read;
        }

        return buffer[..total];
    }

    private static bool IsAllowedTarget(Uri uri, OutboundOptions options) =>
        uri.IsAbsoluteUri
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && string.IsNullOrEmpty(uri.UserInfo)
        && options.AllowedPorts.Contains(uri.Port);

    private static Dictionary<string, string> ReadHeaders(HttpResponseMessage response)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in CapturedHeaders)
        {
            if (response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values))
            {
                headers[name] = Truncate(string.Join(", ", values));
            }
        }

        return headers;
    }

    private static string Truncate(string value) => value.Length <= 500 ? value : value[..500];
}
