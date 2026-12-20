using System.Globalization;
using Application.Abstractions.Authentication;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Infrastructure.Authentication;

/// <summary>
/// saas-v2 F5.3: validates Google ID tokens (RS256, issuer accounts.google.com, audience = our OAuth client ID).
/// Signing keys come from a provider so the JWKS download can be replaced in tests.
/// </summary>
public sealed class GoogleIdTokenVerifier(
    string? clientId,
    Func<CancellationToken, Task<IEnumerable<SecurityKey>>> signingKeys) : IGoogleIdTokenVerifier
{
    internal const string JwksUri = "https://www.googleapis.com/oauth2/v3/certs";

    private static readonly string[] ValidIssuers = ["https://accounts.google.com", "accounts.google.com"];
    private readonly JsonWebTokenHandler _handler = new();

    public bool IsEnabled => !string.IsNullOrWhiteSpace(clientId);

    public async Task<GoogleIdentity?> VerifyAsync(string idToken, CancellationToken cancellationToken)
    {
        if (!IsEnabled || string.IsNullOrWhiteSpace(idToken))
        {
            return null;
        }

        var parameters = new TokenValidationParameters
        {
            ValidIssuers = ValidIssuers,
            ValidateIssuer = true,
            ValidAudience = clientId,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = await signingKeys(cancellationToken),
            ClockSkew = TimeSpan.FromMinutes(2)
        };

        TokenValidationResult result = await _handler.ValidateTokenAsync(idToken, parameters);
        if (!result.IsValid)
        {
            return null;
        }

        string? subject = Claim(result, "sub");
        string? email = Claim(result, "email");
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        bool emailVerified = string.Equals(Claim(result, "email_verified"), "true", StringComparison.OrdinalIgnoreCase);
        return new GoogleIdentity(subject, email, emailVerified);
    }

    private static string? Claim(TokenValidationResult result, string name) =>
        result.Claims.TryGetValue(name, out object? value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;

    /// <summary>Downloads Google's signing keys and keeps them for an hour.</summary>
    public static Func<CancellationToken, Task<IEnumerable<SecurityKey>>> FromHttp(IHttpClientFactory httpClientFactory)
    {
        var gate = new SemaphoreSlim(1, 1);
        IEnumerable<SecurityKey>? cached = null;
        DateTime expiresAtUtc = DateTime.MinValue;

        return async cancellationToken =>
        {
            if (cached is not null && DateTime.UtcNow < expiresAtUtc)
            {
                return cached;
            }

            await gate.WaitAsync(cancellationToken);
            try
            {
                if (cached is not null && DateTime.UtcNow < expiresAtUtc)
                {
                    return cached;
                }

                using HttpClient client = httpClientFactory.CreateClient();
                string json = await client.GetStringAsync(JwksUri, cancellationToken);
                cached = new JsonWebKeySet(json).GetSigningKeys().ToList();
                expiresAtUtc = DateTime.UtcNow.AddHours(1);
                return cached;
            }
            finally
            {
                gate.Release();
            }
        };
    }
}
