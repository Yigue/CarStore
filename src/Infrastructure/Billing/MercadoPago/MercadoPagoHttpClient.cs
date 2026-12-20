using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Infrastructure.Billing.MercadoPago;

/// <summary>
/// saas-v2 F2.2: typed <see cref="HttpClient"/> over the Mercado Pago REST API. Bearer auth, a hard timeout,
/// bounded exponential-backoff retries with jitter for transient failures (5xx, 429, network), an
/// <c>X-Idempotency-Key</c> on every write so a retried POST can never create two preapprovals, and a
/// defensive parser: MP payloads are loosely typed, so every field is read through <see cref="JsonNode"/>
/// and a malformed body becomes a <see cref="MercadoPagoApiException"/> instead of a NullReference.
/// </summary>
public sealed class MercadoPagoHttpClient : IMercadoPagoClient
{
    public const string HttpClientName = "MercadoPago";

    private readonly HttpClient _http;
    private readonly MercadoPagoOptions _options;
    private readonly ILogger<MercadoPagoHttpClient> _logger;

    public MercadoPagoHttpClient(HttpClient http, IOptions<MercadoPagoOptions> options, ILogger<MercadoPagoHttpClient> logger)
    {
        _http = http;
        _options = options.Value;
        _logger = logger;
    }

    public static void Configure(HttpClient client, MercadoPagoOptions options)
    {
        client.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
        client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.AccessToken);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public async Task<MpPreapproval?> GetPreapprovalAsync(string id, CancellationToken ct = default)
    {
        var node = await SendAsync(HttpMethod.Get, $"preapproval/{Uri.EscapeDataString(id)}", null, null, allowNotFound: true, ct);
        return node is null ? null : MapPreapproval(node);
    }

    public async Task<MpAuthorizedPayment?> GetAuthorizedPaymentAsync(string id, CancellationToken ct = default)
    {
        var node = await SendAsync(HttpMethod.Get, $"authorized_payments/{Uri.EscapeDataString(id)}", null, null, allowNotFound: true, ct);
        return node is null ? null : MapAuthorizedPayment(node);
    }

    public async Task<MpPayment?> GetPaymentAsync(string id, CancellationToken ct = default)
    {
        var node = await SendAsync(HttpMethod.Get, $"v1/payments/{Uri.EscapeDataString(id)}", null, null, allowNotFound: true, ct);
        return node is null ? null : MapPayment(node);
    }

    public async Task<MpPreapproval> CreatePreapprovalAsync(MpCreatePreapproval request, string idempotencyKey, CancellationToken ct = default)
    {
        var autoRecurring = new JsonObject
        {
            ["frequency"] = request.Frequency,
            ["frequency_type"] = request.FrequencyType,
            ["transaction_amount"] = request.Amount,
            ["currency_id"] = request.CurrencyId
        };
        if (request.FreeTrialDays is > 0)
        {
            autoRecurring["free_trial"] = new JsonObject
            {
                ["frequency"] = request.FreeTrialDays.Value,
                ["frequency_type"] = "days"
            };
        }

        var body = new JsonObject
        {
            ["reason"] = request.Reason,
            ["external_reference"] = request.ExternalReference,
            ["payer_email"] = request.PayerEmail,
            ["back_url"] = request.BackUrl,
            ["status"] = "pending",
            ["auto_recurring"] = autoRecurring
        };
        if (!string.IsNullOrWhiteSpace(request.NotificationUrl))
        {
            body["notification_url"] = request.NotificationUrl;
        }

        var node = await SendAsync(HttpMethod.Post, "preapproval", body, idempotencyKey, allowNotFound: false, ct);
        return MapPreapproval(node!);
    }

