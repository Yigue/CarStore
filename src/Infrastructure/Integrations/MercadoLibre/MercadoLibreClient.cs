using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Application.Abstractions.Data;
using Application.Abstractions.Integrations;
using Domain.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Infrastructure.Integrations.MercadoLibre;

/// <summary>Resolved snapshot of a MercadoLibre item, pulled live from the API — never trusted from a webhook body.</summary>
public sealed record MercadoLibreItemSnapshot(string Id, string Status, long? SellerId);

/// <summary>
/// sfc C1.2 / ADR C25: push connector for MercadoLibre. <see cref="ExecuteAsync"/> is the
/// <see cref="IIntegrationClient"/> picked up by <c>IntegrationCommandDispatcher</c> for
/// <see cref="PauseListingOperation"/>/<see cref="CloseListingOperation"/> commands enqueued by
/// <see cref="MercadoLibreListingSyncHandlers"/>. <see cref="FetchItemAsync"/> is the pull-to-confirm
/// read used by <see cref="MercadoLibreWebhookProcessor"/> — MercadoLibre's documented notifications
/// carry no signature, so the authoritative state is always re-fetched with our own OAuth token
/// rather than trusted from the webhook body.
/// <para>
/// OAuth2 is the authorization-code grant's refresh-token leg only: a dealer's own authorize/callback
/// handshake (connecting their MercadoLibre seller account for the first time) is out of this PR's
/// scope — <see cref="DealerIntegration.Connect"/> (sfc C1.1) already provides generic storage for
/// whatever flow produces the first refresh token.
/// </para>
/// </summary>
public sealed class MercadoLibreClient(
    IHttpClientFactory httpClientFactory,
    IApplicationDbContext dbContext,
    ICredentialProtector credentialProtector,
    IOptions<MercadoLibreOptions> options,
    IDateTimeProvider dateTimeProvider,
    ILogger<MercadoLibreClient> logger) : IIntegrationClient, Application.Integrations.MercadoLibre.IMercadoLibreListingGateway
{
    public const string HttpClientName = "MercadoLibre";
    public const string ProviderKey = "mercadolibre";
    public const string PauseListingOperation = "PauseListing";
    public const string CloseListingOperation = "CloseListing";

    public string Provider => ProviderKey;

    internal sealed record ListingCommandPayload(Guid CarId, string ExternalId);

    public async Task<IntegrationResult> ExecuteAsync(IntegrationRequest request, CancellationToken cancellationToken)
    {
        if (request.Operation is not (PauseListingOperation or CloseListingOperation))
        {
            return IntegrationResult.Failure($"Unsupported MercadoLibre operation '{request.Operation}'");
        }

        ListingCommandPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ListingCommandPayload>(request.Payload);
        }
        catch (JsonException ex)
        {
            return IntegrationResult.Failure($"Invalid payload: {ex.Message}");
        }

        if (payload is null || string.IsNullOrWhiteSpace(payload.ExternalId))
        {
            return IntegrationResult.Failure("Payload is missing ExternalId");
        }

        DealerIntegration? integration = await ResolveConnectedIntegrationAsync(request.DealerId, cancellationToken);
        if (integration is null)
        {
            return IntegrationResult.Failure($"Dealer {request.DealerId} has no connected MercadoLibre integration");
        }

        string accessToken;
        try
        {
            accessToken = await GetAccessTokenAsync(integration, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "MercadoLibre OAuth token refresh failed for dealer {DealerId}", request.DealerId);
            return IntegrationResult.Failure($"OAuth token refresh failed: {ex.Message}");
        }

        string targetStatus = request.Operation == PauseListingOperation ? "paused" : "closed";
        HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Put, $"{options.Value.ApiBaseUrl}/items/{payload.ExternalId}")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { status = targetStatus }), Encoding.UTF8, "application/json")
        };
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        HttpResponseMessage response = await httpClient.SendAsync(httpRequest, cancellationToken);
        DateTime now = dateTimeProvider.UtcNow;

        ExternalListing? listing = await dbContext.ExternalListings
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(l => l.Provider == ProviderKey && l.ExternalId == payload.ExternalId, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            // Auditoría M2: el cuerpo del proveedor se registra en el log, no en la ficha del auto (LastError).
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            logger.LogWarning("MercadoLibre rejected the item sync with {Status}: {Body}", (int)response.StatusCode, body);
            string summary = $"MercadoLibre API returned {(int)response.StatusCode}";
            listing?.MarkSyncError(summary, now);
            return IntegrationResult.Failure(summary);
        }

        if (listing is not null)
        {
            if (request.Operation == PauseListingOperation)
            {
                listing.MarkPaused(now);
            }
            else
            {
                listing.MarkClosed(now);
            }
        }

        return IntegrationResult.Success();
    }

    /// <summary>Pull-to-confirm read used by the inbound webhook: always the authoritative provider state, never the webhook body.</summary>
    public async Task<Result<MercadoLibreItemSnapshot>> FetchItemAsync(Guid dealerId, string itemId, CancellationToken cancellationToken)
    {
        DealerIntegration? integration = await ResolveConnectedIntegrationAsync(dealerId, cancellationToken);
        if (integration is null)
        {
            return Result.Failure<MercadoLibreItemSnapshot>(
                Error.Failure("MercadoLibre.NotConnected", $"Dealer {dealerId} has no connected MercadoLibre integration"));
        }

        string accessToken;
        try
        {
            accessToken = await GetAccessTokenAsync(integration, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "MercadoLibre OAuth token refresh failed for dealer {DealerId}", dealerId);
            return Result.Failure<MercadoLibreItemSnapshot>(
                Error.Failure("MercadoLibre.OAuthFailed", $"OAuth token refresh failed: {ex.Message}"));
        }

        HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{options.Value.ApiBaseUrl}/items/{itemId}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            logger.LogWarning("MercadoLibre item fetch failed with {Status}: {Body}", (int)response.StatusCode, body);
            return Result.Failure<MercadoLibreItemSnapshot>(
                Error.Failure("MercadoLibre.FetchFailed", $"MercadoLibre API returned {(int)response.StatusCode}"));
        }

        string json = await response.Content.ReadAsStringAsync(cancellationToken);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        string id = root.TryGetProperty("id", out JsonElement idElement) ? idElement.GetString() ?? itemId : itemId;
        string status = root.TryGetProperty("status", out JsonElement statusElement) ? statusElement.GetString() ?? string.Empty : string.Empty;

        // Auditoría M3: el vendedor real del ítem, dato que MercadoLibre devuelve y el webhook no puede falsificar.
        long? sellerId = root.TryGetProperty("seller_id", out JsonElement sellerElement) && sellerElement.TryGetInt64(out long seller) ? seller : null;

        return Result.Success(new MercadoLibreItemSnapshot(id, status, sellerId));
    }

    /// <summary>saas-v2 F3.6: POST /items with the dealer's token. Returns the new item id.</summary>
    public async Task<Result<string>> CreateItemAsync(
        Guid dealerId, Application.Integrations.MercadoLibre.MercadoLibreItemDraft draft, CancellationToken cancellationToken)
    {
        MercadoLibreOptions o = options.Value;
        if (string.IsNullOrWhiteSpace(o.DefaultCategoryId))
        {
            return Result.Failure<string>(Error.Failure("MercadoLibre.CategoryNotConfigured", "Falta configurar la categoría de autos de MercadoLibre."));
        }

        DealerIntegration? integration = await ResolveConnectedIntegrationAsync(dealerId, cancellationToken);
        if (integration is null)
        {
            return Result.Failure<string>(Error.Failure("MercadoLibre.NotConnected", "Conectá MercadoLibre desde Configuración → Integraciones."));
        }

        string accessToken;
        try
        {
            accessToken = await GetAccessTokenAsync(integration, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "MercadoLibre OAuth token refresh failed for dealer {DealerId}", dealerId);
            return Result.Failure<string>(Error.Failure("MercadoLibre.OAuthFailed", "No pudimos renovar la conexión con MercadoLibre. Reconectala."));
        }

        var payload = new
        {
            title = draft.Title,
            category_id = o.DefaultCategoryId,
            price = draft.Price,
            currency_id = draft.CurrencyId,
            available_quantity = 1,
            buying_mode = "buy_it_now",
            listing_type_id = o.DefaultListingTypeId,
            condition = "used",
            pictures = draft.PictureUrls.Select(url => new { source = url }).ToArray(),
            attributes = draft.Attributes.Select(a => new { id = a.Key, value_name = a.Value }).ToArray(),
        };

        HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{o.ApiBaseUrl}/items")
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // The provider body is never echoed to the dealer (it can carry validation details we do not own).
            logger.LogWarning("MercadoLibre rejected item creation for dealer {DealerId}: HTTP {Status}", dealerId, (int)response.StatusCode);
            return Result.Failure<string>(Error.Failure("MercadoLibre.PublishFailed", $"MercadoLibre rechazó la publicación (HTTP {(int)response.StatusCode})."));
        }

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        if (!document.RootElement.TryGetProperty("id", out JsonElement idElement) || idElement.GetString() is not { Length: > 0 } id)
        {
            return Result.Failure<string>(Error.Failure("MercadoLibre.PublishFailed", "MercadoLibre no devolvió el identificador de la publicación."));
        }

        return Result.Success(id);
    }

    /// <summary>PUT items/{id} con el precio nuevo (auditoría B7).</summary>
    public async Task<Result> UpdatePriceAsync(Guid dealerId, string externalId, decimal price, CancellationToken cancellationToken)
    {
        MercadoLibreOptions o = options.Value;
        DealerIntegration? integration = await ResolveConnectedIntegrationAsync(dealerId, cancellationToken);
        if (integration is null)
        {
            return Result.Failure(Error.Failure("MercadoLibre.NotConnected", "Conectá MercadoLibre desde Configuración → Integraciones."));
        }

        string accessToken;
        try
        {
            accessToken = await GetAccessTokenAsync(integration, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "MercadoLibre OAuth token refresh failed for dealer {DealerId}", dealerId);
            return Result.Failure(Error.Failure("MercadoLibre.OAuthFailed", "No pudimos renovar la conexión con MercadoLibre. Reconectala."));
        }

        HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{o.ApiBaseUrl}/items/{Uri.EscapeDataString(externalId)}")
        {
            Content = JsonContent.Create(new { price }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("MercadoLibre rejected the price update of {ExternalId}: HTTP {Status}", externalId, (int)response.StatusCode);
            return Result.Failure(Error.Failure("MercadoLibre.PriceUpdateFailed", $"MercadoLibre rechazó el cambio de precio (HTTP {(int)response.StatusCode})."));
        }

        return Result.Success();
    }

    private async Task<DealerIntegration?> ResolveConnectedIntegrationAsync(Guid dealerId, CancellationToken cancellationToken) =>
        await dbContext.DealerIntegrations
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                i => i.DealerId == dealerId && i.Provider == ProviderKey && i.Status == IntegrationStatus.Connected,
                cancellationToken);

    /// <summary>
    /// Refresh-token grant (RFC 6749 §6). MercadoLibre rotates the refresh token on every exchange —
    /// the new one is re-encrypted and persisted immediately so the next call never reuses a burned token.
    /// </summary>
    private async Task<string> GetAccessTokenAsync(DealerIntegration integration, CancellationToken cancellationToken)
    {
        if (integration.EncryptedCredentials is null)
        {
            throw new InvalidOperationException($"DealerIntegration {integration.Id} has no stored credentials");
        }

        string refreshToken = credentialProtector.Unprotect(integration.EncryptedCredentials);

        HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName);
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = options.Value.ClientId,
            ["client_secret"] = options.Value.ClientSecret,
            ["refresh_token"] = refreshToken,
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{options.Value.ApiBaseUrl}/oauth/token")
        {
            Content = form
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            logger.LogWarning("MercadoLibre token endpoint returned {Status}: {Body}", (int)response.StatusCode, body);
            throw new InvalidOperationException($"MercadoLibre token endpoint returned {(int)response.StatusCode}");
        }

        string json = await response.Content.ReadAsStringAsync(cancellationToken);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        string accessToken = root.GetProperty("access_token").GetString()
            ?? throw new InvalidOperationException("MercadoLibre token response has no access_token");

        if (root.TryGetProperty("refresh_token", out JsonElement newRefreshTokenElement)
            && newRefreshTokenElement.GetString() is { Length: > 0 } newRefreshToken)
        {
            // Security review (sfc C1.2), second round: MercadoLibre rotates the refresh token on
            // every use and invalidates the old one — if the new one is never persisted, the
            // dealer's connection breaks permanently. The first fix saved it immediately, but still
            // under the CALLER's own cancellationToken (e.g. an anonymous webhook request) — if that
            // request is cancelled (client disconnect, MeLi's own timeout) after MercadoLibre has
            // already rotated the token server-side, this save is cancelled too and the new token is
            // lost exactly the same way. The token is already rotated server-side at this point
            // regardless of what happens to the inbound request, so persisting it must not be tied
            // to that request's own token.
            integration.UpdateCredentials(
                credentialProtector.Protect(newRefreshToken), integration.Scopes, integration.TokenExpiresAtUtc, dateTimeProvider.UtcNow);
            await dbContext.SaveChangesAsync(CancellationToken.None);
        }

        return accessToken;
    }
}
