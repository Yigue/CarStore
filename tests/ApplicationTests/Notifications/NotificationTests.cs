using Application.Abstractions.Authentication;
using Application.Abstractions.Billing;
using Application.Abstractions.Tenancy;
using Application.Notifications;
using Domain.Billing;
using Domain.Leads;
using Domain.Leads.Events;
using Domain.Notifications;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using SharedKernel;

namespace Application.UnitTests.Notifications;

public class NotificationTests
{
    private static readonly Guid DealerId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly DateTime Now = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

    private static TestApplicationDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<TestApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, DealerId);

    private static ICurrentTenantService Tenant()
    {
        var tenant = new Mock<ICurrentTenantService>();
        tenant.SetupGet(t => t.HasTenant).Returns(true);
        tenant.SetupGet(t => t.DealerId).Returns(DealerId);
        return tenant.Object;
    }

    private static IUserContext User(Guid id, bool admin)
    {
        var user = new Mock<IUserContext>();
        user.SetupGet(u => u.UserId).Returns(id);
        user.SetupGet(u => u.IsAdmin).Returns(admin);
        return user.Object;
    }

    private static IDateTimeProvider Clock() => new FakeDateTimeProvider { UtcNow = Now };

    private static async Task SeedAsync(TestApplicationDbContext context, Guid agent)
    {
        context.Notifications.AddRange(
            Notification.Create(DealerId, "lead.new", "Nuevo lead", null, "/dashboard/leads", NotificationAudience.Everyone, null, "a", Now.AddMinutes(-3)),
            Notification.Create(DealerId, "billing.payment_failed", "Pago fallido", null, null, NotificationAudience.Admins, null, "b", Now.AddMinutes(-2)),
            Notification.Create(DealerId, "lead.assigned", "Te asignaron un lead", null, null, NotificationAudience.User, agent, "c", Now.AddMinutes(-1)),
            Notification.Create(DealerId, "lead.assigned", "Para otro", null, null, NotificationAudience.User, Guid.NewGuid(), "d", Now));
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task List_ScopesByAudience_AndCountsUnread()
    {
        using var context = CreateContext();
        Guid agent = Guid.NewGuid();
        await SeedAsync(context, agent);

        var asAgent = await new ListMyNotificationsQueryHandler(context, Tenant(), User(agent, admin: false))
            .Handle(new ListMyNotificationsQuery(), CancellationToken.None);
        asAgent.Value.Items.Select(i => i.Title).Should().Equal("Te asignaron un lead", "Nuevo lead");
        asAgent.Value.UnreadCount.Should().Be(2);

        var asAdmin = await new ListMyNotificationsQueryHandler(context, Tenant(), User(Guid.NewGuid(), admin: true))
            .Handle(new ListMyNotificationsQuery(), CancellationToken.None);
        asAdmin.Value.Items.Select(i => i.Title).Should().Equal("Pago fallido", "Nuevo lead");
    }

    [Fact]
    public async Task MarkRead_IsPerUser_Idempotent_AndRejectsNoticesTheCallerCannotSee()
    {
        using var context = CreateContext();
        Guid agent = Guid.NewGuid();
        await SeedAsync(context, agent);
        Guid adminOnly = context.Notifications.Single(n => n.DedupeKey == "b").Id;
        Guid everyone = context.Notifications.Single(n => n.DedupeKey == "a").Id;

        var handler = new MarkNotificationReadCommandHandler(context, Tenant(), User(agent, admin: false), Clock());
        (await handler.Handle(new MarkNotificationReadCommand(everyone), CancellationToken.None)).IsSuccess.Should().BeTrue();
        (await handler.Handle(new MarkNotificationReadCommand(everyone), CancellationToken.None)).IsSuccess.Should().BeTrue();
        (await handler.Handle(new MarkNotificationReadCommand(adminOnly), CancellationToken.None)).Error.Type.Should().Be(ErrorType.NotFound);
        context.NotificationReads.Count().Should().Be(1);

        var after = await new ListMyNotificationsQueryHandler(context, Tenant(), User(agent, admin: false))
            .Handle(new ListMyNotificationsQuery(), CancellationToken.None);
        after.Value.UnreadCount.Should().Be(1);
        // Another user still sees it unread.
        var other = await new ListMyNotificationsQueryHandler(context, Tenant(), User(Guid.NewGuid(), admin: false))
            .Handle(new ListMyNotificationsQuery(), CancellationToken.None);
        other.Value.UnreadCount.Should().Be(1);
    }

    [Fact]
    public async Task MarkAllRead_MarksOnlyWhatTheCallerSees()
    {
        using var context = CreateContext();
        Guid agent = Guid.NewGuid();
        await SeedAsync(context, agent);

        var result = await new MarkAllNotificationsReadCommandHandler(context, Tenant(), User(agent, admin: false), Clock())
            .Handle(new MarkAllNotificationsReadCommand(), CancellationToken.None);

        result.Value.Should().Be(2);
        var list = await new ListMyNotificationsQueryHandler(context, Tenant(), User(agent, admin: false))
            .Handle(new ListMyNotificationsQuery(), CancellationToken.None);
        list.Value.UnreadCount.Should().Be(0);
    }

    [Fact]
    public async Task NewLead_PublishesOnce_EvenWhenTheEventIsRedelivered()
    {
        using var context = CreateContext();
        var lead = Lead.Create(DealerId, "Ana Pérez", "ana@x.com", "1", LeadSource.Web, Now);
        context.Leads.Add(lead);
        await context.SaveChangesAsync();
        var handler = new LeadNotificationHandler(context, new NotificationPublisher(context), Clock());

        await handler.Handle(new LeadCreatedDomainEvent(lead.Id, null), CancellationToken.None);
        await handler.Handle(new LeadCreatedDomainEvent(lead.Id, null), CancellationToken.None);

        var stored = context.Notifications.Single();
        stored.Kind.Should().Be(NotificationKinds.NewLead);
        stored.Body.Should().Contain("Ana Pérez");
        stored.Audience.Should().Be(NotificationAudience.Everyone);
    }

    [Fact]
    public async Task AssignedLead_TargetsTheAgent()
    {
        using var context = CreateContext();
        var lead = Lead.Create(DealerId, "Beto", "b@x.com", "1", LeadSource.Web, Now);
        context.Leads.Add(lead);
        await context.SaveChangesAsync();
        Guid agent = Guid.NewGuid();

        await new LeadNotificationHandler(context, new NotificationPublisher(context), Clock())
            .Handle(new LeadAssignedDomainEvent(lead.Id, agent), CancellationToken.None);

        var stored = context.Notifications.Single();
        stored.Audience.Should().Be(NotificationAudience.User);
        stored.TargetUserId.Should().Be(agent);
    }

    [Fact]
    public async Task PaymentFailed_NotifiesAdminsOfTheCustomersDealer_OncePerProviderEvent()
    {
        using var context = CreateContext();
        var subscription = DealerSubscription.Create(DealerId, "cus_123", null, "plan_1", Now.AddDays(14));
        context.DealerSubscriptions.Add(subscription);
        await context.SaveChangesAsync();
        var handler = new BillingNotificationHandler(context, new NotificationPublisher(context), Clock());
        var failed = new PaymentFailed("evt_1", Now, "cus_123", null, 1);

        // The billing job commits after each applied event; the handler itself never saves.
        await handler.Handle(failed, CancellationToken.None);
        await context.SaveChangesAsync();
        await handler.Handle(failed, CancellationToken.None);
        await context.SaveChangesAsync();
        await handler.Handle(new PaymentFailed("evt_x", Now, "cus_unknown", null, 1), CancellationToken.None);
        await context.SaveChangesAsync();

        var stored = context.Notifications.Single();
        stored.Audience.Should().Be(NotificationAudience.Admins);
        stored.DealerId.Should().Be(DealerId);
    }
}
