using Domain.Shared.ValueObjects;
using SharedKernel;

namespace Domain.Users;

public sealed class User : Entity
{
    private User()
    {
        _permissions = [];
    }

    public User(
        Guid dealerId,
        string email,
        string firstName,
        string lastName,
        string passwordHash,
        Guid roleId)
    {
        _permissions = [];
        SetDealer(dealerId);
        Id = Guid.NewGuid();
        Email = new Email(email);
        FirstName = firstName;
        LastName = lastName;
        PasswordHash = passwordHash;
        RoleId = roleId;
        IsActive = true;
        CreatedAt = DateTime.UtcNow;

        Raise(new UserRegisteredDomainEvent(Id));
    }

    /// <summary>
    /// Factory for the platform-level SuperAdmin user.
    /// SuperAdmin has DealerId = Guid.Empty by contract (ADR-1); this factory
    /// bypasses the non-empty DealerId invariant enforced by SetDealer().
    /// </summary>
    public static User CreateSuperAdmin(
        string email,
        string firstName,
        string lastName,
        string passwordHash)
    {
        // Use the private parameterless EF constructor — DealerId stays Guid.Empty.
        var user = new User();

        user.Id = Guid.NewGuid();
        user.Email = new Email(email);
        user.FirstName = firstName;
        user.LastName = lastName;
        user.PasswordHash = passwordHash;
        user.RoleId = Guid.Empty;
        user.IsActive = true;
        user.CreatedAt = DateTime.UtcNow;

        user.Raise(new UserRegisteredDomainEvent(user.Id));

        return user;
    }

    public Email Email { get; private set; }
    public string FirstName { get; private set; }
    public string LastName { get; private set; }
    public string PasswordHash { get; private set; }
    public Guid RoleId { get; private set; }
    public bool IsActive { get; private set; }
    public string? Phone { get; private set; }
    public DateTime CreatedAt { get; private set; }

    /// <summary>sfc A4.1 / RN-030: when the user proved control of the address. Null = not verified.</summary>
    public DateTime? EmailVerifiedAtUtc { get; private set; }

    public bool IsEmailVerified => EmailVerifiedAtUtc is not null;

    // saas-v2 F5.1: TOTP two-factor authentication. Secrets are stored protected (Data Protection),
    // recovery codes as SHA-256 hashes (comma-separated), never in clear.
    public string? TwoFactorSecretProtected { get; private set; }
    public string? TwoFactorPendingSecretProtected { get; private set; }
    public DateTime? TwoFactorEnabledAtUtc { get; private set; }
    public string? TwoFactorRecoveryCodeHashes { get; private set; }
    /// <summary>Last accepted TOTP time step: a code can be used only once (replay protection).</summary>
    public long? TwoFactorLastTimeStep { get; private set; }

    public bool IsTwoFactorEnabled => TwoFactorEnabledAtUtc is not null && TwoFactorSecretProtected is not null;

    public int TwoFactorRecoveryCodesLeft =>
        string.IsNullOrEmpty(TwoFactorRecoveryCodeHashes) ? 0 : TwoFactorRecoveryCodeHashes.Split(',').Length;

    /// <summary>Starts (or restarts) enrollment. Does not affect an already active 2FA until confirmed.</summary>
    public void BeginTwoFactorSetup(string protectedSecret)
    {
        if (string.IsNullOrWhiteSpace(protectedSecret))
            throw new DomainException("Two-factor secret cannot be empty");

        TwoFactorPendingSecretProtected = protectedSecret;
    }

    public void ConfirmTwoFactor(DateTime nowUtc, IEnumerable<string> recoveryCodeHashes, long timeStep)
    {
        if (TwoFactorPendingSecretProtected is null)
            throw new DomainException("There is no two-factor setup to confirm");

        TwoFactorSecretProtected = TwoFactorPendingSecretProtected;
        TwoFactorPendingSecretProtected = null;
        TwoFactorEnabledAtUtc = nowUtc;
        TwoFactorLastTimeStep = timeStep;
        ReplaceRecoveryCodes(recoveryCodeHashes);
    }

    public void ReplaceRecoveryCodes(IEnumerable<string> recoveryCodeHashes)
    {
        TwoFactorRecoveryCodeHashes = string.Join(',', recoveryCodeHashes);
    }

    public void DisableTwoFactor()
    {
        TwoFactorSecretProtected = null;
        TwoFactorPendingSecretProtected = null;
        TwoFactorEnabledAtUtc = null;
        TwoFactorRecoveryCodeHashes = null;
        TwoFactorLastTimeStep = null;
    }

    /// <summary>False when the step was already used (or is older than the last accepted one).</summary>
    public bool TryAcceptTimeStep(long timeStep)
    {
        if (TwoFactorLastTimeStep is { } last && timeStep <= last)
            return false;

        TwoFactorLastTimeStep = timeStep;
        return true;
    }

    /// <summary>Single use: a matching recovery code is removed.</summary>
    public bool TryConsumeRecoveryCode(string codeHash)
    {
        if (string.IsNullOrEmpty(TwoFactorRecoveryCodeHashes))
            return false;

        var hashes = TwoFactorRecoveryCodeHashes.Split(',').ToList();
        if (!hashes.Remove(codeHash))
            return false;

        TwoFactorRecoveryCodeHashes = hashes.Count == 0 ? null : string.Join(',', hashes);
        return true;
    }

    /// <summary>
    /// Indicates whether the user is a platform-level SuperAdmin.
    /// SuperAdmin users are defined exclusively by DealerId == Guid.Empty.
    /// </summary>
    public bool IsPlatformAdmin => DealerId == Guid.Empty;

    // spr PR 4.2 / H9: this legacy grant table has no write path left for a tenant user (AddPermission/
    // RemovePermission were removed as dead code) — it is always empty for one. UsersSeeder still writes
    // to it directly, bypassing this aggregate, for the platform SuperAdmin's platform:* permissions.
    private readonly List<UserPermission> _permissions;
    public IReadOnlyCollection<UserPermission> Permissions => _permissions;

    public void SetPassword(string passwordHash)
    {
        if (string.IsNullOrWhiteSpace(passwordHash))
            throw new DomainException("Password hash cannot be empty");

        PasswordHash = passwordHash;
    }

    /// <summary>Idempotent: the first verification timestamp is kept.</summary>
    public void MarkEmailVerified(DateTime nowUtc)
    {
        EmailVerifiedAtUtc ??= nowUtc;
    }

    public void UpdatePhone(string? phone)
    {
        Phone = phone;
    }

    public void UpdateName(string firstName, string lastName)
    {
        FirstName = firstName;
        LastName = lastName;
    }

    public void UpdateRole(Guid roleId)
    {
        RoleId = roleId;
    }

    public void Deactivate()
    {
        if (!IsActive)
            throw new DomainException("User is already deactivated");

        IsActive = false;
    }

    public void Activate()
    {
        if (IsActive)
            throw new DomainException("User is already active");

        IsActive = true;
    }

}
