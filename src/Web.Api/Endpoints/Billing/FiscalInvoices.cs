using Application.Billing.Fiscal;
using MediatR;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Billing;

/// <summary>
/// saas-v2 F2.7: the dealer's own invoices and credit notes for its CarStore subscription. The dealer always comes
/// from the token (tenant context); another dealer's document id answers 404.
/// </summary>
internal sealed class FiscalInvoices : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("subscriptions/invoices", async (ISender sender, CancellationToken cancellationToken) =>
        {
            Result<IReadOnlyList<FiscalInvoiceDto>> result = await sender.Send(new ListFiscalInvoicesQuery(), cancellationToken);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .RequireAuthorization("CanManageSettings")
        .WithTags("Billing")
        .WithName("ListFiscalInvoices")
        .Produces<IReadOnlyList<FiscalInvoiceDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        app.MapGet("subscriptions/invoices/{id:guid}/pdf", async (Guid id, ISender sender, CancellationToken cancellationToken) =>
        {
            Result<FiscalInvoicePdf> result = await sender.Send(new GetFiscalInvoicePdfQuery(id), cancellationToken);
            return result.Match(pdf => Results.File(pdf.Content, "application/pdf", pdf.FileName), CustomResults.Problem);
        })
        .RequireAuthorization("CanManageSettings")
        .WithTags("Billing")
        .WithName("GetFiscalInvoicePdf")
        .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);
    }
}
