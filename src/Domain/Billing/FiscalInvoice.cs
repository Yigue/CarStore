using SharedKernel;

namespace Domain.Billing;

public enum FiscalDocumentKind
{
    Invoice,
    CreditNote
}

public enum FiscalDocumentStatus
{
    /// <summary>Waiting for the fiscal provider (first attempt or a scheduled retry).</summary>
    Pending,
    Issued,
    /// <summary>Gave up after <see cref="FiscalInvoice.MaxAttempts"/> attempts or a permanent provider rejection.</summary>
    Failed
}

/// <summary>
/// saas-v2 F2.5/F2.6: the fiscal document (invoice or credit note) CarStore owes a dealer for a subscription payment.
/// Created Pending inside the webhook unit of work (no I/O), issued afterwards by the fiscal provider with bounded,
/// exponentially backed-off retries. <see cref="SourceKey"/> is the idempotency key: one payment (or refund event)
/// yields exactly one document, however many times the provider redelivers. Billing history — kept after the tenant
/// purge like <see cref="BillingRefundRecord"/>, so it has no foreign key to tenant data.
/// </summary>
public sealed class FiscalInvoice : Entity
{
    public const int MaxAttempts = 8;
    public const string SourceKeyUniqueIndex = "ux_fiscal_invoices_source_key";

    private FiscalInvoice()
    {
    }

    public Guid SubscriptionId { get; private set; }
    public FiscalDocumentKind Kind { get; private set; }
    public FiscalDocumentStatus Status { get; private set; }
    public BillingProvider Provider { get; private set; }

    /// <summary>Idempotency key: <c>invoice:{payment ref}</c> or <c>credit-note:{provider event id}</c>.</summary>
    public string SourceKey { get; private set; } = string.Empty;

    /// <summary>Provider reference of the payment this document is about (Stripe invoice id / MP payment id).</summary>
    public string PaymentReference { get; private set; } = string.Empty;

    public long AmountMinor { get; private set; }
    public string Currency { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;

    /// <summary>For a credit note: the invoice it cancels (fully or partially).</summary>
    public Guid? RelatedInvoiceId { get; private set; }

    public string? Cae { get; private set; }
    public DateOnly? CaeDueDate { get; private set; }
    public int? PointOfSale { get; private set; }

    /// <summary>Formatted number, e.g. <c>0001-00000012</c>.</summary>
    public string? Number { get; private set; }

    /// <summary>Document letter/type as issued (A/B/C).</summary>
    public string? DocumentType { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? IssuedAtUtc { get; private set; }
    public int Attempts { get; private set; }
    public DateTime? NextAttemptAtUtc { get; private set; }
    public string? LastError { get; private set; }

    public static FiscalInvoice RequestInvoice(
        Guid dealerId, Guid subscriptionId, BillingProvider provider, string paymentReference,
        long amountMinor, string currency, string description, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(paymentReference))
        {
            throw new DomainException("A fiscal invoice requires the payment reference.");
        }

        return Create(dealerId, subscriptionId, FiscalDocumentKind.Invoice, provider,
            $"invoice:{paymentReference}", paymentReference, amountMinor, currency, description, null, nowUtc);
    }

    public static FiscalInvoice RequestCreditNote(
        Guid dealerId, Guid subscriptionId, BillingProvider provider, string providerEventId, FiscalInvoice original,
        long amountMinor, string currency, string description, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(providerEventId))
        {
            throw new DomainException("A credit note requires the refund event id.");
        }

        return Create(dealerId, subscriptionId, FiscalDocumentKind.CreditNote, provider,
            $"credit-note:{providerEventId}", original.PaymentReference, amountMinor, currency, description, original.Id, nowUtc);
    }

    private static FiscalInvoice Create(
        Guid dealerId, Guid subscriptionId, FiscalDocumentKind kind, BillingProvider provider, string sourceKey,
        string paymentReference, long amountMinor, string currency, string description, Guid? relatedInvoiceId, DateTime nowUtc)
    {
        if (amountMinor <= 0)
        {
            throw new DomainException("A fiscal document amount must be positive.");
        }

        var document = new FiscalInvoice
        {
            Id = Guid.NewGuid(),
            SubscriptionId = subscriptionId,
            Kind = kind,
            Status = FiscalDocumentStatus.Pending,
            Provider = provider,
            SourceKey = sourceKey,
            PaymentReference = paymentReference,
            AmountMinor = amountMinor,
            Currency = currency.ToUpperInvariant(),
            Description = description,
            RelatedInvoiceId = relatedInvoiceId,
            CreatedAtUtc = nowUtc,
            NextAttemptAtUtc = nowUtc
        };
        document.SetDealer(dealerId);
        return document;
    }

    public bool IsDue(DateTime nowUtc) =>
        Status == FiscalDocumentStatus.Pending && (NextAttemptAtUtc is null || NextAttemptAtUtc <= nowUtc);

    public void MarkIssued(string cae, DateOnly caeDueDate, int pointOfSale, string number, string documentType, DateTime nowUtc)
    {
        if (Status == FiscalDocumentStatus.Issued)
        {
            return; // idempotent
        }

        Status = FiscalDocumentStatus.Issued;
        Cae = cae;
        CaeDueDate = caeDueDate;
        PointOfSale = pointOfSale;
        Number = number;
        DocumentType = documentType;
        IssuedAtUtc = nowUtc;
        NextAttemptAtUtc = null;
        LastError = null;
    }

    /// <summary>Records a failed attempt. Transient failures are retried with backoff; permanent ones stop at once.</summary>
    public void RegisterFailure(string error, bool transient, DateTime nowUtc)
    {
        Attempts++;
        LastError = error.Length > 500 ? error[..500] : error;

        if (!transient || Attempts >= MaxAttempts)
        {
            Status = FiscalDocumentStatus.Failed;
            NextAttemptAtUtc = null;
            return;
        }

        NextAttemptAtUtc = nowUtc + Backoff(Attempts);
    }

    /// <summary>1 min, 2, 4, 8 … capped at 6 h.</summary>
    public static TimeSpan Backoff(int attempts) =>
        TimeSpan.FromMinutes(Math.Min(Math.Pow(2, Math.Max(0, attempts - 1)), 360));

    /// <summary>Operator action: gives a Failed document a fresh set of attempts.</summary>
    public void Requeue(DateTime nowUtc)
    {
        if (Status != FiscalDocumentStatus.Failed)
        {
            return;
        }

        Status = FiscalDocumentStatus.Pending;
        Attempts = 0;
        NextAttemptAtUtc = nowUtc;
    }
}
