using System.Security.Claims;
using FluentAssertions;
using Infrastructure.Authentication;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace InfrastructureTests.Authentication;

/// <summary>saas-v2 F5.3: ID token validation (signature, issuer, audience, expiry, verified email).</summary>
public class GoogleIdTokenVerifierTests
{
    private const string ClientId = "123-test.apps.googleusercontent.com";

    private static readonly RsaSecurityKey SigningKey = new(System.Security.Cryptography.RSA.Create(2048))
    {
        KeyId = "test-key"
    };

    private static readonly RsaSecurityKey OtherKey = new(System.Security.Cryptography.RSA.Create(2048))
    {
        KeyId = "other-key"
    };

    private static GoogleIdTokenVerifier Verifier(string? clientId = ClientId) =>
        new(clientId, _ => Task.FromResult<IEnumerable<SecurityKey>>(new[] { SigningKey }));

    private static string Token(
        RsaSecurityKey key,
        string issuer = "https://accounts.google.com",
        string audience = ClientId,
        DateTime? expires = null,
        object? emailVerified = null,
        string email = "ana@autossur.com")
    {
        var claims = new Dictionary<string, object>
        {
            ["sub"] = "google-sub-1",
            ["email"] = email,
            ["email_verified"] = emailVerified ?? true
        };

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Expires = expires ?? DateTime.UtcNow.AddMinutes(10),
            Claims = claims,
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256)
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    [Fact]
    public async Task ValidToken_ReturnsTheAssertedIdentity()
    {
        var identity = await Verifier().VerifyAsync(Token(SigningKey), CancellationToken.None);

        identity.Should().NotBeNull();
        identity!.Subject.Should().Be("google-sub-1");
        identity.Email.Should().Be("ana@autossur.com");
        identity.EmailVerified.Should().BeTrue();
    }

    [Fact]
    public async Task UnverifiedEmailClaim_IsReportedAsUnverified()
    {
        var identity = await Verifier().VerifyAsync(Token(SigningKey, emailVerified: false), CancellationToken.None);

        identity!.EmailVerified.Should().BeFalse();
    }

    [Fact]
    public async Task SignedByAnotherKey_IsRejected()
    {
        var identity = await Verifier().VerifyAsync(Token(OtherKey), CancellationToken.None);

        identity.Should().BeNull();
    }

    [Fact]
    public async Task WrongAudience_IsRejected()
    {
        var identity = await Verifier().VerifyAsync(Token(SigningKey, audience: "someone-else"), CancellationToken.None);

        identity.Should().BeNull();
    }

    [Fact]
    public async Task WrongIssuer_IsRejected()
    {
        var identity = await Verifier().VerifyAsync(Token(SigningKey, issuer: "https://evil.example"), CancellationToken.None);

        identity.Should().BeNull();
    }

    [Fact]
    public async Task ExpiredToken_IsRejected()
    {
        var identity = await Verifier().VerifyAsync(
            Token(SigningKey, expires: DateTime.UtcNow.AddHours(-1)), CancellationToken.None);

        identity.Should().BeNull();
    }

    [Fact]
    public async Task WhenClientIdIsMissing_VerifierIsDisabled()
    {
        var verifier = Verifier(clientId: null);

        verifier.IsEnabled.Should().BeFalse();
        (await verifier.VerifyAsync(Token(SigningKey), CancellationToken.None)).Should().BeNull();
    }
}
