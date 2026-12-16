using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Email;
using Application.Abstractions.Messaging;
using Application.Users.Login;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Users.TwoFactor;

public static class TwoFactorErrors
{
    public static readonly Error InvalidCode = Error.Problem(
        "Users.TwoFactorInvalidCode", "El código no es válido o ya fue usado.");

    public static readonly Error ChallengeExpired = Error.Problem(
        "Users.TwoFactorChallengeExpired", "El inicio de sesión venció. Volvé a ingresar tu contraseña.");

    public static readonly Error NotEnabled = Error.Conflict(
        "Users.TwoFactorNotEnabled", "La verificación en dos pasos no está activada.");

    public static readonly Error AlreadyEnabled = Error.Conflict(
        "Users.TwoFactorAlreadyEnabled", "La verificación en dos pasos ya está activada.");

    public static readonly Error NoPendingSetup = Error.Conflict(
        "Users.TwoFactorNoPendingSetup", "Primero generá el código QR.");
}

internal static class TwoFactorUsers
{
    public const string Issuer = "CarStore";

    /// <summary>The caller's own row, tracked. The id comes from the authenticated token.</summary>
    public static Task<User?> LoadAsync(IApplicationDbContext context, Guid userId, CancellationToken ct) =>
        context.Users.IgnoreQueryFilters().SingleOrDefaultAsync(u => u.Id == userId, ct);

    /// <summary>A TOTP code (single use per time step) or, failing that, a recovery code (single use).</summary>
    public static bool VerifySecondFactor(User user, string? code, ITwoFactorSecretProtector protector, DateTime nowUtc)
    {
        if (!user.IsTwoFactorEnabled)
            return false;

        string secret = protector.Unprotect(user.TwoFactorSecretProtected!);
        if (Totp.Verify(secret, code, nowUtc) is { } step)
            return user.TryAcceptTimeStep(step);

        return !string.IsNullOrWhiteSpace(code) && user.TryConsumeRecoveryCode(RecoveryCodes.Hash(code));
    }
}

// ---------------------------------------------------------------- login step 2

/// <summary>saas-v2 F5.1: redeems the challenge token from <c>users/login</c> with a TOTP or recovery code.</summary>
public sealed record CompleteTwoFactorLoginCommand(string TwoFactorToken, string Code) : ICommand<LoginResult>;

internal sealed class CompleteTwoFactorLoginCommandHandler(
    IApplicationDbContext context,
    ITokenProvider tokenProvider,
    ITwoFactorChallengeTokens challenges,
    ITwoFactorSecretProtector protector,
    IDateTimeProvider clock,
    IUserSessionService? sessions = null) : ICommandHandler<CompleteTwoFactorLoginCommand, LoginResult>
{
    public async Task<Result<LoginResult>> Handle(CompleteTwoFactorLoginCommand command, CancellationToken cancellationToken)
    {
        Guid? userId = challenges.Validate(command.TwoFactorToken);
        if (userId is null)
            return Result.Failure<LoginResult>(TwoFactorErrors.ChallengeExpired);

        User? user = await TwoFactorUsers.LoadAsync(context, userId.Value, cancellationToken);
        if (user is null || !user.IsActive || !user.IsTwoFactorEnabled)
            return Result.Failure<LoginResult>(TwoFactorErrors.ChallengeExpired);

        if (!TwoFactorUsers.VerifySecondFactor(user, command.Code, protector, clock.UtcNow))
            return Result.Failure<LoginResult>(TwoFactorErrors.InvalidCode);

        // Persist the consumed time step / recovery code before issuing anything.
        await context.SaveChangesAsync(cancellationToken);
        return await LoginCompletion.CompleteAsync(context, tokenProvider, user, cancellationToken, sessions);
    }
}

// ---------------------------------------------------------------- self-service management

public sealed record TwoFactorStatusResponse(bool Enabled, int RecoveryCodesLeft);

public sealed record GetTwoFactorStatusQuery : IQuery<TwoFactorStatusResponse>;

internal sealed class GetTwoFactorStatusQueryHandler(IApplicationDbContext context, IUserContext userContext)
    : IQueryHandler<GetTwoFactorStatusQuery, TwoFactorStatusResponse>
{
    public async Task<Result<TwoFactorStatusResponse>> Handle(GetTwoFactorStatusQuery query, CancellationToken cancellationToken)
    {
        User? user = await TwoFactorUsers.LoadAsync(context, userContext.UserId, cancellationToken);
        if (user is null)
            return Result.Failure<TwoFactorStatusResponse>(UserErrors.NotFound(userContext.UserId));

        return new TwoFactorStatusResponse(user.IsTwoFactorEnabled, user.TwoFactorRecoveryCodesLeft);
    }
}

public sealed record TwoFactorSetupResponse(string Secret, string OtpAuthUri);

/// <summary>Generates a new secret (pending until confirmed). Shown once as QR + text.</summary>
public sealed record BeginTwoFactorSetupCommand : ICommand<TwoFactorSetupResponse>;

internal sealed class BeginTwoFactorSetupCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    ITwoFactorSecretProtector protector) : ICommandHandler<BeginTwoFactorSetupCommand, TwoFactorSetupResponse>
{
    public async Task<Result<TwoFactorSetupResponse>> Handle(BeginTwoFactorSetupCommand command, CancellationToken cancellationToken)
    {
        User? user = await TwoFactorUsers.LoadAsync(context, userContext.UserId, cancellationToken);
        if (user is null)
            return Result.Failure<TwoFactorSetupResponse>(UserErrors.NotFound(userContext.UserId));
        if (user.IsTwoFactorEnabled)
            return Result.Failure<TwoFactorSetupResponse>(TwoFactorErrors.AlreadyEnabled);

        string secret = Totp.GenerateSecret();
        user.BeginTwoFactorSetup(protector.Protect(secret));
        await context.SaveChangesAsync(cancellationToken);

        return new TwoFactorSetupResponse(secret, Totp.OtpAuthUri(secret, user.Email.Value, TwoFactorUsers.Issuer));
    }
}

