using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Tenancy;
using Domain.Integrations;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Integrations.Connections;

/// <summary>saas-v2 F3.2–F3.4: the consent URL the dealer is sent to (redirect providers only).</summary>
public sealed record StartIntegrationConnectQuery(string Provider) : IQuery<IntegrationConnectStart>;

internal sealed class StartIntegrationConnectQueryHandler(
    IIntegrationOAuthClientResolver clients,
    IIntegrationOAuthState state,
    ICurrentTenantService tenant) : IQueryHandler<StartIntegrationConnectQuery, IntegrationConnectStart>
{
    public Task<Result<IntegrationConnectStart>> Handle(StartIntegrationConnectQuery request, CancellationToken cancellationToken)
    {
        if (!tenant.HasTenant)
        {
            return Task.FromResult(Result.Failure<IntegrationConnectStart>(IntegrationConnectionErrors.NoTenant));
        }

        if (!IntegrationProviders.IsSupported(request.Provider))
        {
            return Task.FromResult(Result.Failure<IntegrationConnectStart>(IntegrationConnectionErrors.UnsupportedProvider));
        }

        IIntegrationOAuthClient? client = clients.For(request.Provider);
        if (client is null || !client.IsConfigured)
        {
            return Task.FromResult(Result.Failure<IntegrationConnectStart>(IntegrationConnectionErrors.NotConfigured));
        }

        string nonce = IntegrationBrowserBinding.NewNonce();
        string? url = client.BuildAuthorizationUrl(state.Issue(tenant.DealerId, request.Provider, nonce));
        return Task.FromResult(url is null
            ? Result.Failure<IntegrationConnectStart>(IntegrationConnectionErrors.RedirectFlowOnly)
            : Result.Success(new IntegrationConnectStart(url, nonce)));
    }
}

/// <summary>saas-v2 F3: a dealer (authenticated) completes an SDK flow by sending the code they received.</summary>
public sealed record CompleteIntegrationConnectCommand(string Provider, IntegrationConnectRequest Request) : ICommand;

internal sealed class CompleteIntegrationConnectCommandHandler(
    IIntegrationOAuthClientResolver clients,
    IIntegrationConnectionStore store,
    ICurrentTenantService tenant) : ICommandHandler<CompleteIntegrationConnectCommand>
{
    public async Task<Result> Handle(CompleteIntegrationConnectCommand request, CancellationToken cancellationToken)
    {
        if (!tenant.HasTenant)
        {
            return Result.Failure(IntegrationConnectionErrors.NoTenant);
        }

        return await ConnectAsync(clients, store, tenant.DealerId, request.Provider, request.Request, cancellationToken);
    }

    internal static async Task<Result> ConnectAsync(
        IIntegrationOAuthClientResolver clients,
        IIntegrationConnectionStore store,
        Guid dealerId,
        string provider,
        IntegrationConnectRequest connect,
        CancellationToken cancellationToken)
    {
        if (!IntegrationProviders.IsSupported(provider))
        {
            return Result.Failure(IntegrationConnectionErrors.UnsupportedProvider);
        }

        if (string.IsNullOrWhiteSpace(connect.Code))
        {
            return Result.Failure(IntegrationConnectionErrors.MissingParameters);
        }

        IIntegrationOAuthClient? client = clients.For(provider);
        if (client is null || !client.IsConfigured)
        {
            return Result.Failure(IntegrationConnectionErrors.NotConfigured);
        }

        Result<IntegrationTokens> exchanged = await client.ExchangeAsync(connect, cancellationToken);
        if (exchanged.IsFailure)
        {
            return Result.Failure(exchanged.Error);
        }

        bool stored = await store.ConnectAsync(dealerId, provider, exchanged.Value, cancellationToken);
        return stored ? Result.Success() : Result.Failure(IntegrationConnectionErrors.AccountAlreadyConnected);
    }
}

/// <summary>saas-v2 F3.2: the anonymous redirect back from the provider. The dealer comes from the signed state.</summary>
public sealed record CompleteIntegrationCallbackCommand(string Provider, string? Code, string? State, string? ProviderError, string? BrowserNonce) : ICommand;

