using FluentAssertions;
using Infrastructure.Billing.MercadoPago;
using Xunit;
using Outcome = Infrastructure.Billing.MercadoPago.MercadoPagoSignatureVerifier.Outcome;

namespace InfrastructureTests.Billing.MercadoPago;

/// <summary>saas-v2 F2.2/F2.9: webhook authentication — HMAC manifest, replay window, constant-time compare.</summary>
public class MercadoPagoSignatureVerifierTests
{
    private const string Secret = "whsec_mp_test";
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(10);

    private static string Header(string dataId, string requestId, DateTimeOffset at, bool millis = true, string? secret = null)
    {
        var ts = (millis ? at.ToUnixTimeMilliseconds() : at.ToUnixTimeSeconds()).ToString();
        return $"ts={ts},v1={MercadoPagoSignatureVerifier.ComputeSignature(secret ?? Secret, dataId, requestId, ts)}";
    }

    [Fact]
    public void ValidSignature_IsAccepted()
    {
        var header = Header("2c9d1ab4", "req-1", Now);
        MercadoPagoSignatureVerifier.Verify(header, "req-1", "2c9d1ab4", Secret, Now, Tolerance).Should().Be(Outcome.Valid);
    }

    [Fact]
    public void SecondsTimestamps_AreAcceptedToo()
    {
        var header = Header("123", "req-1", Now, millis: false);
        MercadoPagoSignatureVerifier.Verify(header, "req-1", "123", Secret, Now, Tolerance).Should().Be(Outcome.Valid);
    }

    [Fact]
    public void AlphanumericDataId_IsLowerCasedInTheManifest()
    {
        // MP signs the lower-cased id; a notification carrying it upper-cased must still verify.
        var header = Header("ABC123", "req-1", Now);
        MercadoPagoSignatureVerifier.Verify(header, "req-1", "abc123", Secret, Now, Tolerance).Should().Be(Outcome.Valid);
    }

    [Fact]
    public void WrongSecret_IsRejected()
    {
        var header = Header("123", "req-1", Now, secret: "another-secret");
        MercadoPagoSignatureVerifier.Verify(header, "req-1", "123", Secret, Now, Tolerance).Should().Be(Outcome.BadSignature);
    }

    [Fact]
    public void TamperedDataId_IsRejected()
    {
        var header = Header("123", "req-1", Now);
        MercadoPagoSignatureVerifier.Verify(header, "req-1", "999", Secret, Now, Tolerance).Should().Be(Outcome.BadSignature);
    }

    [Fact]
    public void TamperedRequestId_IsRejected()
    {
        var header = Header("123", "req-1", Now);
        MercadoPagoSignatureVerifier.Verify(header, "req-2", "123", Secret, Now, Tolerance).Should().Be(Outcome.BadSignature);
    }

    [Fact]
    public void ReplayedOldNotification_IsExpired()
    {
        var header = Header("123", "req-1", Now.AddMinutes(-30));
        MercadoPagoSignatureVerifier.Verify(header, "req-1", "123", Secret, Now, Tolerance).Should().Be(Outcome.Expired);
    }

    [Fact]
    public void FutureTimestampBeyondTolerance_IsExpired()
    {
        var header = Header("123", "req-1", Now.AddMinutes(30));
        MercadoPagoSignatureVerifier.Verify(header, "req-1", "123", Secret, Now, Tolerance).Should().Be(Outcome.Expired);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingHeader_IsReported(string? header)
    {
        MercadoPagoSignatureVerifier.Verify(header, "req-1", "123", Secret, Now, Tolerance).Should().Be(Outcome.MissingHeader);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("ts=abc,v1=deadbeef")]
    [InlineData("ts=123")]
    [InlineData("v1=deadbeef")]
    public void MalformedHeader_IsReported(string header)
    {
        MercadoPagoSignatureVerifier.Verify(header, "req-1", "123", Secret, Now, Tolerance).Should().Be(Outcome.MalformedHeader);
    }
}
