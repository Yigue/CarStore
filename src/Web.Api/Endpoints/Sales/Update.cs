using Application.Sales.Update;
using Domain.Financial.Attributes;
using Domain.Sales;
using Domain.Sales.Attributes;
using MediatR;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Sales;

internal sealed class Update : IEndpoint
{
    public sealed record Request(
    Guid Id,
    decimal FinalPrice,
    int PaymentMethod,
    int Status,
    // Optional: omitted/null keeps the existing value on the sale.
    string? ContractNumber = null,
    string? Comments = null,
    Guid? SalespersonId = null,
    // F7.3: payment plan and paperwork. Omitted/null keeps the current value.
    decimal? DownPayment = null,
    Guid? TradeInCarId = null,
    decimal? TradeInValue = null,
    decimal? FinancedAmount = null,
    int? InstallmentCount = null,
    decimal? InstallmentAmount = null,
    string? FinancingEntity = null,
    string? InvoiceNumber = null,
    string? TransferFormNumber = null,
    string? RegistrationNumber = null,
    DateTime? DeliveryDate = null,
    // F7.3: billing identity; completes a prospect client, additive.
    string? ClientDni = null,
    string? ClientAddress = null);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("sales/{id:guid}", async (Guid id, Request request, ISender sender, CancellationToken cancellationToken) =>
        {
            var command = new UpdateSaleCommand(
                Id: id,
                FinalPrice: request.FinalPrice,
                PaymentMethod: (PaymentMethod)request.PaymentMethod,
                Status: (SaleStatus)request.Status,
                ContractNumber: request.ContractNumber,
                Comments: request.Comments,
                SalespersonId: request.SalespersonId,
                DownPayment: request.DownPayment,
                TradeInCarId: request.TradeInCarId,
                TradeInValue: request.TradeInValue,
                FinancedAmount: request.FinancedAmount,
                InstallmentCount: request.InstallmentCount,
                InstallmentAmount: request.InstallmentAmount,
                FinancingEntity: request.FinancingEntity,
                InvoiceNumber: request.InvoiceNumber,
                TransferFormNumber: request.TransferFormNumber,
                RegistrationNumber: request.RegistrationNumber,
                DeliveryDate: request.DeliveryDate,
                ClientDni: request.ClientDni,
                ClientAddress: request.ClientAddress);

            Result result = await sender.Send(command, cancellationToken);

            return result.Match(
                () => Results.NoContent(),
                CustomResults.Problem);
        })
        .HasPermission(Permissions.SalesUpdate)
        .WithTags(Tags.Sales)
        .WithName("UpdateSale")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status500InternalServerError);
    }
}

