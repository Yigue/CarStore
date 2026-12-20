using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Shared.ValueObjects;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Users.Login.GoogleLogin;

/// <summary>saas-v2 F5.3: sign in with a Google ID token. Only users that already exist are matched, by email.</summary>
public sealed record GoogleLoginCommand(string IdToken) : ICommand<LoginResult>;

internal static class GoogleLoginErrors
{
    public static readonly Error Disabled = Error.Problem(
        "GoogleLogin.Disabled",
        "El inicio de sesión con Google no está habilitado en este entorno.");
}

internal sealed class GoogleLoginCommandHandler(
    IApplicationDbContext context,
    IGoogleIdTokenVerifier verifier,
    ITokenProvider tokenProvider,
    ITwoFactorChallengeTokens? twoFactorChallenges = null,
    IUserSessionService? sessions = null) : ICommandHandler<GoogleLoginCommand, LoginResult>
{
    public async Task<Result<LoginResult>> Handle(GoogleLoginCommand command, CancellationToken cancellationToken)
    {
        if (!verifier.IsEnabled)
        {
            return Result.Failure<LoginResult>(GoogleLoginErrors.Disabled);
        }

        GoogleIdentity? identity = await verifier.VerifyAsync(command.IdToken, cancellationToken);

        // Google must assert that the address is verified; otherwise anyone could claim someone else's email.
        if (identity is null || !identity.EmailVerified)
        {
            return Result.Failure<LoginResult>(UserErrors.InvalidCredentials);
        }

        var email = new Email(identity.Email);

        // Same cross-tenant lookup as the password login. No account is created from a Google sign-in.
        User? user = await context.Users
            .AsNoTracking()
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(u => (string)u.Email == email.Value, cancellationToken);

        if (user is null)
        {
            return Result.Failure<LoginResult>(UserErrors.InvalidCredentials);
        }

        // A second factor still applies, exactly as with the password.
        if (user.IsTwoFactorEnabled)
        {
            if (twoFactorChallenges is null)
            {
                return Result.Failure<LoginResult>(UserErrors.InvalidCredentials);
            }

            return LoginResult.RequiresTwoFactor(twoFactorChallenges.Create(user.Id));
        }

        return await LoginCompletion.CompleteAsync(context, tokenProvider, user, cancellationToken, sessions);
    }
}
