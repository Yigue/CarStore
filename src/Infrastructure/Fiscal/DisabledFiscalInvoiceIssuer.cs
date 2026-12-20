using Application.Abstractions.Fiscal;
using System.Threading;
using System.Threading.Tasks;

namespace Infrastructure.Fiscal;

/// <summary>No fiscal provider configured: nothing is requested, and a stray call fails loudly (never a fake CAE).</summary>
public sealed class DisabledFiscalInvoiceIssuer : IFiscalInvoiceIssuer
{
    public bool IsEnabled => false;

    public FiscalIssuerProfile Profile => new("CarStore", null);

    public Task<FiscalIssueResult> IssueAsync(FiscalIssueRequest request, CancellationToken ct = default) =>
        throw new FiscalIssuanceException("No hay un proveedor fiscal configurado (Fiscal:Provider).", isTransient: false);
}
