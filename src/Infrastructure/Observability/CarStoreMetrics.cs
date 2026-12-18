using System.Diagnostics.Metrics;

namespace Infrastructure.Observability;

/// <summary>
/// saas-v2 F7.6: our own instruments for the two background pipelines that move money-adjacent
/// state: the transactional outbox and outgoing webhooks. Exported through the OpenTelemetry
/// pipeline already configured in <c>DependencyInjection.ConfigureOpenTelemetry</c>.
/// </summary>
public static class CarStoreMetrics
{
    public const string MeterName = "CarStore";

    private static readonly Meter Meter = new(MeterName, "1.0.0");

    /// <summary>Outbox messages handled, by <c>result</c>: <c>processed</c>, <c>skipped</c> (unknown or undeserializable), <c>failed</c> (claim undone, retried later).</summary>
    public static readonly Counter<long> OutboxMessages =
        Meter.CreateCounter<long>("carstore.outbox.messages", description: "Outbox messages handled per result.");

    public static readonly Histogram<int> OutboxBatchSize =
        Meter.CreateHistogram<int>("carstore.outbox.batch.size", description: "Messages claimed per outbox batch.");

    public static readonly Histogram<double> OutboxBatchDuration =
        Meter.CreateHistogram<double>("carstore.outbox.batch.duration", unit: "s", description: "Time to process one outbox batch.");

    /// <summary>Webhook deliveries after one attempt, by <c>result</c>: <c>delivered</c>, <c>retry</c> (scheduled again), <c>dead_lettered</c>.</summary>
    public static readonly Counter<long> WebhookDeliveries =
        Meter.CreateCounter<long>("carstore.webhook.deliveries", description: "Webhook deliveries per outcome of an attempt.");

    public static readonly Histogram<int> WebhookBatchSize =
        Meter.CreateHistogram<int>("carstore.webhook.batch.size", description: "Due deliveries per dispatch batch.");

    public static readonly Histogram<double> WebhookBatchDuration =
        Meter.CreateHistogram<double>("carstore.webhook.batch.duration", unit: "s", description: "Time to dispatch one webhook batch.");

    public static string ResultFor(WebhookDeliveryResultKind kind) => kind switch
    {
        WebhookDeliveryResultKind.Delivered => "delivered",
        WebhookDeliveryResultKind.Retry => "retry",
        _ => "dead_lettered",
    };
}

/// <summary>Outcome of one webhook attempt, as the metric sees it (kept free of the Domain enum on purpose).</summary>
public enum WebhookDeliveryResultKind
{
    Delivered,
    Retry,
    DeadLettered,
}
