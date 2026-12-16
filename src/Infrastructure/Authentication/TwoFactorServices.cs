using System.Security.Claims;
using System.Text;
using Application.Abstractions.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Infrastructure.Authentication;

internal sealed class DataProtectionTwoFactorSecretProtector(IDataProtectionProvider provider) : ITwoFactorSecretProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("auth.totp.v1");

    public string Protect(string base32Secret) => _protector.Protect(base32Secret);

    public string Unprotect(string protectedSecret) => _protector.Unprotect(protectedSecret);
}

internal sealed class TwoFactorChallengeTokens(IConfiguration configuration) : ITwoFactorChallengeTokens
{
    private const int LifetimeMinutes = 5;

    // Same issuer/audience fallbacks as the bearer setup, plus a ":2fa" suffix so the session
    // authentication (ValidAudience = Jwt:Audience) rejects this token outright.
    private string Issuer => configuration["Jwt:Issuer"] ?? "carstore";

    private string Audience => $"{configuration["Jwt:Audience"] ?? "carstore-api"}:2fa";

    private SymmetricSecurityKey Key => new(Encoding.UTF8.GetBytes(configuration["Jwt:Secret"]!));

    public string Create(Guid userId)
    {
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, userId.ToString())]),
            Expires = DateTime.UtcNow.AddMinutes(LifetimeMinutes),
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha256),
            Issuer = Issuer,
            Audience = Audience
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    public Guid? Validate(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return null;

        TokenValidationResult result = new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = Issuer,
            ValidateAudience = true,
            ValidAudience = Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = Key,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        }).GetAwaiter().GetResult();

        if (!result.IsValid || !result.Claims.TryGetValue(JwtRegisteredClaimNames.Sub, out object? sub))
            return null;

        return Guid.TryParse(sub?.ToString(), out Guid userId) ? userId : null;
    }
}
