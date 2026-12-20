using Application.Abstractions.Authentication;
using Application.Users.Login;
using Application.Users.Login.GoogleLogin;
using Application.UnitTests;
using Domain.Users;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using SharedKernel;
using Xunit;

namespace Application.UnitTests.Users;

/// <summary>saas-v2 F5.3: Google sign-in only links existing, email-verified accounts and keeps the 2FA rule.</summary>
public class GoogleLoginCommandHandlerTests
{
    private readonly TestApplicationDbContext _context = new(
        new DbContextOptionsBuilder<TestApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private readonly Mock<IGoogleIdTokenVerifier> _verifier = new();
    private readonly Mock<ITokenProvider> _tokens = new();

    public GoogleLoginCommandHandlerTests()
    {
        _verifier.SetupGet(v => v.IsEnabled).Returns(true);
        _tokens.Setup(t => t.Create(It.IsAny<User>(), It.IsAny<Guid>(), It.IsAny<string>())).Returns("session-token");
    }

    private GoogleLoginCommandHandler Handler(ITwoFactorChallengeTokens? challenges = null) =>
        new(_context, _verifier.Object, _tokens.Object, challenges);

    private async Task<User> AddUserAsync(string email)
    {
        Guid dealerId = Guid.NewGuid();
        var role = new Role(dealerId, "Vendedor", "Vendedor");
        var user = new User(dealerId, email, "Ana", "Pérez", "hash", role.Id);
        _context.Roles.Add(role);
        _context.Users.Add(user);
        await _context.SaveChangesAsync();
        return user;
    }

    [Fact]
    public async Task VerifiedGoogleEmail_OfExistingUser_LogsIn()
    {
        await AddUserAsync("ana@autossur.com");
        _verifier.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleIdentity("google-sub", "ana@autossur.com", EmailVerified: true));

        Result<LoginResult> result = await Handler().Handle(new GoogleLoginCommand("id-token"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Token.Should().Be("session-token");
    }

    [Fact]
    public async Task UnverifiedGoogleEmail_IsRejected()
    {
        await AddUserAsync("ana@autossur.com");
        _verifier.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleIdentity("google-sub", "ana@autossur.com", EmailVerified: false));

        Result<LoginResult> result = await Handler().Handle(new GoogleLoginCommand("id-token"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(UserErrors.InvalidCredentials);
    }

    [Fact]
    public async Task InvalidToken_IsRejected()
    {
        _verifier.Setup(v => v.VerifyAsync("bad", It.IsAny<CancellationToken>())).ReturnsAsync((GoogleIdentity?)null);

        Result<LoginResult> result = await Handler().Handle(new GoogleLoginCommand("bad"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(UserErrors.InvalidCredentials);
    }

    [Fact]
    public async Task UnknownEmail_DoesNotCreateAnAccount()
    {
        _verifier.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleIdentity("google-sub", "nadie@autossur.com", EmailVerified: true));

        Result<LoginResult> result = await Handler().Handle(new GoogleLoginCommand("id-token"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        _context.Users.IgnoreQueryFilters().Should().BeEmpty();
    }

    [Fact]
    public async Task WhenNotConfigured_ReturnsDisabledWithoutVerifying()
    {
        _verifier.SetupGet(v => v.IsEnabled).Returns(false);

        Result<LoginResult> result = await Handler().Handle(new GoogleLoginCommand("id-token"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("GoogleLogin.Disabled");
        _verifier.Verify(v => v.VerifyAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UserWithTwoFactor_GetsAChallengeInsteadOfASession()
    {
        var user = await AddUserAsync("ana@autossur.com");
        user.BeginTwoFactorSetup("protected-secret");
        user.ConfirmTwoFactor(DateTime.UtcNow, ["hash"], 1);
        await _context.SaveChangesAsync();
        _verifier.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleIdentity("google-sub", "ana@autossur.com", EmailVerified: true));
        var challenges = new Mock<ITwoFactorChallengeTokens>();
        challenges.Setup(c => c.Create(It.IsAny<Guid>())).Returns("challenge");

        Result<LoginResult> result = await Handler(challenges.Object).Handle(new GoogleLoginCommand("id-token"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Token.Should().BeNull();
        result.Value.TwoFactorToken.Should().Be("challenge");
    }
}
