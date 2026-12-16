using Application.Abstractions.Authentication;
using Application.Abstractions.Email;
using Application.Users;
using Application.Users.ChangePassword;
using Application.Abstractions.Tenancy;
using Application.Users.Login;
using Application.Users.TwoFactor;
using Domain.Users;
using Infrastructure.Database;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using SharedKernel;

namespace AuthenticationTests;

/// <summary>saas-v2 F5.1: TOTP primitives, the two-step login and self-service enrollment.</summary>
public class TwoFactorTests
{
    // RFC 6238 appendix B: ASCII "12345678901234567890" (SHA1).
    private const string RfcSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    private static readonly DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options, Mock.Of<IPublisher>(), Mock.Of<ICurrentTenantService>());
    }

    private static ITwoFactorSecretProtector IdentityProtector()
    {
        var protector = new Mock<ITwoFactorSecretProtector>();
        protector.Setup(p => p.Protect(It.IsAny<string>())).Returns((string s) => "p:" + s);
        protector.Setup(p => p.Unprotect(It.IsAny<string>())).Returns((string s) => s[2..]);
        return protector.Object;
    }

    private static IDateTimeProvider Clock(DateTime now) => Mock.Of<IDateTimeProvider>(c => c.UtcNow == now);

    private static IUserContext UserContext(Guid id) => Mock.Of<IUserContext>(u => u.UserId == id);

    private static string CodeAt(DateTime utc) => Totp.Compute(RfcSecret, Totp.TimeStepAt(utc));

    /// <summary>A super admin with 2FA enabled on <see cref="RfcSecret"/> and one known recovery code.</summary>
    private static async Task<User> SeedEnabledUserAsync(ApplicationDbContext context, string recoveryCode = "abcde-12345")
    {
        User user = User.CreateSuperAdmin("admin@carstore.com", "Ada", "Admin", "hash");
        user.BeginTwoFactorSetup("p:" + RfcSecret);
        user.ConfirmTwoFactor(Now.AddDays(-1), [RecoveryCodes.Hash(recoveryCode)], Totp.TimeStepAt(Now.AddDays(-1)));
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }

    // ---------------------------------------------------------------- primitives

    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    public void Compute_MatchesRfc6238Vectors(long unixSeconds, string expected)
    {
        Totp.Compute(RfcSecret, unixSeconds / Totp.StepSeconds).Should().Be(expected);
    }

    [Fact]
    public void Verify_AcceptsOneStepOfDrift_AndRejectsMore()
    {
        Totp.Verify(RfcSecret, CodeAt(Now.AddSeconds(-30)), Now).Should().Be(Totp.TimeStepAt(Now) - 1);
        Totp.Verify(RfcSecret, CodeAt(Now.AddSeconds(30)), Now).Should().Be(Totp.TimeStepAt(Now) + 1);
        Totp.Verify(RfcSecret, CodeAt(Now.AddSeconds(-90)), Now).Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    public void Verify_RejectsMalformedCodes(string? code)
    {
        Totp.Verify(RfcSecret, code, Now).Should().BeNull();
    }

    [Fact]
    public void Verify_IgnoresSpacesInsideTheCode()
    {
        string code = CodeAt(Now);
        Totp.Verify(RfcSecret, $"{code[..3]} {code[3..]}", Now).Should().Be(Totp.TimeStepAt(Now));
    }

    [Fact]
    public void GeneratedSecret_RoundTripsThroughBase32()
    {
        string secret = Totp.GenerateSecret();
        secret.Should().HaveLength(32);
        Totp.Verify(secret, Totp.Compute(secret, Totp.TimeStepAt(Now)), Now).Should().NotBeNull();
    }

    [Fact]
    public void RecoveryCodes_AreUniqueAndHashIgnoresCaseAndSeparators()
    {
        IReadOnlyList<string> codes = RecoveryCodes.Generate();
        codes.Should().HaveCount(RecoveryCodes.Count).And.OnlyHaveUniqueItems();
        codes.Should().AllSatisfy(c => c.Should().MatchRegex("^[a-z0-9]{5}-[a-z0-9]{5}$"));

        RecoveryCodes.Hash("ABCDE-12345").Should().Be(RecoveryCodes.Hash("abcde12345"));
        RecoveryCodes.Hash("abcde-12345").Should().NotBe(RecoveryCodes.Hash("abcde-12346"));
    }

    [Fact]
    public void OtpAuthUri_ContainsIssuerAccountAndSecret()
    {
        string uri = Totp.OtpAuthUri(RfcSecret, "a@b.com", "CarStore");
        uri.Should().StartWith("otpauth://totp/CarStore:a%40b.com?");
        uri.Should().Contain($"secret={RfcSecret}").And.Contain("issuer=CarStore").And.Contain("digits=6");
    }

    [Fact]
    public void User_TimeStepIsSingleUse_AndRecoveryCodeIsConsumedOnce()
    {
        User user = User.CreateSuperAdmin("x@carstore.com", "X", "Y", "hash");
        user.BeginTwoFactorSetup("p:secret");
        user.ConfirmTwoFactor(Now, [RecoveryCodes.Hash("aaaaa-bbbbb"), RecoveryCodes.Hash("ccccc-ddddd")], 100);

        user.TryAcceptTimeStep(100).Should().BeFalse();
        user.TryAcceptTimeStep(101).Should().BeTrue();
        user.TryAcceptTimeStep(101).Should().BeFalse();

        user.TryConsumeRecoveryCode(RecoveryCodes.Hash("aaaaa-bbbbb")).Should().BeTrue();
        user.TryConsumeRecoveryCode(RecoveryCodes.Hash("aaaaa-bbbbb")).Should().BeFalse();
        user.TwoFactorRecoveryCodesLeft.Should().Be(1);
    }

    // ---------------------------------------------------------------- login

    [Fact]
    public async Task Login_ReturnsChallenge_WhenTwoFactorEnabled()
    {
        await using ApplicationDbContext context = CreateContext();
        User user = await SeedEnabledUserAsync(context);

        var hasher = Mock.Of<IPasswordHasher>(h => h.Verify("pw", "hash"));
        var tokens = new Mock<ITokenProvider>();
        var challenges = Mock.Of<ITwoFactorChallengeTokens>(c => c.Create(user.Id) == "challenge");

        var handler = new LoginUserCommandHandler(context, hasher, tokens.Object, challenges);
        Result<LoginResult> result = await handler.Handle(new LoginUserCommand("admin@carstore.com", "pw"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.TwoFactorToken.Should().Be("challenge");
        result.Value.Token.Should().BeNull();
        tokens.Verify(t => t.Create(It.IsAny<User>(), It.IsAny<Guid>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Login_FailsClosed_WhenChallengeServiceMissing()
    {
        await using ApplicationDbContext context = CreateContext();
        await SeedEnabledUserAsync(context);

        var hasher = Mock.Of<IPasswordHasher>(h => h.Verify("pw", "hash"));
        var tokens = new Mock<ITokenProvider>();

        var handler = new LoginUserCommandHandler(context, hasher, tokens.Object);
        Result<LoginResult> result = await handler.Handle(new LoginUserCommand("admin@carstore.com", "pw"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        tokens.Verify(t => t.Create(It.IsAny<User>(), It.IsAny<Guid>(), It.IsAny<string>()), Times.Never);
    }

    private static CompleteTwoFactorLoginCommandHandler CompleteHandler(
        ApplicationDbContext context, Guid? challengeUser, Mock<ITokenProvider> tokens)
    {
        tokens.Setup(t => t.Create(It.IsAny<User>(), It.IsAny<Guid>(), It.IsAny<string>())).Returns("session");
        var challenges = new Mock<ITwoFactorChallengeTokens>();
        challenges.Setup(c => c.Validate("challenge")).Returns(challengeUser);
        return new CompleteTwoFactorLoginCommandHandler(context, tokens.Object, challenges.Object, IdentityProtector(), Clock(Now));
    }

    [Fact]
    public async Task CompleteLogin_IssuesSession_ForValidCode_AndRejectsReplay()
    {
        await using ApplicationDbContext context = CreateContext();
        User user = await SeedEnabledUserAsync(context);
        var tokens = new Mock<ITokenProvider>();
        CompleteTwoFactorLoginCommandHandler handler = CompleteHandler(context, user.Id, tokens);

        Result<LoginResult> first = await handler.Handle(new("challenge", CodeAt(Now)), CancellationToken.None);
        first.IsSuccess.Should().BeTrue();
        first.Value.Token.Should().Be("session");

        Result<LoginResult> replay = await handler.Handle(new("challenge", CodeAt(Now)), CancellationToken.None);
        replay.Error.Should().Be(TwoFactorErrors.InvalidCode);
    }

    [Fact]
    public async Task CompleteLogin_AcceptsRecoveryCodeOnce()
    {
        await using ApplicationDbContext context = CreateContext();
        User user = await SeedEnabledUserAsync(context, "zzzzz-99999");
        var tokens = new Mock<ITokenProvider>();
        CompleteTwoFactorLoginCommandHandler handler = CompleteHandler(context, user.Id, tokens);

        (await handler.Handle(new("challenge", "ZZZZZ-99999"), CancellationToken.None)).IsSuccess.Should().BeTrue();
        (await handler.Handle(new("challenge", "zzzzz-99999"), CancellationToken.None)).Error
            .Should().Be(TwoFactorErrors.InvalidCode);
    }

    [Fact]
    public async Task CompleteLogin_RejectsExpiredChallenge()
    {
        await using ApplicationDbContext context = CreateContext();
        await SeedEnabledUserAsync(context);
        var tokens = new Mock<ITokenProvider>();
        CompleteTwoFactorLoginCommandHandler handler = CompleteHandler(context, null, tokens);

        Result<LoginResult> result = await handler.Handle(new("challenge", CodeAt(Now)), CancellationToken.None);

        result.Error.Should().Be(TwoFactorErrors.ChallengeExpired);
        tokens.Verify(t => t.Create(It.IsAny<User>(), It.IsAny<Guid>(), It.IsAny<string>()), Times.Never);
    }

    // ---------------------------------------------------------------- enrollment

    [Fact]
    public async Task SetupConfirmDisable_FullFlow()
    {
        await using ApplicationDbContext context = CreateContext();
        User user = User.CreateSuperAdmin("me@carstore.com", "Me", "Self", "hash");
        context.Users.Add(user);
        await context.SaveChangesAsync();

        ITwoFactorSecretProtector protector = IdentityProtector();
        IUserContext me = UserContext(user.Id);

        Result<TwoFactorSetupResponse> setup = await new BeginTwoFactorSetupCommandHandler(context, me, protector)
            .Handle(new BeginTwoFactorSetupCommand(), CancellationToken.None);
        setup.IsSuccess.Should().BeTrue();
        string secret = setup.Value.Secret;
        setup.Value.OtpAuthUri.Should().Contain(secret);

        var confirm = new ConfirmTwoFactorSetupCommandHandler(context, me, protector, Clock(Now));
        (await confirm.Handle(new("000000"), CancellationToken.None)).Error.Should().Be(TwoFactorErrors.InvalidCode);

        string code = Totp.Compute(secret, Totp.TimeStepAt(Now));
        Result<RecoveryCodesResponse> confirmed = await confirm.Handle(new(code), CancellationToken.None);
        confirmed.IsSuccess.Should().BeTrue();
        confirmed.Value.RecoveryCodes.Should().HaveCount(RecoveryCodes.Count);
        user.IsTwoFactorEnabled.Should().BeTrue();

        // The enrollment code cannot be reused to turn 2FA off.
        var hasher = Mock.Of<IPasswordHasher>(h => h.Verify("pw", "hash"));
        var disable = new DisableTwoFactorCommandHandler(context, me, hasher, protector, Clock(Now));
        (await disable.Handle(new("pw", code), CancellationToken.None)).Error.Should().Be(TwoFactorErrors.InvalidCode);
        (await disable.Handle(new("wrong", confirmed.Value.RecoveryCodes[0]), CancellationToken.None)).Error
            .Should().Be(UserErrors.InvalidCredentials);

        Result off = await disable.Handle(new("pw", confirmed.Value.RecoveryCodes[0]), CancellationToken.None);
        off.IsSuccess.Should().BeTrue();
        user.IsTwoFactorEnabled.Should().BeFalse();
        user.TwoFactorRecoveryCodesLeft.Should().Be(0);
    }

    [Fact]
    public async Task RegenerateRecoveryCodes_InvalidatesOldCodes()
    {
        await using ApplicationDbContext context = CreateContext();
        User user = await SeedEnabledUserAsync(context, "olddd-codes");

        var handler = new RegenerateRecoveryCodesCommandHandler(context, UserContext(user.Id), IdentityProtector(), Clock(Now));
        Result<RecoveryCodesResponse> result = await handler.Handle(new(CodeAt(Now)), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        user.TwoFactorRecoveryCodesLeft.Should().Be(RecoveryCodes.Count);
        user.TryConsumeRecoveryCode(RecoveryCodes.Hash("olddd-codes")).Should().BeFalse();
    }

    [Fact]
    public async Task BeginSetup_Conflicts_WhenAlreadyEnabled()
    {
        await using ApplicationDbContext context = CreateContext();
        User user = await SeedEnabledUserAsync(context);

        Result<TwoFactorSetupResponse> result = await new BeginTwoFactorSetupCommandHandler(context, UserContext(user.Id), IdentityProtector())
            .Handle(new BeginTwoFactorSetupCommand(), CancellationToken.None);

        result.Error.Should().Be(TwoFactorErrors.AlreadyEnabled);
    }

    // ---------------------------------------------------------------- F5.5 security alerts

    [Fact]
    public async Task DisablingTwoFactor_QueuesSecurityAlert_ToTheAccountEmail()
    {
        await using ApplicationDbContext context = CreateContext();
        User user = await SeedEnabledUserAsync(context, "reco1-reco1");
        var queue = new Mock<IBackgroundEmailQueue>();
        queue.Setup(q => q.TryEnqueue(It.IsAny<EmailTemplate>(), It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>()))
            .Returns(true);

        var handler = new DisableTwoFactorCommandHandler(
            context, UserContext(user.Id), Mock.Of<IPasswordHasher>(h => h.Verify("pw", "hash")), IdentityProtector(), Clock(Now), queue.Object);
        (await handler.Handle(new("pw", "reco1-reco1"), CancellationToken.None)).IsSuccess.Should().BeTrue();

        queue.Verify(q => q.TryEnqueue(
            EmailTemplate.SecurityAlert,
            "admin@carstore.com",
            It.Is<IReadOnlyDictionary<string, string>>(m => m["Event"] == SecurityAlerts.TwoFactorDisabled && m["Name"] == "Ada")), Times.Once);
    }

    [Fact]
    public async Task FailedDisable_SendsNoAlert()
    {
        await using ApplicationDbContext context = CreateContext();
        User user = await SeedEnabledUserAsync(context);
        var queue = new Mock<IBackgroundEmailQueue>();

        var handler = new DisableTwoFactorCommandHandler(
            context, UserContext(user.Id), Mock.Of<IPasswordHasher>(), IdentityProtector(), Clock(Now), queue.Object);
        (await handler.Handle(new("wrong", "000000"), CancellationToken.None)).IsFailure.Should().BeTrue();

        queue.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ChangingPassword_QueuesSecurityAlert()
    {
        await using ApplicationDbContext context = CreateContext();
        User user = await SeedEnabledUserAsync(context);
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.Verify("old", "hash")).Returns(true);
        hasher.Setup(h => h.Hash("NewPassw0rd!")).Returns("newhash");
        var queue = new Mock<IBackgroundEmailQueue>();

        var handler = new ChangePasswordCommandHandler(context, UserContext(user.Id), hasher.Object, queue.Object, Clock(Now));
        (await handler.Handle(new ChangePasswordCommand("old", "NewPassw0rd!"), CancellationToken.None)).IsSuccess.Should().BeTrue();

        queue.Verify(q => q.TryEnqueue(
            EmailTemplate.SecurityAlert,
            "admin@carstore.com",
            It.Is<IReadOnlyDictionary<string, string>>(m => m["Event"] == SecurityAlerts.PasswordChanged)), Times.Once);
    }
}
