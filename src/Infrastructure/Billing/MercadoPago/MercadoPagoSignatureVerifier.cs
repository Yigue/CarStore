using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Infrastructure.Billing.MercadoPago;

/// <summary>
/// saas-v2 F2.2: verifies the <c>x-signature</c> header of a Mercado Pago notification. MP signs the manifest
/// <c>id:{data.id};request-id:{x-request-id};ts:{ts};</c> with HMAC-SHA256 (hex) using the webhook secret.
/// Pure and side-effect free so it is unit-testable; the comparison is constant-time and the signed
/// timestamp must be inside the tolerance window (replay protection).
/// </summary>
public static class MercadoPagoSignatureVerifier
{
    public enum Outcome
    {
        Valid,
        MissingHeader,
        MalformedHeader,
        BadSignature,
        Expired
    }

    public static Outcome Verify(
        string? signatureHeader,
        string? requestId,
        string? dataId,
        string secret,
        DateTimeOffset now,
        TimeSpan tolerance)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader))
        {
            return Outcome.MissingHeader;
        }

        string? ts = null;
        string? v1 = null;
        foreach (var part in signatureHeader.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var idx = part.IndexOf('=');
            if (idx <= 0)
            {
                continue;
            }

            var key = part[..idx].Trim();
            var value = part[(idx + 1)..].Trim();
            if (key.Equals("ts", StringComparison.OrdinalIgnoreCase))
            {
                ts = value;
            }
            else if (key.Equals("v1", StringComparison.OrdinalIgnoreCase))
            {
                v1 = value;
            }
        }

        if (string.IsNullOrEmpty(ts) || string.IsNullOrEmpty(v1) || !long.TryParse(ts, NumberStyles.None, CultureInfo.InvariantCulture, out var tsValue))
        {
            return Outcome.MalformedHeader;
        }

        var expected = ComputeSignature(secret, dataId, requestId, ts);
        byte[] expectedBytes = Encoding.ASCII.GetBytes(expected);
        byte[] receivedBytes = Encoding.ASCII.GetBytes(v1.ToLowerInvariant());
        if (!CryptographicOperations.FixedTimeEquals(expectedBytes, receivedBytes))
        {
            return Outcome.BadSignature;
        }

        // MP sends ts in milliseconds in current API versions (seconds in older ones) — accept both.
        var signedAt = tsValue > 99_999_999_999 ? DateTimeOffset.FromUnixTimeMilliseconds(tsValue) : DateTimeOffset.FromUnixTimeSeconds(tsValue);
        return (now - signedAt).Duration() > tolerance ? Outcome.Expired : Outcome.Valid;
    }

    /// <summary>Builds the signature MP would send. Exposed for the simulated provider used in tests.</summary>
    public static string ComputeSignature(string secret, string? dataId, string? requestId, string ts)
    {
        // MP docs: a data.id that is alphanumeric must be lower-cased in the manifest.
        var id = dataId?.ToLowerInvariant();
        var manifest = new StringBuilder();
        if (!string.IsNullOrEmpty(id))
        {
            manifest.Append("id:").Append(id).Append(';');
        }

        if (!string.IsNullOrEmpty(requestId))
        {
            manifest.Append("request-id:").Append(requestId).Append(';');
        }

        manifest.Append("ts:").Append(ts).Append(';');
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(manifest.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