internal sealed class CompleteIntegrationCallbackCommandHandler(
    IIntegrationOAuthClientResolver clients,
    IIntegrationOAuthState oauthState,
    IIntegrationConnectionStore store) : ICommandHandler<CompleteIntegrationCallbackCommand>
{
    public async Task<Result> Handle(CompleteIntegrationCallbackCommand request, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(request.ProviderError))
        {
            return Result.Failure(IntegrationConnectionErrors.Denied);
        }

        if (string.IsNullOrEmpty(request.State) || !oauthState.TryRead(request.State, out Guid dealerId, out string statedProvider, out string stateNonce)
            || !string.Equals(statedProvider, request.Provider, StringComparison.Ordinal))
        {
            return Result.Failure(IntegrationConnectionErrors.InvalidState);
        }

        // Auditoría S3: el callback debe llegar desde el navegador que inició la conexión.
        if (!IntegrationBrowserBinding.Matches(request.BrowserNonce, stateNonce))
        {
            return Result.Failure(IntegrationConnectionErrors.InvalidState);
        }

        return await CompleteIntegrationConnectCommandHandler.ConnectAsync(
            clients, store, dealerId, request.Provider, new IntegrationConnectRequest(request.Code ?? string.Empty), cancellationToken);
    }
}

/// <summary>saas-v2 F3.5: "Desconectar" — drops the secret and keeps the row as disconnected.</summary>
public sealed record DisconnectIntegrationCommand(string Provider) : ICommand;

internal sealed class DisconnectIntegrationCommandHandler(
    IIntegrationConnectionStore store,
    ICurrentTenantService tenant) : ICommandHandler<DisconnectIntegrationCommand>
{
    public async Task<Result> Handle(DisconnectIntegrationCommand request, CancellationToken cancellationToken)
    {
        if (!tenant.HasTenant)
        {
            return Result.Failure(IntegrationConnectionErrors.NoTenant);
        }

        if (!IntegrationProviders.IsSupported(request.Provider))
        {
            return Result.Failure(IntegrationConnectionErrors.UnsupportedProvider);
        }

        bool changed = await store.DisconnectAsync(tenant.DealerId, request.Provider, cancellationToken);
        return changed ? Result.Success() : Result.Failure(Error.NotFound("Integration.NotFound", "Esa integración no está conectada."));
    }
}

/// <summary>saas-v2 F3.5: one card per provider, including the ones never connected.</summary>
public sealed record ListIntegrationsQuery : IQuery<IReadOnlyList<IntegrationStatusDto>>;

internal sealed class ListIntegrationsQueryHandler(
    IApplicationDbContext context,
    IIntegrationOAuthClientResolver clients,
    ICurrentTenantService tenant) : IQueryHandler<ListIntegrationsQuery, IReadOnlyList<IntegrationStatusDto>>
{
    public async Task<Result<IReadOnlyList<IntegrationStatusDto>>> Handle(ListIntegrationsQuery request, CancellationToken cancellationToken)
    {
        if (!tenant.HasTenant)
        {
            return Result.Failure<IReadOnlyList<IntegrationStatusDto>>(IntegrationConnectionErrors.NoTenant);
        }

        List<DealerIntegration> rows = await context.DealerIntegrations
            .AsNoTracking()
            .Where(i => i.DealerId == tenant.DealerId)
            .ToListAsync(cancellationToken);

        IReadOnlyList<IntegrationStatusDto> result = IntegrationProviders.All.Select(provider =>
        {
            DealerIntegration? row = rows.FirstOrDefault(r => r.Provider == provider);
            IIntegrationOAuthClient? client = clients.For(provider);
            return new IntegrationStatusDto(
                provider,
                row is null ? "disconnected" : row.Status.ToString().ToLowerInvariant(),
                row is { Status: IntegrationStatus.Connected },
                row?.TokenExpiresAtUtc,
                row?.LastError,
                row?.UpdatedAtUtc,
                client is { IsConfigured: true });
        }).ToList();

        return Result.Success(result);
    }
}
