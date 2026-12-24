using Application.UnitTests;
using Application.Webhooks.Deliveries;
using Domain.Webhooks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using SharedKernel;
using Xunit;

namespace Application.UnitTests.Webhooks;

/// <summary>Auditoría M4 (F3.7): historial de entregas por suscripción, con el más reciente primero.</summary>
public sealed class ListWebhookDeliveriesQueryHandlerTests
{
    private readonly Guid _dealerId = Guid.NewGuid();

    private static TestApplicationDbContext CreateContext(Guid dealerId) =>
        new(new DbContextOptionsBuilder<TestApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, dealerId);

    [Fact]
    public async Task ReturnsOnlyThisSubscription_NewestFirst()
    {
        await using var db = CreateContext(_dealerId);
        var now = DateTime.UtcNow;
        WebhookSubscription mine = WebhookSubscription.Create(_dealerId, "https://example.com/hook", "secret-1234567890", ["sale.created"], now);
        WebhookSubscription other = WebhookSubscription.Create(_dealerId, "https://example.com/other", "secret-0987654321", ["sale.created"], now);
        db.WebhookSubscriptions.AddRange(mine, other);
        db.WebhookDeliveries.Add(WebhookDelivery.Create(_dealerId, mine.Id, Guid.NewGuid(), "sale.created", "{}", now.AddMinutes(-5)));
        db.WebhookDeliveries.Add(WebhookDelivery.Create(_dealerId, mine.Id, Guid.NewGuid(), "sale.created", "{}", now));
        db.WebhookDeliveries.Add(WebhookDelivery.Create(_dealerId, other.Id, Guid.NewGuid(), "sale.created", "{}", now.AddMinutes(1)));
        await db.SaveChangesAsync();

        var result = await new ListWebhookDeliveriesQueryHandler(db).Handle(new ListWebhookDeliveriesQuery(mine.Id), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().HaveCount(2);
        result.Value[0].CreatedAtUtc.Should().BeAfter(result.Value[1].CreatedAtUtc);
        result.Value.Should().OnlyContain(d => d.Status == "Pending");
    }

    [Fact]
    public async Task UnknownSubscription_IsNotFound()
    {
        await using var db = CreateContext(_dealerId);

        var result = await new ListWebhookDeliveriesQueryHandler(db).Handle(new ListWebhookDeliveriesQuery(Guid.NewGuid()), default);

        result.Error.Code.Should().Be("Webhooks.NotFound");
    }
}
