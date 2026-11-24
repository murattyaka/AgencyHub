using System.Net;
using System.Net.Sockets;

namespace AgencyHub.Infrastructure.Outbound;

/// <summary>Decides whether the platform may open a connection to an IP address (SSRF layer 2).</summary>
public interface IOutboundAddressPolicy
{
    bool IsAllowed(IPAddress address);
}

/// <summary>
/// Production policy: only globally routable unicast addresses.
/// Blocks loopback, private (RFC 1918), link-local incl. cloud metadata (169.254.169.254), CGNAT, multicast,
/// reserved/documentation ranges, and the same ranges hidden inside IPv6 (IPv4-mapped, NAT64, 6to4).
/// </summary>
public sealed class PublicInternetAddressPolicy : IOutboundAddressPolicy
{
    private static readonly (IPAddress Network, int PrefixLength)[] BlockedV4 =
    [
        (IPAddress.Parse("0.0.0.0"), 8),        // "this" network
        (IPAddress.Parse("10.0.0.0"), 8),       // private
        (IPAddress.Parse("100.64.0.0"), 10),    // carrier-grade NAT
        (IPAddress.Parse("127.0.0.0"), 8),      // loopback
        (IPAddress.Parse("169.254.0.0"), 16),   // link-local, cloud metadata
        (IPAddress.Parse("172.16.0.0"), 12),    // private
        (IPAddress.Parse("192.0.0.0"), 24),     // IETF protocol assignments
        (IPAddress.Parse("192.0.2.0"), 24),     // documentation
        (IPAddress.Parse("192.88.99.0"), 24),   // 6to4 relay anycast
        (IPAddress.Parse("192.168.0.0"), 16),   // private
        (IPAddress.Parse("198.18.0.0"), 15),    // benchmarking
        (IPAddress.Parse("198.51.100.0"), 24),  // documentation
        (IPAddress.Parse("203.0.113.0"), 24),   // documentation
        (IPAddress.Parse("224.0.0.0"), 4),      // multicast
        (IPAddress.Parse("240.0.0.0"), 4),      // reserved + broadcast
    ];

    private static readonly (IPAddress Network, int PrefixLength)[] BlockedV6 =
    [
        (IPAddress.Parse("::"), 128),           // unspecified
        (IPAddress.Parse("::1"), 128),          // loopback
        (IPAddress.Parse("100::"), 64),         // discard-only
        (IPAddress.Parse("2001:db8::"), 32),    // documentation
        (IPAddress.Parse("fc00::"), 7),         // unique local
        (IPAddress.Parse("fe80::"), 10),        // link-local
        (IPAddress.Parse("fec0::"), 10),        // site-local (deprecated)
        (IPAddress.Parse("ff00::"), 8),         // multicast
    ];

    private static readonly IPAddress Nat64Prefix = IPAddress.Parse("64:ff9b::");

    public bool IsAllowed(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.IsIPv4MappedToIPv6)
        {
            return IsAllowedV4(address.MapToIPv4());
        }

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsAllowedV4(address),
            AddressFamily.InterNetworkV6 => IsAllowedV6(address),
            _ => false,
        };
    }

    private static bool IsAllowedV4(IPAddress address) =>
        !BlockedV4.Any(range => IsInRange(address, range.Network, range.PrefixLength));

    private static bool IsAllowedV6(IPAddress address)
    {
        if (BlockedV6.Any(range => IsInRange(address, range.Network, range.PrefixLength)))
        {
            return false;
        }

        var bytes = address.GetAddressBytes();

        // NAT64 (64:ff9b::/96) and 6to4 (2002::/16) embed an IPv4 address that must be checked too.
        if (IsInRange(address, Nat64Prefix, 96))
        {
            return IsAllowedV4(new IPAddress(bytes[12..16]));
        }

        if (bytes[0] == 0x20 && bytes[1] == 0x02)
        {
            return IsAllowedV4(new IPAddress(bytes[2..6]));
        }

        // IPv4-compatible (deprecated) ::a.b.c.d
        if (bytes[..12].All(b => b == 0))
        {
            return false;
        }

        return true;
    }

    private static bool IsInRange(IPAddress address, IPAddress network, int prefixLength)
    {
        if (address.AddressFamily != network.AddressFamily)
        {
            return false;
        }

        var addressBytes = address.GetAddressBytes();
        var networkBytes = network.GetAddressBytes();
        var fullBytes = prefixLength / 8;
        var remainingBits = prefixLength % 8;

        for (var i = 0; i < fullBytes; i++)
        {
            if (addressBytes[i] != networkBytes[i])
            {
                return false;
            }
        }

        if (remainingBits == 0)
        {
            return true;
        }

        var mask = (byte)(0xFF << (8 - remainingBits));
        return (addressBytes[fullBytes] & mask) == (networkBytes[fullBytes] & mask);
    }
}
