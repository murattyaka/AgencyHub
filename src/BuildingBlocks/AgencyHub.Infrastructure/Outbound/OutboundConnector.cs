using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace AgencyHub.Infrastructure.Outbound;

public sealed class OutboundOptions
{
    public const string SectionName = "Outbound";

    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(20);

    public int MaxRedirects { get; set; } = 5;

    /// <summary>Ports the platform may connect to. Website registration only allows 80/443 as well.</summary>
    public int[] AllowedPorts { get; set; } = [80, 443];

    public string UserAgent { get; set; } = "AgencyHub-Monitor/1.0";
}

/// <summary>Thrown when every resolved address of a host is rejected by the address policy.</summary>
public sealed class OutboundAddressBlockedException : Exception
{
    public OutboundAddressBlockedException(string host)
        : base($"All addresses of '{host}' are blocked by the outbound address policy.")
    {
        Host = host;
    }

    public string Host { get; }
}

/// <summary>
/// Opens TCP connections for the platform. DNS is resolved HERE and the socket connects to the exact address
/// that passed the policy, so DNS rebinding between "check" and "connect" is impossible.
/// </summary>
public sealed class OutboundConnector
{
    private readonly IOutboundAddressPolicy _policy;
    private readonly IOptions<OutboundOptions> _options;

    public OutboundConnector(IOutboundAddressPolicy policy, IOptions<OutboundOptions> options)
    {
        _policy = policy;
        _options = options;
    }

    public async Task<Socket> ConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        if (!_options.Value.AllowedPorts.Contains(port))
        {
            throw new OutboundAddressBlockedException($"{host}:{port}");
        }

        var addresses = IPAddress.TryParse(host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, cancellationToken);

        var allowed = addresses.Where(_policy.IsAllowed).ToArray();
        if (allowed.Length == 0)
        {
            throw new OutboundAddressBlockedException(host);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Value.ConnectTimeout);

        Exception? lastError = null;
        foreach (var address in allowed)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), timeout.Token);
                return socket;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                socket.Dispose();
                lastError = ex is OperationCanceledException && !cancellationToken.IsCancellationRequested
                    ? new TimeoutException($"Connecting to '{host}' timed out.", ex)
                    : ex;
                if (cancellationToken.IsCancellationRequested || ex is OperationCanceledException)
                {
                    break;
                }
            }
        }

        throw lastError ?? new SocketException((int)SocketError.HostUnreachable);
    }
}
