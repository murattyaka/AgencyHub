using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace AgencyHub.Infrastructure.NameResolution;

public enum DnsQueryStatus
{
    Ok = 0,
    /// <summary>NXDOMAIN or the name exists without records of the requested type.</summary>
    NotFound = 1,
    /// <summary>Timeout, server failure or unreadable answer: the result is unknown, not negative.</summary>
    Failed = 2,
}

public sealed record DnsQueryResult(DnsQueryStatus Status, IReadOnlyList<string> Records, string? Error = null)
{
    public static DnsQueryResult NotFound { get; } = new(DnsQueryStatus.NotFound, []);
}

public sealed record MxRecord(int Preference, string Exchange);

/// <summary>TXT and MX lookups (domain ownership proof, SPF/DMARC/MX checks). .NET has no built-in TXT resolver.</summary>
public interface IDnsRecordResolver
{
    Task<DnsQueryResult> GetTxtAsync(string name, CancellationToken cancellationToken);

    Task<(DnsQueryStatus Status, IReadOnlyList<MxRecord> Records)> GetMxAsync(string name, CancellationToken cancellationToken);

    /// <summary>Authoritative name servers of a zone (lower-case, sorted).</summary>
    Task<DnsQueryResult> GetNsAsync(string name, CancellationToken cancellationToken);
}

public sealed class DnsOptions
{
    public const string SectionName = "Dns";

    /// <summary>Resolver addresses. Empty = the operating system's configured DNS servers.</summary>
    public string[] Servers { get; set; } = [];

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(3);
}

/// <summary>
/// Minimal RFC 1035 stub resolver: one question, recursion desired, UDP with TCP fallback on truncation.
/// Queries only go to the configured/system resolvers (never to an address taken from user input), so the
/// user-controlled part is the queried name only.
/// </summary>
public sealed class DnsRecordResolver : IDnsRecordResolver
{
    internal const ushort TypeTxt = 16;
    internal const ushort TypeMx = 15;
    internal const ushort TypeNs = 2;

    private readonly IOptions<DnsOptions> _options;

    public DnsRecordResolver(IOptions<DnsOptions> options)
    {
        _options = options;
    }

    public async Task<DnsQueryResult> GetTxtAsync(string name, CancellationToken cancellationToken)
    {
        var (status, answers, error) = await QueryAsync(name, TypeTxt, cancellationToken);
        return status == DnsQueryStatus.Ok
            ? new DnsQueryResult(DnsQueryStatus.Ok, answers.Select(a => DnsMessage.ReadTxt(a.Message, a.Offset, a.Length)).ToList())
            : new DnsQueryResult(status, [], error);
    }

    public async Task<(DnsQueryStatus Status, IReadOnlyList<MxRecord> Records)> GetMxAsync(string name, CancellationToken cancellationToken)
    {
        var (status, answers, _) = await QueryAsync(name, TypeMx, cancellationToken);
        if (status != DnsQueryStatus.Ok)
        {
            return (status, []);
        }

        var records = answers.Select(a =>
        {
            var preference = BinaryPrimitives.ReadUInt16BigEndian(a.Message.AsSpan(a.Offset, 2));
            var offset = a.Offset + 2;
            return new MxRecord(preference, DnsMessage.ReadName(a.Message, ref offset));
        }).OrderBy(r => r.Preference).ToList();
        return (DnsQueryStatus.Ok, records);
    }

    public async Task<DnsQueryResult> GetNsAsync(string name, CancellationToken cancellationToken)
    {
        var (status, answers, error) = await QueryAsync(name, TypeNs, cancellationToken);
        if (status != DnsQueryStatus.Ok)
        {
            return new DnsQueryResult(status, [], error);
        }

        var names = answers.Select(a =>
        {
            var offset = a.Offset;
            return DnsMessage.ReadName(a.Message, ref offset).ToLowerInvariant();
        }).Distinct().Order(StringComparer.Ordinal).ToList();
        return new DnsQueryResult(DnsQueryStatus.Ok, names);
    }

    private async Task<(DnsQueryStatus Status, IReadOnlyList<DnsAnswer> Answers, string? Error)> QueryAsync(string name, ushort type, CancellationToken cancellationToken)
    {
        if (!DnsMessage.IsValidName(name))
        {
            return (DnsQueryStatus.NotFound, [], "Invalid name.");
        }

        string? lastError = null;
        foreach (var server in Servers())
        {
            var id = (ushort)RandomNumberGenerator.GetInt32(ushort.MaxValue);
            var query = DnsMessage.BuildQuery(id, name, type);
            try
            {
                var response = await SendUdpAsync(server, query, cancellationToken);
                if (DnsMessage.IsTruncated(response))
                {
                    response = await SendTcpAsync(server, query, cancellationToken);
                }

                var parsed = DnsMessage.Parse(response, id, type);
                if (parsed.Status != DnsQueryStatus.Failed)
                {
                    return parsed;
                }

                lastError = parsed.Error;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException or FormatException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                lastError = ex is OperationCanceledException ? "DNS timeout." : ex.Message;
            }
        }

        return (DnsQueryStatus.Failed, [], lastError ?? "No DNS server configured.");
    }

