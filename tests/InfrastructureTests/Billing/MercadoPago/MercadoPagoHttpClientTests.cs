using FluentAssertions;
using Infrastructure.Billing.MercadoPago;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Net;
using System.Text;
using Xunit;

namespace InfrastructureTests.Billing.MercadoPago;

/// <summary>saas-v2 F2.2/F2.9: wire behaviour of the real client against a stubbed HTTP handler.</summary>
public class MercadoPagoHttpClientTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? Body, string? IdempotencyKey, string? Auth)> Calls { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            request.Headers.TryGetValues("X-Idempotency-Key", out var key);
            Calls.Add((request.Method, request.RequestUri!.PathAndQuery, body, key?.FirstOrDefault(), request.Headers.Authorization?.ToString()));
            return respond(request, Calls.Count);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static (MercadoPagoHttpClient Client, StubHandler Handler) Build(Func<HttpRequestMessage, int, HttpResponseMessage> respond, int retries = 2)
    {
        var options = new MercadoPagoOptions { AccessToken = "APP_USR-secret", WebhookSecret = "s", MaxRetries = retries };
        var handler = new StubHandler(respond);
        var http = new HttpClient(handler);
        MercadoPagoHttpClient.Configure(http, options);
        return (new MercadoPagoHttpClient(http, Options.Create(options), NullLogger<MercadoPagoHttpClient>.Instance), handler);
    }

    private const string PreapprovalJson = """
        {"id":"abc123","status":"authorized","payer_id":777,"payer_email":"d@example.com","external_reference":"ref",
         "reason":"CarStore","next_payment_date":"2026-12-20T10:00:00.000-03:00","date_created":"2026-11-20T10:00:00.000-03:00",
         "last_modified":"2026-11-20T11:00:00.000-03:00","init_point":"https://mp/init",
         "auto_recurring":{"frequency":1,"frequency_type":"months","transaction_amount":49900.5,"currency_id":"ARS"}}
        """;

    [Fact]
    public async Task Get_SendsBearerAuth_AndMapsTheLooselyTypedPayload()
    {
        var (client, handler) = Build((_, _) => Json(HttpStatusCode.OK, PreapprovalJson));

        var pre = await client.GetPreapprovalAsync("abc123");

        pre!.Id.Should().Be("abc123");
        pre.PayerId.Should().Be("777"); // numeric in the API, string in our model
        pre.Amount.Should().Be(49900.5m);
        pre.NextPaymentDate!.Value.Kind.Should().Be(DateTimeKind.Utc);
        pre.NextPaymentDate.Value.Should().Be(new DateTime(2026, 12, 20, 13, 0, 0, DateTimeKind.Utc));
        handler.Calls.Single().Auth.Should().Be("Bearer APP_USR-secret");
        handler.Calls.Single().Path.Should().Be("/preapproval/abc123");
    }

    [Fact]
    public async Task NotFound_OnARead_IsNull_NotAnException()
    {
        var (client, _) = Build((_, _) => Json(HttpStatusCode.NotFound, "{}"));
        (await client.GetPreapprovalAsync("nope")).Should().BeNull();
    }

    [Fact]
    public async Task TransientFailures_AreRetried_ThenSucceed()
    {
        var (client, handler) = Build((_, n) => n < 3 ? Json(HttpStatusCode.ServiceUnavailable, "{}") : Json(HttpStatusCode.OK, PreapprovalJson));

        (await client.GetPreapprovalAsync("abc123"))!.Id.Should().Be("abc123");
        handler.Calls.Should().HaveCount(3);
    }

    [Fact]
    public async Task PersistentFailure_StopsAfterTheRetryBudget_AndIsTransient()
    {
        var (client, handler) = Build((_, _) => Json(HttpStatusCode.BadGateway, "{}"), retries: 1);

        var ex = (await ((Func<Task>)(() => client.GetPreapprovalAsync("abc123"))).Should().ThrowAsync<MercadoPagoApiException>()).Which;

        ex.StatusCode.Should().Be(502);
        ex.IsTransient.Should().BeTrue();
        handler.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task ClientErrors_AreNotRetried()
    {
        var (client, handler) = Build((_, _) => Json(HttpStatusCode.BadRequest, """{"message":"invalid"}"""));

        var ex = (await ((Func<Task>)(() => client.GetPreapprovalAsync("x"))).Should().ThrowAsync<MercadoPagoApiException>()).Which;

        ex.StatusCode.Should().Be(400);
        ex.IsTransient.Should().BeFalse();
        ex.Message.Should().NotContain("invalid"); // provider bodies are never echoed
        handler.Calls.Should().HaveCount(1);
    }

    [Fact]
    public async Task Create_SendsTheIdempotencyKey_AndTheSameKeyOnRetry()
    {
        var (client, handler) = Build((_, n) => n == 1 ? Json(HttpStatusCode.InternalServerError, "{}") : Json(HttpStatusCode.Created, PreapprovalJson));

        var created = await client.CreatePreapprovalAsync(new MpCreatePreapproval(
            "CarStore", "ref", "d@example.com", 49900m, "ARS", 1, "months", 14, "https://app/back", "https://api/hook"), "key-1");

        created.InitPoint.Should().Be("https://mp/init");
        handler.Calls.Should().HaveCount(2);
        handler.Calls.Should().OnlyContain(c => c.IdempotencyKey == "key-1");
        handler.Calls[0].Body.Should().Contain("\"free_trial\"").And.Contain("\"notification_url\"").And.Contain("\"currency_id\":\"ARS\"");
    }

    [Fact]
    public async Task MalformedBody_BecomesAnApiException_NotANullReference()
    {
        var (client, _) = Build((_, _) => Json(HttpStatusCode.OK, "<html>oops</html>"));

        var ex = (await ((Func<Task>)(() => client.GetPreapprovalAsync("x"))).Should().ThrowAsync<MercadoPagoApiException>()).Which;
        ex.StatusCode.Should().Be(502);
    }

    [Fact]
    public async Task PayloadWithoutAnId_IsRejected()
    {
        var (client, _) = Build((_, _) => Json(HttpStatusCode.OK, """{"status":"authorized"}"""));

        await ((Func<Task>)(() => client.GetPreapprovalAsync("x"))).Should().ThrowAsync<MercadoPagoApiException>();
    }

    [Fact]
    public async Task Search_PicksTheNewestLiveResult()
    {
        const string json = """
            {"results":[
              {"id":"old","status":"cancelled","last_modified":"2026-10-01T00:00:00Z","date_created":"2026-10-01T00:00:00Z"},
              {"id":"a","status":"authorized","last_modified":"2026-11-01T00:00:00Z","date_created":"2026-11-01T00:00:00Z"},
              {"id":"b","status":"pending","last_modified":"2026-12-01T00:00:00Z","date_created":"2026-12-01T00:00:00Z"}]}
            """;
        var (client, handler) = Build((_, _) => Json(HttpStatusCode.OK, json));

        (await client.FindPreapprovalByExternalReferenceAsync("ref:with spaces"))!.Id.Should().Be("b");
        handler.Calls.Single().Path.Should().Contain("external_reference=ref%3Awith%20spaces");
    }
}
