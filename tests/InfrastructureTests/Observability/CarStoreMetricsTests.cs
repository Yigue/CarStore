using System.Diagnostics.Metrics;
using FluentAssertions;
using Infrastructure.Observability;
using Xunit;

namespace InfrastructureTests.Observability;

/// <summary>saas-v2 F7.6: the outbox and webhook instruments are published under the meter the OpenTelemetry pipeline listens to.</summary>
public class CarStoreMetricsTests
{
    [Theory]
    [InlineData(WebhookDeliveryResultKind.Delivered, "delivered")]
    [InlineData(WebhookDeliveryResultKind.Retry, "retry")]
    [InlineData(WebhookDeliveryResultKind.DeadLettered, "dead_lettered")]
    public void ResultFor_MapsEachOutcomeToAStableLabel(WebhookDeliveryResultKind kind, string expected)
    {
        CarStoreMetrics.ResultFor(kind).Should().Be(expected);
    }

    [Fact]
    public void WebhookOutcomes_ArePublishedWithTheirResultTag()
    {
        var seen = new List<string?>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == CarStoreMetrics.MeterName && instrument.Name == "carstore.webhook.deliveries")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "result")
                {
                    seen.Add(tag.Value?.ToString());
                }
            }
        });
        listener.Start();

        CarStoreMetrics.WebhookDeliveries.Add(1, new KeyValuePair<string, object?>("result", "retry"));

        seen.Should().ContainSingle().Which.Should().Be("retry");
    }
}
