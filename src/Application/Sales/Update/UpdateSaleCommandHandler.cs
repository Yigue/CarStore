using Application.Abstractions.Data;
using Application.Cars.Liens;
using Application.Abstractions.Messaging;
using Application.Abstractions.Tenancy;
using Application.Common;
using Domain.Cars;
using Domain.Clients;
using Domain.Sales;
using Domain.Sales.Attributes;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Sales.Update;

internal sealed class UpdateSaleCommandHandler(
    IApplicationDbContext context,
    IDateTimeProvider dateTimeProvider,
    ICurrentTenantService tenantService)
    : ICommandHandler<UpdateSaleCommand, Guid>
{
    public async Task<Result<Guid>> Handle(UpdateSaleCommand command, CancellationToken cancellationToken)
    {
        var guard = TenantGuard.EnsureHasTenant(tenantService);
        if (guard.IsFailure)
        {
            return Result.Failure<Guid>(guard.Error);
        }

        Sale? sale = await context.Sales
            .FirstOrDefaultAsync(s => s.Id == command.Id, cancellationToken);

        if (sale is null)
        {
            return Result.Failure<Guid>(SalesErrors.NotFound(command.Id));
        }

        // Domain rule: only pending sales can be mutated. Guard here and return a
        // conflict result instead of letting the domain methods throw (which surfaced as a 500).
        if (sale.Status != SaleStatus.Pending)
        {
            return Result.Failure<Guid>(SalesErrors.CannotEditNonPending(command.Id));
        }

        // Only overwrite ContractNumber/Comments when the caller actually sent a value —
        // both are optional on update, so a null keeps the sale's current value.
        string contractNumber = command.ContractNumber ?? sale.ContractNumber;
        string comments = command.Comments ?? sale.Comments;

        // Same "null keeps current value" convention as ContractNumber/Comments above —
        // there is currently no way to explicitly clear a previously assigned salesperson.
        sale.AssignSalesperson(command.SalespersonId ?? sale.SalespersonId);

        switch (command.Status)
        {
            case SaleStatus.Pending:
                sale.Update(
                    command.FinalPrice,
                    command.PaymentMethod,
                    contractNumber,
                    comments);

                Result pendingBilling = await ApplyClientBillingDataAsync(sale, command, requireForCompletion: false, cancellationToken);
                if (pendingBilling.IsFailure)
                {
                    return Result.Failure<Guid>(pendingBilling.Error);
                }

                Result pendingDetails = ApplyCommercialDetails(sale, command);
                if (pendingDetails.IsFailure)
                {
                    return Result.Failure<Guid>(pendingDetails.Error);
                }
                break;

            case SaleStatus.Completed:
                // sfc B7.2 / RN-037: an Active lien blocks the transfer until it is liquidated.
                if (await context.HasActiveLienAsync(sale.CarId, cancellationToken))
                {
                    return Result.Failure<Guid>(VehicleLienErrors.ActiveLienBlocksTransfer(sale.CarId));
                }

                sale.Update(
                    command.FinalPrice,
                    command.PaymentMethod,
                    contractNumber,
                    comments);

                // Validate the payment plan before completing: a sale whose parts do not add up
                // must not reach the completed state (the domain check runs against the new price).
                Result completedBilling = await ApplyClientBillingDataAsync(sale, command, requireForCompletion: true, cancellationToken);
                if (completedBilling.IsFailure)
                {
                    return Result.Failure<Guid>(completedBilling.Error);
                }

                Result completedDetails = ApplyCommercialDetails(sale, command);
                if (completedDetails.IsFailure)
                {
                    return Result.Failure<Guid>(completedDetails.Error);
                }

                sale.Complete();

                // CAT-01: same transaction as the completion, for the same reason as
                // CreateSaleCommandHandler — the public catalogue reads Car.ServiceCar, so
                // leaving the sync to the outbox leaves a sold unit on sale for as long as the
                // job takes, or forever if it fails. The outbox handler stays the safety net.
                await SyncCarWithCompletedSaleAsync(sale.CarId, cancellationToken);
                break;

            case SaleStatus.Cancelled:
                sale.Cancel("Cancelled via update");

                // The mirror image: a cancelled sale gives the unit back to the floor, unless
                // some other live sale still holds it.
                await ReleaseCarIfUnheldAsync(sale.CarId, sale.Id, cancellationToken);
                break;

            default:
                return Result.Failure<Guid>(SalesErrors.CannotEditNonPending(command.Id));
        }

        await context.SaveChangesAsync(cancellationToken);

        return Result.Success(sale.Id);
    }

    /// <summary>
    /// F7.3: completes the client's billing identity, additively and exactly like CreateSale does.
    /// A client who already carries a real DNI and address keeps them. Completing a sale requires
    /// them, so a sale cannot be invoiced to a prospect with a placeholder identity.
    /// </summary>
    private async Task<Result> ApplyClientBillingDataAsync(
        Sale sale,
        UpdateSaleCommand command,
        bool requireForCompletion,
        CancellationToken cancellationToken)
    {
        bool provided = !string.IsNullOrWhiteSpace(command.ClientDni) && !string.IsNullOrWhiteSpace(command.ClientAddress);

        Client? client = await context.Clients
            .IgnoreQueryFiltersForTenant(tenantService)
            .FirstOrDefaultAsync(c => c.Id == sale.ClientId, cancellationToken);

        if (client is null || client.HasBillingData)
        {
            return Result.Success();
        }

        if (!provided)
        {
            return requireForCompletion
                ? Result.Failure(SalesErrors.ClientDataIncomplete(client.Id))
                : Result.Success();
        }

        return client.CompleteBillingData(command.ClientDni!, command.ClientAddress!, dateTimeProvider.UtcNow);
    }

    /// <summary>
    /// F7.3: applies the payment plan and paperwork numbers. Every field is optional: a null keeps
    /// the sale's current value. The payment plan is re-validated whenever it is being edited or
    /// already exists, because the price may have changed underneath it.
    /// </summary>
    private static Result ApplyCommercialDetails(Sale sale, UpdateSaleCommand command)
    {
        bool editingTerms = command.DownPayment.HasValue
            || command.TradeInCarId.HasValue
            || command.TradeInValue.HasValue
            || command.FinancedAmount.HasValue
            || command.InstallmentCount.HasValue
            || command.InstallmentAmount.HasValue
            || command.FinancingEntity is not null;
        bool hasExistingTerms = sale.DownPayment is not null
            || sale.FinancedAmount is not null
            || sale.TradeInValue is not null;

        if (editingTerms || hasExistingTerms)
        {
            Result terms = sale.SetPaymentTerms(
                command.DownPayment ?? sale.DownPayment?.Amount,
                command.TradeInCarId ?? sale.TradeInCarId,
                command.TradeInValue ?? sale.TradeInValue?.Amount,
                command.FinancedAmount ?? sale.FinancedAmount?.Amount,
                command.InstallmentCount ?? sale.InstallmentCount,
                command.InstallmentAmount ?? sale.InstallmentAmount?.Amount,
                command.FinancingEntity ?? sale.FinancingEntity);

            if (terms.IsFailure)
            {
                return terms;
            }
        }

        sale.SetLegalDocuments(
            command.InvoiceNumber ?? sale.InvoiceNumber,
            command.TransferFormNumber ?? sale.TransferFormNumber,
            command.RegistrationNumber ?? sale.RegistrationNumber,
            command.DeliveryDate ?? sale.DeliveryDate);

        return Result.Success();
    }

    private async Task SyncCarWithCompletedSaleAsync(Guid carId, CancellationToken cancellationToken)
    {
        Car? car = await context.Cars
            .IgnoreQueryFiltersForTenant(tenantService)
            .FirstOrDefaultAsync(c => c.Id == carId, cancellationToken);

        car?.MarkAsSold(dateTimeProvider.UtcNow);
    }

    private async Task ReleaseCarIfUnheldAsync(Guid carId, Guid cancelledSaleId, CancellationToken cancellationToken)
    {
        // Never hand back a unit another operation is still holding: a second pending sale, or a
        // completed one. Releasing unconditionally is how a sold car reappears in the catalogue
        // because an unrelated draft next to it was cancelled.
        bool stillHeld = await context.Sales
            .AnyAsync(
                s => s.CarId == carId
                    && s.Id != cancelledSaleId
                    && (s.Status == SaleStatus.Pending || s.Status == SaleStatus.Completed),
                cancellationToken);

        if (stillHeld)
        {
            return;
        }

        Car? car = await context.Cars
            .IgnoreQueryFiltersForTenant(tenantService)
            .FirstOrDefaultAsync(c => c.Id == carId, cancellationToken);

        car?.Release(dateTimeProvider.UtcNow);
    }
}
