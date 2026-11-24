using System.Net;
using AgencyHub.Infrastructure.Outbound;

namespace AgencyHub.UnitTests.Outbound;

public sealed class PublicInternetAddressPolicyTests
{
    private readonly PublicInternetAddressPolicy _policy = new();

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("93.184.215.14")]
    [InlineData("172.15.255.255")]   // just below 172.16/12
    [InlineData("172.32.0.0")]       // just above 172.16/12
    [InlineData("100.128.0.0")]      // just above CGNAT
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2a00:1450:4001:80e::200e")]
    [InlineData("2002:0808:0808::1")] // 6to4 of 8.8.8.8
    public void Public_addresses_are_allowed(string address)
    {
        Assert.True(_policy.IsAllowed(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("10.0.0.1")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]  // cloud metadata
    [InlineData("100.64.0.1")]       // CGNAT
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("192.0.2.10")]
    [InlineData("198.18.0.1")]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("fe80::1")]
    [InlineData("ff02::1")]
    [InlineData("2001:db8::1")]
    [InlineData("::ffff:127.0.0.1")]  // IPv4-mapped loopback
    [InlineData("::ffff:10.0.0.1")]   // IPv4-mapped private
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("64:ff9b::7f00:1")]   // NAT64 of 127.0.0.1
    [InlineData("64:ff9b::a9fe:a9fe")] // NAT64 of 169.254.169.254
    [InlineData("2002:7f00:0001::1")] // 6to4 of 127.0.0.1
    [InlineData("::127.0.0.1")]       // IPv4-compatible (deprecated)
    public void Internal_and_reserved_addresses_are_blocked(string address)
    {
        Assert.False(_policy.IsAllowed(IPAddress.Parse(address)));
    }
}
