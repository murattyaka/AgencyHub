using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using AgencyHub.Infrastructure.Files;
using Microsoft.Extensions.Options;

namespace AgencyHub.UnitTests.Infrastructure;

/// <summary>The clamd INSTREAM client against a tiny fake server: what it sends and how it reads the answer.</summary>
public sealed class ClamdScannerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ClamdScanner Scanner(int port, int timeoutSeconds = 5) =>
        new(Options.Create(new AntivirusOptions { Host = "127.0.0.1", Port = port, TimeoutSeconds = timeoutSeconds }));

    [Theory]
    [InlineData("stream: OK", ScanOutcome.Clean, null)]
    [InlineData("stream: Eicar-Test-Signature FOUND", ScanOutcome.Infected, "Eicar-Test-Signature")]
    [InlineData("INSTREAM size limit exceeded. ERROR", ScanOutcome.Unavailable, null)]
    [InlineData("", ScanOutcome.Unavailable, null)]
    [InlineData("whatever", ScanOutcome.Unavailable, null)]
    public void Answers_are_read_conservatively(string answer, ScanOutcome expected, string? signature)
    {
        var result = ClamdScanner.Interpret(answer);

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(signature, result.Signature);
    }

    [Fact]
    public async Task A_clean_file_is_streamed_in_length_prefixed_chunks_and_ends_with_a_zero_length()
    {
        using var server = new FakeClamd("stream: OK\0");
        var payload = new byte[150_000]; // three chunks: 65536 + 65536 + 18928
        Random.Shared.NextBytes(payload);

        var result = await Scanner(server.Port).ScanAsync(new MemoryStream(payload), Ct);
        var received = await server.ReceivedAsync();

        Assert.Equal(ScanOutcome.Clean, result.Outcome);
        Assert.StartsWith("zINSTREAM\0", System.Text.Encoding.ASCII.GetString(received, 0, 10), StringComparison.Ordinal);
        var chunks = new List<int>();
        var offset = 10;
        var rebuilt = new MemoryStream();
        while (true)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(received.AsSpan(offset, 4));
            offset += 4;
            if (length == 0)
            {
                break;
            }

            chunks.Add(length);
            rebuilt.Write(received, offset, length);
            offset += length;
        }

        Assert.Equal([65536, 65536, 18928], chunks);
        Assert.Equal(payload, rebuilt.ToArray());
        Assert.Equal(received.Length, offset); // nothing after the terminating zero length
    }

    [Fact]
    public async Task An_infected_file_is_reported_with_the_signature()
    {
        using var server = new FakeClamd("stream: Win.Test.EICAR_HDB-1 FOUND\0");

        var result = await Scanner(server.Port).ScanAsync(new MemoryStream("X5O!P%@AP"u8.ToArray()), Ct);

        Assert.Equal(ScanOutcome.Infected, result.Outcome);
        Assert.Equal("Win.Test.EICAR_HDB-1", result.Signature);
    }

    [Fact]
    public async Task An_unreachable_scanner_means_unknown_not_clean()
    {
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop(); // nothing listens on the port any more

        var result = await Scanner(port).ScanAsync(new MemoryStream([1, 2, 3]), Ct);

        Assert.Equal(ScanOutcome.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task A_scanner_that_never_answers_times_out_as_unavailable()
    {
        using var server = new FakeClamd(answer: null);

        var result = await Scanner(server.Port, timeoutSeconds: 1).ScanAsync(new MemoryStream([1, 2, 3]), Ct);

        Assert.Equal(ScanOutcome.Unavailable, result.Outcome);
    }

    private sealed class FakeClamd : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task<byte[]> _received;

        /// <param name="answer">Sent after the zero-length chunk; null = never answers.</param>
        public FakeClamd(string? answer)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _received = Task.Run(async () =>
            {
                using var client = await _listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                var all = new MemoryStream();
                var buffer = new byte[256 * 1024];
                var terminated = false;
                while (!terminated)
                {
                    var n = await stream.ReadAsync(buffer);
                    if (n == 0)
                    {
                        break;
                    }

                    all.Write(buffer, 0, n);
                    terminated = all.Length >= 14 && EndsWithZeroLength(all.GetBuffer().AsSpan(0, (int)all.Length));
                }

                if (answer is not null)
                {
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(answer));
                    await stream.FlushAsync();
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(3));
                }

                return all.ToArray();
            });
        }

        public int Port { get; }

        public Task<byte[]> ReceivedAsync() => _received;

        public void Dispose() => _listener.Stop();

        /// <summary>Walks "zINSTREAM\0" + [length][data]… and reports whether the zero-length terminator has arrived.</summary>
        private static bool EndsWithZeroLength(ReadOnlySpan<byte> data)
        {
            var offset = 10;
            while (offset + 4 <= data.Length)
            {
                var length = BinaryPrimitives.ReadInt32BigEndian(data.Slice(offset, 4));
                if (length == 0)
                {
                    return true;
                }

                offset += 4 + length;
            }

            return false;
        }
    }
}