    public async Task<MpPreapproval> UpdatePreapprovalAsync(string id, MpUpdatePreapproval request, CancellationToken ct = default)
    {
        var body = new JsonObject();
        if (request.Status is not null)
        {
            body["status"] = request.Status;
        }

        if (request.Amount is not null)
        {
            body["auto_recurring"] = new JsonObject
            {
                ["transaction_amount"] = request.Amount,
                ["currency_id"] = request.CurrencyId ?? _options.CurrencyId
            };
        }

        var node = await SendAsync(HttpMethod.Put, $"preapproval/{Uri.EscapeDataString(id)}", body, null, allowNotFound: false, ct);
        return MapPreapproval(node!);
    }

    public async Task<MpPreapproval?> FindPreapprovalByExternalReferenceAsync(string externalReference, CancellationToken ct = default)
    {
        var node = await SendAsync(HttpMethod.Get,
            $"preapproval/search?external_reference={Uri.EscapeDataString(externalReference)}&limit=10", null, null, allowNotFound: true, ct);
        if (node?["results"] is not JsonArray results)
        {
            return null;
        }

        MpPreapproval? best = null;
        foreach (var item in results)
        {
            if (item is null)
            {
                continue;
            }

            var candidate = MapPreapproval(item);
            if (candidate.Status.Equals("cancelled", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (best is null || candidate.LastModified > best.LastModified)
            {
                best = candidate;
            }
        }

        return best;
    }

    public async Task<MpRefund> RefundPaymentAsync(string paymentId, decimal? amount, string idempotencyKey, CancellationToken ct = default)
    {
        var body = amount is null ? new JsonObject() : new JsonObject { ["amount"] = amount };
        var node = await SendAsync(HttpMethod.Post, $"v1/payments/{Uri.EscapeDataString(paymentId)}/refunds", body, idempotencyKey, allowNotFound: false, ct);
        return new MpRefund(
            Str(node!, "id") ?? string.Empty,
            paymentId,
            Dec(node!, "amount") ?? amount ?? 0m,
            Str(node!, "status") ?? "approved");
    }

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonNode? body, string? idempotencyKey, bool allowNotFound, CancellationToken ct)
    {
        var attempt = 0;
        while (true)
        {
            attempt++;
            try
            {
                using var request = new HttpRequestMessage(method, path);
                if (body is not null)
                {
                    request.Content = JsonContent.Create(body);
                }

                if (idempotencyKey is not null)
                {
                    request.Headers.TryAddWithoutValidation("X-Idempotency-Key", idempotencyKey);
                }

                using var response = await _http.SendAsync(request, ct);
                if (response.StatusCode == HttpStatusCode.NotFound && allowNotFound)
                {
                    return null;
                }

                if (response.IsSuccessStatusCode)
                {
                    var text = await response.Content.ReadAsStringAsync(ct);
                    return string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text);
                }

                var error = new MercadoPagoApiException((int)response.StatusCode,
                    $"Mercado Pago {method} {path} failed with HTTP {(int)response.StatusCode}.");
                if (!error.IsTransient || attempt > _options.MaxRetries)
                {
                    throw error;
                }

                _logger.LogWarning("Mercado Pago {Method} {Path} returned {Status}; retry {Attempt}/{Max}.",
                    method, path, (int)response.StatusCode, attempt, _options.MaxRetries);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                if (attempt > _options.MaxRetries)
                {
                    throw new MercadoPagoApiException(0, $"Mercado Pago {method} {path} unreachable: {ex.GetType().Name}.", ex);
                }

                _logger.LogWarning(ex, "Mercado Pago {Method} {Path} network failure; retry {Attempt}/{Max}.", method, path, attempt, _options.MaxRetries);
            }
            catch (JsonException ex)
            {
                throw new MercadoPagoApiException(502, $"Mercado Pago {method} {path} returned a malformed body.", ex);
            }

            var delayMs = (int)(200 * Math.Pow(2, attempt - 1)) + Random.Shared.Next(0, 100);
            await Task.Delay(delayMs, ct);
        }
    }

    // ---------------------------------------------------------------- mapping

