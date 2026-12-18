using Application.Abstractions.Messaging;
using Domain.Financial.Attributes;
using Domain.Sales.Attributes;

namespace Application.Sales.Update;

public sealed record UpdateSaleCommand(
    Guid Id,
    decimal FinalPrice,
    PaymentMethod PaymentMethod,
    SaleStatus Status,
    // Optional: when omitted/null, the existing value on the sale is kept.
    string? ContractNumber = null,
    string? Comments = null,
    // Optional: when omitted/null, the sale's current salesperson is kept.
    Guid? SalespersonId = null,

    // ─── F7.3 · plan de pago (mismas reglas que CreateSale; null conserva el valor actual) ───
    decimal? DownPayment = null,
    Guid? TradeInCarId = null,
    decimal? TradeInValue = null,
    decimal? FinancedAmount = null,
    int? InstallmentCount = null,
    decimal? InstallmentAmount = null,
    string? FinancingEntity = null,

    // ─── F7.3 · papeleos (null conserva el valor actual) ─────────────────────────────────────
    string? InvoiceNumber = null,
    string? TransferFormNumber = null,
    string? RegistrationNumber = null,
    DateTime? DeliveryDate = null,

    // ─── F7.3 · datos de facturación del cliente (aditivo, como en CreateSale) ────────────────
    // Solo completan un cliente que todavía no tiene DNI y dirección reales. Al completar la venta
    // son obligatorios si el cliente no los tiene.
    string? ClientDni = null,
    string? ClientAddress = null) : ICommand<Guid>;