    private IEnumerable<IPAddress> Servers()
    {
        var configured = _options.Value.Servers.Select(s => IPAddress.TryParse(s, out var ip) ? ip : null).OfType<IPAddress>().ToList();
        if (configured.Count > 0)
        {
            return configured;
        }

        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().DnsAddresses)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork || (a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6SiteLocal))
            .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .Distinct()
            .Take(3);
    }

    private async Task<byte[]> SendUdpAsync(IPAddress server, byte[] query, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Value.Timeout);
        using var udp = new UdpClient(server.AddressFamily);
        await udp.SendAsync(query, new IPEndPoint(server, 53), timeout.Token);
        var result = await udp.ReceiveAsync(timeout.Token);
        return result.Buffer;
    }

    private async Task<byte[]> SendTcpAsync(IPAddress server, byte[] query, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Value.Timeout);
        using var tcp = new TcpClient(server.AddressFamily);
        await tcp.ConnectAsync(server, 53, timeout.Token);
        var stream = tcp.GetStream();

        var framed = new byte[query.Length + 2];
        BinaryPrimitives.WriteUInt16BigEndian(framed, (ushort)query.Length);
        query.CopyTo(framed, 2);
        await stream.WriteAsync(framed, timeout.Token);

        var lengthBytes = new byte[2];
        await stream.ReadExactlyAsync(lengthBytes, timeout.Token);
        var response = new byte[BinaryPrimitives.ReadUInt16BigEndian(lengthBytes)];
        await stream.ReadExactlyAsync(response, timeout.Token);
        return response;
    }
}

internal sealed record DnsAnswer(byte[] Message, int Offset, int Length);

/// <summary>DNS wire format (RFC 1035): query building and answer parsing. Pure; unit tested.</summary>
internal static class DnsMessage
{
    private const int HeaderLength = 12;
    private const int MaxPointerJumps = 20;

    public static bool IsValidName(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= 253
        && name.TrimEnd('.').Split('.').All(label => label.Length is > 0 and <= 63 && label.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));

    public static byte[] BuildQuery(ushort id, string name, ushort type)
    {
        var buffer = new List<byte>(HeaderLength + name.Length + 6);
        Span<byte> header = stackalloc byte[HeaderLength];
        BinaryPrimitives.WriteUInt16BigEndian(header, id);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..], 0x0100); // standard query, recursion desired
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], 1);      // QDCOUNT
        buffer.AddRange(header.ToArray());

        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            buffer.Add((byte)label.Length);
            buffer.AddRange(Encoding.ASCII.GetBytes(label));
        }

        buffer.Add(0);
        buffer.Add((byte)(type >> 8));
        buffer.Add((byte)type);
        buffer.Add(0);
        buffer.Add(1); // IN
        return [.. buffer];
    }

    public static bool IsTruncated(byte[] message) => message.Length >= 4 && (message[2] & 0x02) != 0;

    public static (DnsQueryStatus Status, IReadOnlyList<DnsAnswer> Answers, string? Error) Parse(byte[] message, ushort expectedId, ushort type)
    {
        if (message.Length < HeaderLength || BinaryPrimitives.ReadUInt16BigEndian(message) != expectedId)
        {
            return (DnsQueryStatus.Failed, [], "Unexpected DNS response.");
        }

        var flags = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(2));
        var rcode = flags & 0x000F;
        if (rcode == 3)
        {
            return (DnsQueryStatus.NotFound, [], null); // NXDOMAIN
        }

        if (rcode != 0)
        {
            return (DnsQueryStatus.Failed, [], $"DNS error code {rcode}.");
        }

        var questions = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(4));
        var answers = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(6));
        var offset = HeaderLength;
        for (var i = 0; i < questions; i++)
        {
            ReadName(message, ref offset);
            offset += 4;
        }

        var result = new List<DnsAnswer>();
        for (var i = 0; i < answers; i++)
        {
            ReadName(message, ref offset);
            EnsureAvailable(message, offset, 10);
            var recordType = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(offset));
            var length = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(offset + 8));
            offset += 10;
            EnsureAvailable(message, offset, length);
            if (recordType == type)
            {
                result.Add(new DnsAnswer(message, offset, length));
            }

            offset += length; // CNAMEs and other types are skipped; the resolver already followed the chain
        }

        return result.Count == 0 ? (DnsQueryStatus.NotFound, [], null) : (DnsQueryStatus.Ok, result, null);
    }

    /// <summary>A TXT record is one or more length-prefixed strings; they are concatenated (RFC 7208 §3.3).</summary>
    public static string ReadTxt(byte[] message, int offset, int length)
    {
        var builder = new StringBuilder();
        var end = offset + length;
        while (offset < end)
        {
            var size = message[offset++];
            EnsureAvailable(message, offset, size);
            builder.Append(Encoding.UTF8.GetString(message, offset, Math.Min(size, end - offset)));
            offset += size;
        }

        return builder.ToString();
    }

    /// <summary>Reads a (possibly compressed) domain name and advances <paramref name="offset"/> past it.</summary>
    public static string ReadName(byte[] message, ref int offset)
    {
        var labels = new List<string>();
        var position = offset;
        var jumped = false;
        var jumps = 0;

        while (true)
        {
            EnsureAvailable(message, position, 1);
            var length = message[position];
            if ((length & 0xC0) == 0xC0)
            {
                EnsureAvailable(message, position, 2);
                if (++jumps > MaxPointerJumps)
                {
                    throw new FormatException("DNS name compression loop.");
                }

                var pointer = ((length & 0x3F) << 8) | message[position + 1];
                if (!jumped)
                {
                    offset = position + 2;
                }

                jumped = true;
                position = pointer;
                continue;
            }

            if (length == 0)
            {
                if (!jumped)
                {
                    offset = position + 1;
                }

                return string.Join('.', labels);
            }

            EnsureAvailable(message, position + 1, length);
            labels.Add(Encoding.ASCII.GetString(message, position + 1, length));
            position += length + 1;
        }
    }

    private static void EnsureAvailable(byte[] message, int offset, int count)
    {
        if (offset < 0 || count < 0 || offset + count > message.Length)
        {
            throw new FormatException("Truncated DNS message.");
        }
    }
}
