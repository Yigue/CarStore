using System.Threading;
using System.Threading.Tasks;

namespace Infrastructure.Billing.MercadoPago;

/// <summary>Registered when Mercado Pago is not configured: every call fails fast with 503, never a silent no-op.</summary>
public sealed class DisabledMercadoPagoClient : IMercadoPagoClient
{
    private static MercadoPagoApiException Disabled() => new(503, "Mercado Pago is not configured (MercadoPago:AccessToken).");

    public Task<MpPreapproval?> GetPreapprovalAsync(string id, CancellationToken ct = default) => throw Disabled();
    public Task<MpAuthorizedPayment?> GetAuthorizedPaymentAsync(string id, CancellationToken ct = default) => throw Disabled();
    public Task<MpPayment?> GetPaymentAsync(string id, CancellationToken ct = default) => throw Disabled();
    public Task<MpPreapproval> CreatePreapprovalAsync(MpCreatePreapproval request, string idempotencyKey, CancellationToken ct = default) => throw Disabled();
    public Task<MpPreapproval> UpdatePreapprovalAsync(string id, MpUpdatePreapproval request, CancellationToken ct = default) => throw Disabled();
    public Task<MpPreapproval?> FindPreapprovalByExternalReferenceAsync(string externalReference, CancellationToken ct = default) => throw Disabled();
    public Task<MpRefund> RefundPaymentAsync(string paymentId, decimal? amount, string idempotencyKey, CancellationToken ct = default) => throw Disabled();
}
