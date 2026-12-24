using Application.Integrations.Connections;
using MediatR;
using Microsoft.Extensions.Configuration;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Integrations;

/// <summary>saas-v2 F3.2–F3.5: body of the SDK-driven connect (WhatsApp Embedded Signup, Meta Lead Ads).</summary>
public sealed record ConnectIntegrationRequest(string Code, string? PhoneNumberId, string? WabaId, string? PageId);

/// <summary>
/// Configuración → Integraciones. Authenticated routes are dealer-scoped; the OAuth callback is anonymous because the
/// provider's redirect carries no session — its dealer comes only from the signed <c>state</c>.
/// </summary>
internal sealed class IntegrationConnections : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("integrations", async (ISender sender, CancellationToken ct) =>
        {
            Result<IReadOnlyList<IntegrationStatusDto>> result = await sender.Send(new ListIntegrationsQuery(), ct);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .RequireAuthorization("CanManageSettings")
        .WithTags("Integrations")
        .WithName("ListIntegrations")
        .Produces<IReadOnlyList<IntegrationStatusDto>>(StatusCodes.Status200OK);

        app.MapGet("integrations/{provider}/connect", async (string provider, HttpContext http, ISender sender, CancellationToken ct) =>
        {
            Result<IntegrationConnectStart> result = await sender.Send(new StartIntegrationConnectQuery(provider), ct);
            if (result.IsFailure)
            {
                return CustomResults.Problem(result);
            }

            // Auditoría S3: el nonce queda en una cookie httpOnly del navegador que inicia la conexión.
            http.Response.Cookies.Append(IntegrationBrowserBinding.CookieName, result.Value.BrowserNonce, BindingCookie(http, DateTimeOffset.UtcNow.AddMinutes(10)));
            return Results.Ok(new { authorizationUrl = result.Value.AuthorizationUrl });
        })
        .RequireAuthorization("CanManageSettings")
        .WithTags("Integrations")
        .WithName("StartIntegrationConnect")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest);

        app.MapGet("integrations/{provider}/callback", async (
            string provider, string? code, string? state, string? error, HttpContext http, ISender sender, IConfiguration configuration, CancellationToken ct) =>
        {
            http.Request.Cookies.TryGetValue(IntegrationBrowserBinding.CookieName, out string? browserNonce);
            Result result = await sender.Send(new CompleteIntegrationCallbackCommand(
                Provider: provider, Code: code, State: state, ProviderError: error, BrowserNonce: browserNonce), ct);
            // El nonce es de un solo uso: se borra en cualquier resultado.
            http.Response.Cookies.Delete(IntegrationBrowserBinding.CookieName, BindingCookie(http, null));
            string baseUrl = (configuration["Frontend:BaseUrl"] ?? "http://localhost:3000").TrimEnd('/');
            string outcome = result.IsSuccess ? "connected" : "error";
            return Results.Redirect($"{baseUrl}/dashboard/configuracion?tab=dealer&integration={Uri.EscapeDataString(provider)}&status={outcome}");
        })
        .AllowAnonymous()
        .WithTags("Integrations")
        .WithName("IntegrationOAuthCallback")
        .ExcludeFromDescription();

        app.MapPost("integrations/{provider}/connect", async (
            string provider, ConnectIntegrationRequest body, ISender sender, CancellationToken ct) =>
        {
            Result result = await sender.Send(new CompleteIntegrationConnectCommand(provider,
                new IntegrationConnectRequest(body.Code, body.PhoneNumberId, body.WabaId, body.PageId)), ct);
            return result.IsSuccess ? Results.NoContent() : CustomResults.Problem(result);
        })
        .RequireAuthorization("CanManageSettings")
        .WithTags("Integrations")
        .WithName("CompleteIntegrationConnect")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest);

        app.MapDelete("integrations/{provider}", async (string provider, ISender sender, CancellationToken ct) =>
        {
            Result result = await sender.Send(new DisconnectIntegrationCommand(provider), ct);
            return result.IsSuccess ? Results.NoContent() : CustomResults.Problem(result);
        })
        .RequireAuthorization("CanManageSettings")
        .WithTags("Integrations")
        .WithName("DisconnectIntegration")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>httpOnly + SameSite=Lax: el navegador envía la cookie en la navegación de vuelta desde el proveedor.</summary>
    private static CookieOptions BindingCookie(HttpContext http, DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = http.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = "/api/v1/integrations",
        Expires = expires,
    };
}
