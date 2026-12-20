using Domain.Billing;

namespace Application.Abstractions.Fiscal;

/// <summary>
/// saas-v2 F2.5: issues fiscal documents (invoices / credit notes) for CarStore's own subscription revenue.
/// The real implementation talks to ARCA (ex-AFIP) with the company's certificate (F2.8, owner-provided); until then
/// a simulated provider stands in so the whole flow — trigger, retries, PDF, email — is exercised end to end.
/// Implementations MUST be idempotent on <see cref="FiscalIssueRequest.IdempotencyKey"/>: a retry after a lost
/// response must return the document already issued, never a second one.
/// </summary>
public interface IFiscalInvoiceIssuer
{
    /// <summary>False when no fiscal provider is configured: documents are then not even requested.</summary>
    bool IsEnabled { get; }

    /// <summary>Who issues the documents (printed on the PDF).</summary>
    FiscalIssuerProfile Profile { get; }

    Task<FiscalIssueResult> IssueAsync(FiscalIssueRequest request, CancellationToken ct = default);
}

public sealed record FiscalIssuerProfile(string Name, string? Cuit);

public sealed record FiscalIssueRequest(
    string IdempotencyKey,
    FiscalDocumentKind Kind,
    Guid DealerId,
    long AmountMinor,
    string Currency,
    string Description,
    DateTime EmissionDateUtc,
    /// <summary>For a credit note: the number of the invoice it refers to.</summary>
    string? RelatedDocumentNumber);

public sealed record FiscalIssueResult(
    string Cae,
    DateOnly CaeDueDate,
    int PointOfSale,
    string Number,
    string DocumentType);

/// <summary>Fiscal provider failure. <see cref="IsTransient"/> tells the retry policy whether trying again can help.</summary>
public sealed class FiscalIssuanceException : Exception
{
    public FiscalIssuanceException(string message, bool isTransient, Exception? inner = null) : base(message, inner)
    {
        IsTransient = isTransient;
    }

    public bool IsTransient { get; }
}