public sealed record RecoveryCodesResponse(IReadOnlyList<string> RecoveryCodes);

/// <summary>Confirms enrollment with a code from the app; returns the recovery codes (shown once).</summary>
public sealed record ConfirmTwoFactorSetupCommand(string Code) : ICommand<RecoveryCodesResponse>;

internal sealed class ConfirmTwoFactorSetupCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    ITwoFactorSecretProtector protector,
    IDateTimeProvider clock,
    IBackgroundEmailQueue? emailQueue = null) : ICommandHandler<ConfirmTwoFactorSetupCommand, RecoveryCodesResponse>
{
    public async Task<Result<RecoveryCodesResponse>> Handle(ConfirmTwoFactorSetupCommand command, CancellationToken cancellationToken)
    {
        User? user = await TwoFactorUsers.LoadAsync(context, userContext.UserId, cancellationToken);
        if (user is null)
            return Result.Failure<RecoveryCodesResponse>(UserErrors.NotFound(userContext.UserId));
        if (user.IsTwoFactorEnabled)
            return Result.Failure<RecoveryCodesResponse>(TwoFactorErrors.AlreadyEnabled);
        if (user.TwoFactorPendingSecretProtected is null)
            return Result.Failure<RecoveryCodesResponse>(TwoFactorErrors.NoPendingSetup);

        string secret = protector.Unprotect(user.TwoFactorPendingSecretProtected);
        if (Totp.Verify(secret, command.Code, clock.UtcNow) is not { } step)
            return Result.Failure<RecoveryCodesResponse>(TwoFactorErrors.InvalidCode);

        IReadOnlyList<string> codes = RecoveryCodes.Generate();
        user.ConfirmTwoFactor(clock.UtcNow, codes.Select(RecoveryCodes.Hash), step);
        await context.SaveChangesAsync(cancellationToken);
        SecurityAlerts.Notify(emailQueue, user, SecurityAlerts.TwoFactorEnabled, clock.UtcNow);

        return new RecoveryCodesResponse(codes);
    }
}

/// <summary>Turning 2FA off needs the password AND a current code (or a recovery code).</summary>
public sealed record DisableTwoFactorCommand(string Password, string Code) : ICommand;

internal sealed class DisableTwoFactorCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IPasswordHasher passwordHasher,
    ITwoFactorSecretProtector protector,
    IDateTimeProvider clock,
    IBackgroundEmailQueue? emailQueue = null) : ICommandHandler<DisableTwoFactorCommand>
{
    public async Task<Result> Handle(DisableTwoFactorCommand command, CancellationToken cancellationToken)
    {
        User? user = await TwoFactorUsers.LoadAsync(context, userContext.UserId, cancellationToken);
        if (user is null)
            return Result.Failure(UserErrors.NotFound(userContext.UserId));
        if (!user.IsTwoFactorEnabled)
            return Result.Failure(TwoFactorErrors.NotEnabled);
        if (!passwordHasher.Verify(command.Password, user.PasswordHash))
            return Result.Failure(UserErrors.InvalidCredentials);
        if (!TwoFactorUsers.VerifySecondFactor(user, command.Code, protector, clock.UtcNow))
            return Result.Failure(TwoFactorErrors.InvalidCode);

        user.DisableTwoFactor();
        await context.SaveChangesAsync(cancellationToken);
        SecurityAlerts.Notify(emailQueue, user, SecurityAlerts.TwoFactorDisabled, clock.UtcNow);
        return Result.Success();
    }
}

/// <summary>Replaces every recovery code (the old ones stop working). Needs a current TOTP code.</summary>
public sealed record RegenerateRecoveryCodesCommand(string Code) : ICommand<RecoveryCodesResponse>;

internal sealed class RegenerateRecoveryCodesCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    ITwoFactorSecretProtector protector,
    IDateTimeProvider clock,
    IBackgroundEmailQueue? emailQueue = null) : ICommandHandler<RegenerateRecoveryCodesCommand, RecoveryCodesResponse>
{
    public async Task<Result<RecoveryCodesResponse>> Handle(RegenerateRecoveryCodesCommand command, CancellationToken cancellationToken)
    {
        User? user = await TwoFactorUsers.LoadAsync(context, userContext.UserId, cancellationToken);
        if (user is null)
            return Result.Failure<RecoveryCodesResponse>(UserErrors.NotFound(userContext.UserId));
        if (!user.IsTwoFactorEnabled)
            return Result.Failure<RecoveryCodesResponse>(TwoFactorErrors.NotEnabled);

        string secret = protector.Unprotect(user.TwoFactorSecretProtected!);
        if (Totp.Verify(secret, command.Code, clock.UtcNow) is not { } step || !user.TryAcceptTimeStep(step))
            return Result.Failure<RecoveryCodesResponse>(TwoFactorErrors.InvalidCode);

        IReadOnlyList<string> codes = RecoveryCodes.Generate();
        user.ReplaceRecoveryCodes(codes.Select(RecoveryCodes.Hash));
        await context.SaveChangesAsync(cancellationToken);
        SecurityAlerts.Notify(emailQueue, user, SecurityAlerts.RecoveryCodesRegenerated, clock.UtcNow);
        return new RecoveryCodesResponse(codes);
    }
}