    internal static MpPreapproval MapPreapproval(JsonNode n)
    {
        var rec = n["auto_recurring"];
        return new MpPreapproval(
            Id: Str(n, "id") ?? throw Malformed("preapproval.id"),
            Status: Str(n, "status") ?? "pending",
            PayerId: Str(n, "payer_id"),
            PayerEmail: Str(n, "payer_email"),
            ExternalReference: Str(n, "external_reference"),
            Reason: Str(n, "reason"),
            Amount: rec is null ? 0m : Dec(rec, "transaction_amount") ?? 0m,
            CurrencyId: (rec is null ? null : Str(rec, "currency_id")) ?? "ARS",
            Frequency: rec is null ? 1 : (int?)Dec(rec, "frequency") ?? 1,
            FrequencyType: (rec is null ? null : Str(rec, "frequency_type")) ?? "months",
            NextPaymentDate: Date(n, "next_payment_date"),
            StartDate: rec is null ? null : Date(rec, "start_date"),
            FreeTrialEnd: null,
            DateCreated: Date(n, "date_created") ?? DateTime.UtcNow,
            LastModified: Date(n, "last_modified") ?? Date(n, "date_created") ?? DateTime.UtcNow,
            InitPoint: Str(n, "init_point"));
    }

    internal static MpAuthorizedPayment MapAuthorizedPayment(JsonNode n)
    {
        var payment = n["payment"];
        return new MpAuthorizedPayment(
            Id: Str(n, "id") ?? throw Malformed("authorized_payment.id"),
            PreapprovalId: Str(n, "preapproval_id") ?? throw Malformed("authorized_payment.preapproval_id"),
            Status: Str(n, "status") ?? "scheduled",
            PaymentStatus: payment is null ? null : Str(payment, "status"),
            PaymentId: payment is null ? null : Str(payment, "id"),
            Amount: Dec(n, "transaction_amount") ?? 0m,
            CurrencyId: Str(n, "currency_id") ?? "ARS",
            RetryAttempt: (int?)Dec(n, "retry_attempt") ?? 0,
            DateCreated: Date(n, "date_created") ?? DateTime.UtcNow,
            LastModified: Date(n, "last_modified") ?? Date(n, "date_created") ?? DateTime.UtcNow);
    }

    internal static MpPayment MapPayment(JsonNode n)
    {
        return new MpPayment(
            Id: Str(n, "id") ?? throw Malformed("payment.id"),
            Status: Str(n, "status") ?? "pending",
            StatusDetail: Str(n, "status_detail"),
            Amount: Dec(n, "transaction_amount") ?? 0m,
            AmountRefunded: Dec(n, "transaction_amount_refunded") ?? 0m,
            CurrencyId: Str(n, "currency_id") ?? "ARS",
            PayerId: n["payer"] is { } payer ? Str(payer, "id") : null,
            PreapprovalId: Str(n, "preapproval_id") ?? (n["metadata"] is { } md ? Str(md, "preapproval_id") : null),
            ExternalReference: Str(n, "external_reference"),
            DateLastUpdated: Date(n, "date_last_updated") ?? Date(n, "date_created") ?? DateTime.UtcNow);
    }

    private static MercadoPagoApiException Malformed(string field) => new(502, $"Mercado Pago payload is missing {field}.");

    private static string? Str(JsonNode n, string key)
    {
        var v = n[key];
        if (v is null)
        {
            return null;
        }

        return v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : v.ToJsonString().Trim('"');
    }

    private static decimal? Dec(JsonNode n, string key)
    {
        var v = n[key];
        if (v is not JsonValue jv)
        {
            return null;
        }

        if (jv.TryGetValue<decimal>(out var d))
        {
            return d;
        }

        if (jv.TryGetValue<double>(out var dd))
        {
            return (decimal)dd;
        }

        return jv.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    private static DateTime? Date(JsonNode n, string key)
    {
        var v = n[key];
        return v is JsonValue jv && jv.TryGetValue<string>(out var s)
            && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto)
            ? dto.UtcDateTime
            : null;
    }
}
