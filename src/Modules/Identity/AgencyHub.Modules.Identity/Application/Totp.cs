using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AgencyHub.Modules.Identity.Application;

/// <summary>
/// Time-based one-time passwords (RFC 6238 / RFC 4226): HMAC-SHA1, 6 digits, 30-second steps.
/// These are the defaults every authenticator app (Microsoft/Google Authenticator, 1Password, ...) supports.
/// </summary>
internal static class Totp
{
    public const int Digits = 6;
    public const int StepSeconds = 30;
    public const int SecretBytes = 20; // 160 bits, as recommended by RFC 4226

    /// <summary>Accepted clock drift in steps on each side (±30 s).</summary>
    public const int AllowedDriftSteps = 1;

    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static byte[] GenerateSecret() => RandomNumberGenerator.GetBytes(SecretBytes);

    public static long StepAt(DateTimeOffset time) => time.ToUnixTimeSeconds() / StepSeconds;

    public static string ComputeCode(ReadOnlySpan<byte> secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        for (var i = 7; i >= 0; i--)
        {
            counter[i] = (byte)(step & 0xFF);
            step >>= 8;
        }

        Span<byte> hash = stackalloc byte[20];
#pragma warning disable CA5350 // HMAC-SHA1 is mandated by RFC 6238 / authenticator apps; HMAC use is not affected by SHA-1 collisions.
        HMACSHA1.HashData(secret, counter, hash);
#pragma warning restore CA5350

        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        var code = binary % 1_000_000;
        return code.ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Verifies a code within the allowed drift. Steps at or before <paramref name="lastUsedStep"/> are rejected,
    /// so an observed code cannot be replayed.
    /// </summary>
    public static bool TryVerify(ReadOnlySpan<byte> secret, string? code, DateTimeOffset now, long? lastUsedStep, out long matchedStep)
    {
        matchedStep = 0;
        var normalized = NormalizeCode(code);
        if (normalized is null)
        {
            return false;
        }

        var current = StepAt(now);
        var found = false;
        for (var step = current - AllowedDriftSteps; step <= current + AllowedDriftSteps; step++)
        {
            if (lastUsedStep is { } last && step <= last)
            {
                continue;
            }

            // Constant-time comparison; keep looping so timing does not reveal which step matched.
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(ComputeCode(secret, step)), Encoding.ASCII.GetBytes(normalized)) && !found)
            {
                matchedStep = step;
                found = true;
            }
        }

        return found;
    }

    /// <summary>Accepts "123456" and "123 456"; anything else is not a TOTP code.</summary>
    public static string? NormalizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var digits = code.Replace(" ", string.Empty, StringComparison.Ordinal);
        return digits.Length == Digits && digits.All(char.IsAsciiDigit) ? digits : null;
    }

    public static string ToBase32(ReadOnlySpan<byte> data)
    {
        var builder = new StringBuilder((data.Length + 4) / 5 * 8);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                builder.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            builder.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]);
        }

        return builder.ToString();
    }

    /// <summary>otpauth:// URI understood by authenticator apps (rendered as a QR code by the web client).</summary>
    public static string BuildUri(string issuer, string accountName, ReadOnlySpan<byte> secret)
    {
        var label = Uri.EscapeDataString(issuer) + ":" + Uri.EscapeDataString(accountName);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"otpauth://totp/{label}?secret={ToBase32(secret)}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits={Digits}&period={StepSeconds}");
    }
}

/// <summary>Recovery codes: 10 codes of 10 base32 characters (50 bits each), shown once, stored hashed.</summary>
internal static class RecoveryCodes
{
    public const int Count = 10;

    public static IReadOnlyList<string> Generate()
    {
        var codes = new List<string>(Count);
        for (var i = 0; i < Count; i++)
        {
            var raw = Totp.ToBase32(RandomNumberGenerator.GetBytes(7))[..10];
            codes.Add($"{raw[..5]}-{raw[5..]}");
        }

        return codes;
    }

    /// <summary>Case, spaces and dashes are ignored so users can type the code loosely.</summary>
    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var normalized = new string(code.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        return normalized.Length == 10 ? normalized : null;
    }

    public static string Hash(string normalizedCode) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedCode)));
}
