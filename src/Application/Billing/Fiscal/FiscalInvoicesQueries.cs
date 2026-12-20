using Application.Abstractions.Data;
using Application.Abstractions.Documents;
using Application.Abstractions.Fiscal;
using Application.Abstractions.Messaging;
using Application.Abstractions.Tenancy;
using Domain.Billing;
using Microsoft.EntityFrameworkCore;
using SharedKernel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Application.Billing.Fiscal;

/// <summary>saas-v2 F2.7: the dealer's own fiscal documents, newest first. The tenant comes from the token, never the request.</summary>
public sealed record ListFiscalInvoicesQuery : IQuery<IReadOnlyList<FiscalInvoiceDto>>;

public sealed record FiscalInvoiceDto(
    Guid Id,
    string Kind,
    string Status,
    string? Number,
    string? DocumentType,
    long AmountMinor,
    string Currency,
    string Description,
    DateTime CreatedAtUtc,
    DateTime? IssuedAtUtc,
    string? Cae,
    DateOnly? CaeDueDate,
    bool PdfAvailable);

internal sealed class ListFiscalInvoicesQueryHandler : IQueryHandler<ListFiscalInvoicesQuery, IReadOnlyList<FiscalInvoiceDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentTenantService _tenant;

    public ListFiscalInvoicesQueryHandler(IApplicationDbContext context, ICurrentTenantService tenant)
    {
        _context = context;
        _tenant = tenant;
    }

    public async Task<Result<IReadOnlyList<FiscalInvoiceDto>>> Handle(ListFiscalInvoicesQuery request, CancellationToken cancellationToken)
    {
        if (!_tenant.HasTenant)
        {
            return Result.Failure<IReadOnlyList<FiscalInvoiceDto>>(FiscalErrors.NoTenant);
        }

        List<FiscalInvoice> rows = await _context.FiscalInvoices
            .AsNoTracking()
            .Where(i => i.DealerId == _tenant.DealerId)
            .OrderByDescending(i => i.CreatedAtUtc)
            .Take(200)
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<FiscalInvoiceDto>>(rows.Select(i => new FiscalInvoiceDto(
            i.Id, i.Kind.ToString(), i.Status.ToString(), i.Number, i.DocumentType, i.AmountMinor, i.Currency, i.Description,
            i.CreatedAtUtc, i.IssuedAtUtc, i.Cae, i.CaeDueDate, i.Status == FiscalDocumentStatus.Issued)).ToList());
    }
}

public sealed record GetFiscalInvoicePdfQuery(Guid InvoiceId) : IQuery<FiscalInvoicePdf>;

public sealed record FiscalInvoicePdf(byte[] Content, string FileName);

internal sealed class GetFiscalInvoicePdfQueryHandler : IQueryHandler<GetFiscalInvoicePdfQuery, FiscalInvoicePdf>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentTenantService _tenant;
    private readonly IDocumentRenderer _renderer;
    private readonly IFiscalInvoiceIssuer _issuer;

    public GetFiscalInvoicePdfQueryHandler(
        IApplicationDbContext context,
        ICurrentTenantService tenant,
        IDocumentRenderer renderer,
        IFiscalInvoiceIssuer issuer)
    {
        _context = context;
        _tenant = tenant;
        _renderer = renderer;
        _issuer = issuer;
    }

    public async Task<Result<FiscalInvoicePdf>> Handle(GetFiscalInvoicePdfQuery request, CancellationToken cancellationToken)
    {
        if (!_tenant.HasTenant)
        {
            return Result.Failure<FiscalInvoicePdf>(FiscalErrors.NoTenant);
        }

        // Another dealer's id is indistinguishable from a missing one (404, never 403): no existence leak.
        FiscalInvoice? document = await _context.FiscalInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == request.InvoiceId && i.DealerId == _tenant.DealerId, cancellationToken);
        if (document is null)
        {
            return Result.Failure<FiscalInvoicePdf>(FiscalErrors.NotFound);
        }

        if (document.Status != FiscalDocumentStatus.Issued || document.Number is null || document.Cae is null
            || document.CaeDueDate is null || document.PointOfSale is null || document.IssuedAtUtc is null)
        {
            return Result.Failure<FiscalInvoicePdf>(FiscalErrors.NotIssuedYet);
        }

        string customer = await _context.DealerSettings
            .AsNoTracking()
            .Where(d => d.DealerId == document.DealerId)
            .Select(d => d.DealerName)
            .FirstOrDefaultAsync(cancellationToken) ?? "Cliente";

        string? relatedNumber = document.RelatedInvoiceId is { } relatedId
            ? await _context.FiscalInvoices.AsNoTracking().Where(i => i.Id == relatedId).Select(i => i.Number).FirstOrDefaultAsync(cancellationToken)
            : null;

        FiscalIssuerProfile profile = _issuer.Profile;
        byte[] pdf = await _renderer.RenderAsync(DocumentTemplate.FiscalInvoice, new FiscalInvoiceDocument(
            document.Kind == FiscalDocumentKind.CreditNote,
            document.Number,
            document.DocumentType ?? string.Empty,
            document.PointOfSale.Value,
            document.Cae,
            document.CaeDueDate.Value,
            document.IssuedAtUtc.Value,
            document.AmountMinor,
            document.Currency,
            document.Description,
            profile.Name,
            profile.Cuit,
            customer,
            relatedNumber), cancellationToken);

        string prefix = document.Kind == FiscalDocumentKind.CreditNote ? "nota-credito" : "factura";
        return Result.Success(new FiscalInvoicePdf(pdf, $"{prefix}-{document.Number}.pdf"));
    }
}

internal static class FiscalErrors
{
    public static readonly Error NoTenant = Error.Forbidden("Fiscal.NoTenant", "No hay un concesionario activo en la sesión.");
    public static readonly Error NotFound = Error.NotFound("Fiscal.NotFound", "No encontramos ese comprobante.");
    public static readonly Error NotIssuedYet = Error.Conflict("Fiscal.NotIssuedYet", "El comprobante todavía no fue emitido.");
}
