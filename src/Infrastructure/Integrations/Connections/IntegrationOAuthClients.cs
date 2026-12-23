using System.Text.Json;
using Application.Integrations.Connections;
using Infrastructure.Integrations.MercadoLibre;
using Infrastructure.Integrations.WhatsApp;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Infrastructure.Integrations.Connections;

/// <summary>
/// MercadoLibre authorization-code grant (redirect flow). Stores the refresh token: <see cref="MercadoLibreClient"/>
/// already rotates it on every refresh, so the stored value is the one that client reads.
/// </summary>
public sealed class MercadoLibreOAuthClient(
    IHttpClientFactory httpClientFactory,
    IOptions<MercadoLibreOptions> options) : IIntegrationOAuthClient
{
    public const string HttpClientName = "MercadoLibreOAuth";

    public string Provider => IntegrationProviders.MercadoLibre;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(options.Value.ClientId)
        && !string.IsNullOrWhiteSpace(options.Value.ClientSecret)
        && !string.IsNullOrWhiteSpace(options.Value.RedirectUri);

    public string? BuildAuthorizationUrl(string state) =>
        $"{options.Value.AuthorizationUrl}?response_type=code&client_id={Uri.EscapeDataString(options.Value.ClientId)}"
        + $"&redirect_uri={Uri.EscapeDataString(options.Value.RedirectUri!)}&state={Uri.EscapeDataString(state)}";

    public async Task<Result<IntegrationTokens>> ExchangeAsync(IntegrationConnectRequest request, CancellationToken cancellationToken)
    {
        using HttpClient http = httpClientFactory.CreateClient(HttpClientName);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = options.Value.ClientId,
            ["client_secret"] = options.Value.ClientSecret,
            ["code"] = request.Code,
            ["redirect_uri"] = options.Value.RedirectUri!,
        });

        using HttpResponseMessage response = await http.PostAsync($"{options.Value.ApiBaseUrl}/oauth/token", form, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return Result.Failure<IntegrationTokens>(Error.Failure("Integration.ProviderRejected", "MercadoLibre no aceptó la autorización."));
        }

        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        JsonElement root = doc.RootElement;
        if (!root.TryGetProperty("refresh_token", out JsonElement refresh) || refresh.GetString() is not { Length: > 0 } refreshToken)
        {
            return Result.Failure<IntegrationTokens>(Error.Failure("Integration.ProviderRejected", "MercadoLibre no devolvió un token de renovación."));
        }

        int expiresIn = root.TryGetProperty("expires_in", out JsonElement exp) && exp.TryGetInt32(out int e) ? e : 0;
        string scopes = root.TryGetProperty("scope", out JsonElement sc) ? sc.GetString() ?? string.Empty : string.Empty;
        return Result.Success(new IntegrationTokens(refreshToken, DateTime.UtcNow.AddSeconds(expiresIn), scopes));
    }
}

