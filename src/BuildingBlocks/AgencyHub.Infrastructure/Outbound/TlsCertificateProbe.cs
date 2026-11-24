using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;

namespace AgencyHub.Infrastructure.Outbound;

public sealed record TlsCertificateInfo(
    bool Reachable,
    bool Valid,
    DateTimeOffset? NotAfterUtc,
    string? Issuer,
    string? Subject,
    string? Protocol,
    string? Error);

/// <summary>
/// Reads the TLS certificate of a host on port 443 through the policy-checked connector.
/// The handshake always completes so that expired or mismatched certificates can be reported, but the
/// result is marked invalid and no application data is ever sent over such a connection.
/// </summary>
public sealed class TlsCertificateProbe
{
    private readonly OutboundConnector _connector;
    private readonly IOptions<OutboundOptions> _options;

    public TlsCertificateProbe(OutboundConnector connector, IOptions<OutboundOptions> options)
    {
        _connector = connector;
        _options = options;
    }

    public async Task<TlsCertificateInfo> ProbeAsync(string host, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Value.RequestTimeout);

        X509Certificate2? certificate = null;
        var policyErrors = SslPolicyErrors.None;

        try
        {
            using var socket = await _connector.ConnectAsync(host, 443, timeout.Token);
            await using var stream = new NetworkStream(socket, ownsSocket: false);
#pragma warning disable CA5359 // Deliberate: the probe must complete the handshake to REPORT invalid certificates.
            // The validation result is recorded and returned as Valid=false; no application data is ever sent.
            await using var ssl = new SslStream(stream, leaveInnerStreamOpen: false, (_, cert, _, errors) =>
            {
                certificate = cert is null ? null : new X509Certificate2(cert);
                policyErrors = errors;
                return true;
            });
#pragma warning restore CA5359

            await ssl.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions { TargetHost = host, CertificateRevocationCheckMode = X509RevocationMode.NoCheck },
                timeout.Token);

            if (certificate is null)
            {
                return new TlsCertificateInfo(true, false, null, null, null, ssl.SslProtocol.ToString(), "No certificate presented.");
            }

            using (certificate)
            {
                var valid = policyErrors == SslPolicyErrors.None && certificate.NotAfter.ToUniversalTime() > DateTime.UtcNow;
                return new TlsCertificateInfo(
                    true,
                    valid,
                    new DateTimeOffset(certificate.NotAfter.ToUniversalTime()),
                    certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: true),
                    certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false),
                    ssl.SslProtocol.ToString(),
                    policyErrors == SslPolicyErrors.None ? null : policyErrors.ToString());
            }
        }
        catch (OutboundAddressBlockedException)
        {
            return new TlsCertificateInfo(false, false, null, null, null, null, "Address blocked by policy.");
        }
        catch (Exception ex) when (ex is SocketException or AuthenticationException or IOException or TimeoutException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return new TlsCertificateInfo(false, false, null, null, null, null, ex.Message.Length > 300 ? ex.Message[..300] : ex.Message);
        }
    }
}
