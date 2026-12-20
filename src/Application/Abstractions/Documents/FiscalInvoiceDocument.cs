namespace Application.Abstractions.Documents;

/// <summary>saas-v2 F2.7: model of the <see cref="DocumentTemplate.FiscalInvoice"/> PDF.</summary>
public sealed record FiscalInvoiceDocument(
    bool IsCreditNote,
    string Number,
    string DocumentType,
    int PointOfSale,
    string Cae,
    DateOnly CaeDueDate,
    DateTime IssuedAtUtc,
    long AmountMinor,
    string Currency,
    string Description,
    string IssuerName,
    string? IssuerCuit,
    string CustomerName,
    string? RelatedDocumentNumber);
