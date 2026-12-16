namespace Application.Abstractions.Authentication;

/// <summary>saas-v2 F5.1: protects TOTP secrets at rest (Data Protection, purpose <c>auth.totp.v1</c>).</summary>
public interface ITwoFactorSecretProtector
{
    string Protect(string base32Secret);

    string Unprotect(string protectedSecret);
}

/// <summary>
/// saas-v2 F5.1: short-lived token proving the password step passed, redeemed only by
/// <c>POST auth/login/2fa</c>. Signed with a dedicated audience so the API's bearer authentication
/// never accepts it as a session.
/// </summary>
public interface ITwoFactorChallengeTokens
{
    string Create(Guid userId);

    /// <summary>The user id, or null when the token is invalid or expired.</summary>
    Guid? Validate(string token);
}
