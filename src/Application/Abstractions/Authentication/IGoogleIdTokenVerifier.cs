namespace Application.Abstractions.Authentication;

/// <summary>saas-v2 F5.3: the identity Google asserts in a verified ID token.</summary>
public sealed record GoogleIdentity(string Subject, string Email, bool EmailVerified);

/// <summary>
/// Validates a Google ID token (signature, issuer, audience, lifetime). Disabled (<see cref="IsEnabled"/> false)
/// until an OAuth client ID is configured, so login with Google is off by default.
/// </summary>
public interface IGoogleIdTokenVerifier
{
    bool IsEnabled { get; }

    /// <summary>Returns the asserted identity, or null when the token is not valid.</summary>
    Task<GoogleIdentity?> VerifyAsync(string idToken, CancellationToken cancellationToken);
}
