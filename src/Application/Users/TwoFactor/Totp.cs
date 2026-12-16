using System.Security.Cryptography;
using System.Text;

namespace Application.Users.TwoFactor;

/// <summary>
/// saas-v2 F5.1: RFC 6238 TOTP (HMAC-SHA1, 30 s steps, 6 digits) — what Google Authenticator, Authy and
/// 1Password expect by default. Pure and allocation-light; no external package.
/// </summary>
public static class Totp
{
    public const int Digits = 6;
    public const int StepSeconds = 30;
    /// <summary>Accept the previous and next step too: tolerates ~30 s of clock drift.</summary>
    public const int AllowedDriftSteps = 1;

    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>160-bit random secret, Base32-encoded (no padding).</summary>
    public static string GenerateSecret() => Base32Encode(RandomNumberGenerator.GetBytes(20));

    public static long TimeStepAt(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds() / StepSeconds;

    public static string Compute(string base32Secret, long timeStep)
    {
        byte[] key = Base32Decode(base32Secret);
        Span<byte> counter = stackalloc byte[8];
        for (int i = 7; i >= 0; i--)
        {
            counter[i] = (byte)(timeStep & 0xFF);
            timeStep >>= 8;
        }

        byte[] hash = HMACSHA1.HashData(key, counter);
        int offset = hash[^1] & 0x0F;
        int binary = ((hash[offset] & 0x7F) << 24)
                     | (hash[offset + 1] << 16)
                     | (hash[offset + 2] << 8)
                     | hash[offset + 3];
        int code = binary % 1_000_000;
        return code.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Returns the matching time step, or null. Constant-time compare per candidate.</summary>
    public static long? Verify(string base32Secret, string? code, DateTime nowUtc)
    {
        string normalized = Normalize(code);
        if (normalized.Length != Digits)
            return null;

        long current = TimeStepAt(nowUtc);
        byte[] given = Encoding.ASCII.GetBytes(normalized);
        for (long step = current - AllowedDriftSteps; step <= current + AllowedDriftSteps; step++)
        {
            byte[] expected = Encoding.ASCII.GetBytes(Compute(base32Secret, step));
            if (CryptographicOperations.FixedTimeEquals(expected, given))
                return step;
        }

        return null;
    }

    public static string OtpAuthUri(string base32Secret, string accountEmail, string issuer) =>
        $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(accountEmail)}" +
        $"?secret={base32Secret}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits={Digits}&period={StepSeconds}";

    public static string Normalize(string? code) =>
        new string((code ?? string.Empty).Where(char.IsDigit).ToArray());

    internal static string Base32Encode(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (byte b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
            sb.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    internal static byte[] Base32Decode(string base32)
    {
        string input = base32.Trim().TrimEnd('=').Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        var output = new List<byte>(input.Length * 5 / 8);
        int buffer = 0, bits = 0;
        foreach (char c in input)
        {
            int value = Base32Alphabet.IndexOf(c, StringComparison.Ordinal);
            if (value < 0)
                throw new FormatException("Invalid Base32 character.");
            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }

        return output.ToArray();
    }
}

/// <summary>saas-v2 F5.1: one-time recovery codes (10 × "xxxxx-xxxxx"), stored only as SHA-256 hashes.</summary>
public static class RecoveryCodes
{
    public const int Count = 10;
    private const string Alphabet = "abcdefghjkmnpqrstuvwxyz23456789";

    public static IReadOnlyList<string> Generate()
    {
        var codes = new List<string>(Count);
        for (int i = 0; i < Count; i++)
        {
            Span<char> chars = stackalloc char[10];
            for (int j = 0; j < chars.Length; j++)
                chars[j] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            codes.Add($"{chars[..5]}-{chars[5..]}");
        }

        return codes;
    }

    public static string Hash(string code)
    {
        string normalized = new string((code ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }
}
