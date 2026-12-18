using Application.Abstractions.Authentication;
using Application.Abstractions.Tenancy;
using Application.Support.SupportAccess;
using Application.Support.SupportAccess.Platform;
using Domain.Platform;
using Domain.Users;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using DealerSettingsEntity = Domain.DealerSettings.DealerSettings;

namespace Application.UnitTests.Support;

/// <summary>
/// F6.2: dealer-granted, time-limited, read-only support access. The dealer grants and revokes it from
/// Configuración; a super-admin opening the dealer sees it, and every step lands in the audit trail.
/// </summary>
public class SupportAccessTests
{
    private static readonly Guid DealerId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid AdminUserId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid SuperAdminId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static TestApplicationDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<TestApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options, DealerId);

    private static Mock<ICurrentTenantService> Tenant()
    {
        var tenant = new Mock<ICurrentTenantService>();
        tenant.SetupGet(t => t.HasTenant).Returns(true);
        tenant.SetupGet(t => t.DealerId).Returns(DealerId);
        return tenant;
    }

    private static Mock<IUserContext> User(Guid userId)
    {
        var user = new Mock<IUserContext>();
        user.SetupGet(u => u.UserId).Returns(userId);
        return user;
    }

    private static GrantSupportAccessCommandHandler GrantHandler(TestApplicationDbContext context, FakeDateTimeProvider clock) =>
        new(context, Tenant().Object, User(AdminUserId).Object, clock);

    [Fact]
    public async Task Grant_CreatesA24HourReadOnlyGrant_AndAuditsIt()
    {
        using var context = CreateContext();
        var clock = new FakeDateTimeProvider { UtcNow = new DateTime(2026, 12, 1, 10, 0, 0) };

        var result = await GrantHandler(context, clock).Handle(
            new GrantSupportAccessCommand(24, "Revisar la configuración del landing"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.DurationHours.Should().Be(24);
        result.Value.ExpiresAtUtc.Should().Be(clock.UtcNow.AddHours(24));
        result.Value.IsActive.Should().BeTrue();

        var persisted = await context.SupportAccessGrants.AsNoTracking().SingleAsync();
        persisted.DealerId.Should().Be(DealerId);
        persisted.GrantedByUserId.Should().Be(AdminUserId);
        context.DealerAuditLogs.Count().Should().Be(1);
    }

    [Fact]
    public async Task Grant_Fails_WhenAnotherGrantIsStillActive()
    {
        using var context = CreateContext();
        var clock = new FakeDateTimeProvider { UtcNow = new DateTime(2026, 12, 1, 10, 0, 0) };
        var handler = GrantHandler(context, clock);
        await handler.Handle(new GrantSupportAccessCommand(24, "primero"), CancellationToken.None);

        var second = await handler.Handle(new GrantSupportAccessCommand(24, "segundo"), CancellationToken.None);

        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("SupportAccess.AlreadyActive");
        (await context.SupportAccessGrants.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Grant_AllowsANewOne_AfterThePreviousExpired()
    {
        using var context = CreateContext();
        var clock = new FakeDateTimeProvider { UtcNow = new DateTime(2026, 12, 1, 10, 0, 0) };
        var handler = GrantHandler(context, clock);
        await handler.Handle(new GrantSupportAccessCommand(1, "primero"), CancellationToken.None);

        clock.UtcNow = clock.UtcNow.AddHours(2);
        var second = await handler.Handle(new GrantSupportAccessCommand(24, "segundo"), CancellationToken.None);

        second.IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(73)]
    public async Task Grant_Fails_WhenDurationIsOutsideOneToSeventyTwoHours(int hours)
    {
        using var context = CreateContext();
        var clock = new FakeDateTimeProvider();

        var result = await GrantHandler(context, clock).Handle(
            new GrantSupportAccessCommand(hours, "motivo"),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        (await context.SupportAccessGrants.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Revoke_EndsTheGrant_AndAuditsIt()
    {
        using var context = CreateContext();
        var clock = new FakeDateTimeProvider { UtcNow = new DateTime(2026, 12, 1, 10, 0, 0) };
        var grant = (await GrantHandler(context, clock).Handle(
            new GrantSupportAccessCommand(24, "motivo"), CancellationToken.None)).Value;

        var revoke = new RevokeSupportAccessCommandHandler(context, Tenant().Object, User(AdminUserId).Object, clock);
        var result = await revoke.Handle(new RevokeSupportAccessCommand(grant.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var persisted = await context.SupportAccessGrants.AsNoTracking().SingleAsync();
        persisted.RevokedAtUtc.Should().NotBeNull();
        persisted.IsActive(clock.UtcNow).Should().BeFalse();
        context.DealerAuditLogs.Count().Should().Be(2);
    }

    [Fact]
    public async Task Revoke_IsIdempotent_AndUnknownGrantIsNotFound()
    {
        using var context = CreateContext();
        var clock = new FakeDateTimeProvider { UtcNow = new DateTime(2026, 12, 1, 10, 0, 0) };
        var grant = (await GrantHandler(context, clock).Handle(
            new GrantSupportAccessCommand(24, "motivo"), CancellationToken.None)).Value;
        var revoke = new RevokeSupportAccessCommandHandler(context, Tenant().Object, User(AdminUserId).Object, clock);

        (await revoke.Handle(new RevokeSupportAccessCommand(grant.Id), CancellationToken.None)).IsSuccess.Should().BeTrue();
        (await revoke.Handle(new RevokeSupportAccessCommand(grant.Id), CancellationToken.None)).IsSuccess.Should().BeTrue();

        var missing = await revoke.Handle(new RevokeSupportAccessCommand(Guid.NewGuid()), CancellationToken.None);
        missing.IsFailure.Should().BeTrue();
        missing.Error.Code.Should().Be("SupportAccess.NotFound");
    }

    [Fact]
    public async Task SuperAdminView_ReturnsTheLiveGrant_AndRecordsOneAuditEntryPerAdmin()
    {
        using var context = CreateContext();
        context.DealerSettings.Add(new DealerSettingsEntity(DealerId, "Concesionaria Sur", "dealer@test.com"));
        var clock = new FakeDateTimeProvider { UtcNow = new DateTime(2026, 12, 1, 10, 0, 0) };
        await GrantHandler(context, clock).Handle(new GrantSupportAccessCommand(24, "revisar"), CancellationToken.None);
        await context.SaveChangesAsync();

        var view = new ViewSupportAccessCommandHandler(context, User(SuperAdminId).Object, clock);
        var first = await view.Handle(new ViewSupportAccessCommand(DealerId), CancellationToken.None);
        var second = await view.Handle(new ViewSupportAccessCommand(DealerId), CancellationToken.None);

        first.Value.Should().NotBeNull();
        first.Value!.Reason.Should().Be("revisar");
        second.Value.Should().NotBeNull();
        var audit = await context.PlatformAuditLogs
            .Where(l => l.Action == PlatformAuditAction.SupportAccessViewed)
            .ToListAsync();
        audit.Should().HaveCount(1);
    }

    [Fact]
    public async Task SuperAdminView_ReturnsNull_WhenNoLiveGrantExists()
    {
        using var context = CreateContext();
        var clock = new FakeDateTimeProvider { UtcNow = new DateTime(2026, 12, 1, 10, 0, 0) };

        var view = new ViewSupportAccessCommandHandler(context, User(SuperAdminId).Object, clock);
        var result = await view.Handle(new ViewSupportAccessCommand(DealerId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeNull();
    }
}
