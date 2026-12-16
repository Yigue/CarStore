using Application.Abstractions.Authentication;
using Application.Abstractions.Tenancy;
using Application.Users.ChangePassword;
using Application.Users.Sessions;
using Domain.Users;
using Infrastructure.Database;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using SharedKernel;

namespace AuthenticationTests;

/// <summary>saas-v2 F5.4: session bookkeeping that does not need HTTP.</summary>
public class UserSessionTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    private static ApplicationDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            Mock.Of<IPublisher>(), Mock.Of<ICurrentTenantService>());

    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0 Safari/537.36", "Chrome en Windows")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0) AppleWebKit/537.36 Chrome/120.0 Safari/537.36 Edg/120.0", "Edge en Windows")]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) Version/17.0 Mobile Safari/604.1", "Safari en iOS")]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 14.0; rv:121.0) Gecko Firefox/121.0", "Firefox en macOS")]
    [InlineData("Mozilla/5.0 (Linux; Android 14) Chrome/120.0 Mobile Safari/537.36", "Chrome en Android")]
    [InlineData(null, "Dispositivo desconocido")]
    public void DeviceLabels_DescribeCommonBrowsers(string? userAgent, string expected)
    {
        DeviceLabels.Describe(userAgent).Should().Be(expected);
    }

    [Fact]
    public void Fingerprint_IsStablePerUserAgent()
    {
        DeviceLabels.Fingerprint("ua").Should().Be(DeviceLabels.Fingerprint(" ua ")).And.HaveLength(64);
        DeviceLabels.Fingerprint("ua").Should().NotBe(DeviceLabels.Fingerprint("other"));
    }

    [Fact]
    public async Task ChangingPassword_ClosesEveryOtherSession_ButKeepsTheCurrentOne()
    {
        await using ApplicationDbContext context = CreateContext();
        User user = User.CreateSuperAdmin("owner@carstore.com", "Ana", "Owner", "hash");
        context.Users.Add(user);
        UserSession current = UserSession.Start(user, "ua-1", "1.1.1.1", "f1", Now, TimeSpan.FromHours(1));
        UserSession stolen = UserSession.Start(user, "ua-2", "2.2.2.2", "f2", Now, TimeSpan.FromHours(1));
        context.UserSessions.AddRange(current, stolen);
        await context.SaveChangesAsync();

        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.Verify("old", "hash")).Returns(true);
        hasher.Setup(h => h.Hash(It.IsAny<string>())).Returns("newhash");
        var userContext = Mock.Of<IUserContext>(u => u.UserId == user.Id && u.SessionId == current.Id);
        var sessions = new Mock<IUserSessionService>();

        var handler = new ChangePasswordCommandHandler(
            context, userContext, hasher.Object, null, Mock.Of<IDateTimeProvider>(c => c.UtcNow == Now), sessions.Object);
        (await handler.Handle(new ChangePasswordCommand("old", "NewPassw0rd!"), CancellationToken.None)).IsSuccess.Should().BeTrue();

        stolen.RevokedAtUtc.Should().Be(Now);
        current.RevokedAtUtc.Should().BeNull();
        sessions.Verify(s => s.Evict(stolen.Id), Times.Once);
    }

    [Fact]
    public void Session_ExpiresAndRevocationIsSticky()
    {
        User user = User.CreateSuperAdmin("x@carstore.com", "X", "Y", "hash");
        UserSession session = UserSession.Start(user, new string('a', 900), null, "f", Now, TimeSpan.FromMinutes(30));

        session.UserAgent.Should().HaveLength(UserSession.UserAgentMaxLength);
        session.IsActive(Now.AddMinutes(29)).Should().BeTrue();
        session.IsActive(Now.AddMinutes(31)).Should().BeFalse();

        session.Revoke(Now);
        session.Revoke(Now.AddHours(1));
        session.RevokedAtUtc.Should().Be(Now);
        session.IsActive(Now).Should().BeFalse();
    }
}