/// <summary>
/// Meta Graph code exchange for WhatsApp (Embedded Signup: the SDK sends a code plus <c>phone_number_id</c>) and for
/// Meta Lead Ads (login code → the chosen Page's token). Both flows send no redirect URI, as the SDK requires.
/// </summary>
public sealed class MetaGraphOAuthClient(
    string provider,
    IHttpClientFactory httpClientFactory,
    IOptions<MetaOAuthOptions> options) : IIntegrationOAuthClient
{
    public const string HttpClientName = "MetaGraphOAuth";

    public string Provider { get; } = provider;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(options.Value.AppId) && !string.IsNullOrWhiteSpace(options.Value.AppSecret);

    public string? BuildAuthorizationUrl(string state) => null; // SDK-driven: the dealer never leaves the page.

    public async Task<Result<IntegrationTokens>> ExchangeAsync(IntegrationConnectRequest request, CancellationToken cancellationToken)
    {
        MetaOAuthOptions o = options.Value;
        string graph = $"{o.GraphBaseUrl}/{o.GraphVersion}";
        using HttpClient http = httpClientFactory.CreateClient(HttpClientName);

        string? userToken = await ExchangeCodeAsync(http, o, graph, request.Code, cancellationToken);
        if (userToken is null)
        {
            return Result.Failure<IntegrationTokens>(Error.Failure("Integration.ProviderRejected", "Meta no aceptó la autorización."));
        }

        if (Provider == IntegrationProviders.WhatsApp)
        {
            if (string.IsNullOrWhiteSpace(request.PhoneNumberId) || string.IsNullOrWhiteSpace(request.WabaId))
            {
                return Result.Failure<IntegrationTokens>(IntegrationConnectionErrors.MissingParameters);
            }

            // Auditoría S2: el número lo manda el cliente. Solo se acepta si Meta confirma que pertenece al WABA
            // que el usuario autorizó; si no, un concesionario podría reclamar el número de otro.
            if (!await PhoneNumberBelongsToWabaAsync(http, graph, request.WabaId, request.PhoneNumberId, userToken, cancellationToken))
            {
                return Result.Failure<IntegrationTokens>(Error.Failure("Integration.PhoneNumberNotOwned", "Ese número no pertenece a la cuenta de WhatsApp Business autorizada."));
            }

            // saas-v2 F3.3: the WABA must send its webhooks to this app, or inbound messages never arrive.
            if (!await SubscribeAsync(http, $"{graph}/{Uri.EscapeDataString(request.WabaId)}/subscribed_apps", userToken, cancellationToken))
            {
                return Result.Failure<IntegrationTokens>(SubscriptionFailed);
            }

            var credential = new WhatsAppCredential(userToken, request.PhoneNumberId, request.WabaId);
            return Result.Success(new IntegrationTokens(JsonSerializer.Serialize(credential), null, request.PhoneNumberId));
        }

        // Meta Lead Ads: the dealer picks a Page; its token (not the user's) is what the leadgen webhook uses.
        if (string.IsNullOrWhiteSpace(request.PageId))
        {
            return Result.Failure<IntegrationTokens>(IntegrationConnectionErrors.MissingParameters);
        }

        using HttpResponseMessage pages = await http.GetAsync(
            $"{graph}/me/accounts?fields=id,access_token&access_token={Uri.EscapeDataString(userToken)}", cancellationToken);
        if (!pages.IsSuccessStatusCode)
        {
            return Result.Failure<IntegrationTokens>(Error.Failure("Integration.ProviderRejected", "Meta no devolvió las páginas del usuario."));
        }

        using JsonDocument doc = JsonDocument.Parse(await pages.Content.ReadAsStreamAsync(cancellationToken));
        foreach (JsonElement page in doc.RootElement.GetProperty("data").EnumerateArray())
        {
            if (page.GetProperty("id").GetString() == request.PageId && page.TryGetProperty("access_token", out JsonElement pageToken))
            {
                string pageAccess = pageToken.GetString()!;
                // saas-v2 F3.4: the Page must send `leadgen` events to this app, or the leads never reach the dealer.
                if (!await SubscribeLeadgenAsync(http, $"{graph}/{Uri.EscapeDataString(request.PageId)}/subscribed_apps", pageAccess, cancellationToken))
                {
                    return Result.Failure<IntegrationTokens>(SubscriptionFailed);
                }

                return Result.Success(new IntegrationTokens(pageAccess, null, request.PageId));
            }
        }

        return Result.Failure<IntegrationTokens>(Error.Failure("Integration.PageNotAuthorized", "Esa página no está autorizada para esta cuenta."));
    }

    private static readonly Error SubscriptionFailed = Error.Failure(
        "Integration.SubscriptionFailed", "No pudimos suscribir la cuenta a los eventos de Meta. Probá de nuevo.");

    /// <summary>GET {waba}/phone_numbers: true only when the requested number is listed under that WABA.</summary>
    private static async Task<bool> PhoneNumberBelongsToWabaAsync(
        HttpClient http, string graph, string wabaId, string phoneNumberId, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{graph}/{Uri.EscapeDataString(wabaId)}/phone_numbers?fields=id&limit=200");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            return false;
        }

        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
        return doc.RootElement.TryGetProperty("data", out JsonElement data)
            && data.EnumerateArray().Any(n => n.TryGetProperty("id", out JsonElement id) && id.GetString() == phoneNumberId);
    }

    /// <summary>saas-v2 F3.3: POST {waba}/subscribed_apps — the app receives the WABA's message webhooks.</summary>
    private static async Task<bool> SubscribeAsync(HttpClient http, string url, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>saas-v2 F3.4: POST {page}/subscribed_apps?subscribed_fields=leadgen with the Page's token.</summary>
    private static async Task<bool> SubscribeLeadgenAsync(HttpClient http, string url, string pageToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["subscribed_fields"] = "leadgen" }),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", pageToken);
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        return response.IsSuccessStatusCode;
    }

    private static async Task<string?> ExchangeCodeAsync(
        HttpClient http, MetaOAuthOptions o, string graph, string code, CancellationToken ct)
    {
        string url = $"{graph}/oauth/access_token?client_id={Uri.EscapeDataString(o.AppId)}"
            + $"&client_secret={Uri.EscapeDataString(o.AppSecret)}&code={Uri.EscapeDataString(code)}";
        using HttpResponseMessage response = await http.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
        return doc.RootElement.TryGetProperty("access_token", out JsonElement token) ? token.GetString() : null;
    }
}
