using Application.Abstractions.Tenancy;
using Application.Sales.Update;
using Domain.Cars;
using Domain.Cars.Attributes;
using Domain.Financial.Attributes;
using Domain.Sales;
using Domain.Sales.Attributes;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Application.UnitTests.Sales;

/// <summary>
/// F7.3: editing a full sale. The payment plan and paperwork numbers can be changed on a pending
/// sale, use the same domain rules as creation, and a null keeps the current value.
/// </summary>
public class UpdateSaleCommercialDetailsTests
{
    private static readonly Guid DealerId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static TestApplicationDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<TestApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static UpdateSaleCommandHandler CreateHandler(TestApplicationDbContext context)
    {
        var tenant = new Mock<ICurrentTenantService>();
        tenant.SetupGet(t => t.HasTenant).Returns(true);
        tenant.SetupGet(t => t.DealerId).Returns(DealerId);
        return new UpdateSaleCommandHandler(context, new FakeDateTimeProvider(), tenant.Object);
    }

    private static Sale SeedPendingSale(TestApplicationDbContext context, Guid? clientId = null)
    {
        var marca = new Marca("Ford");
        var modelo = new Modelo("Ka", marca.Id);
        var car = new Car(DealerId, marca, modelo, Color.Red, TypeCar.Sedan, StatusCar.Used,
            StatusServiceCar.Disponible, 4, 5, 1000, 30000, 2019, "AA111BB", "desc", 10000m, DateTime.UtcNow);
        var sale = new Sale(DealerId, car.Id, clientId ?? Guid.NewGuid(), 10000m, PaymentMethod.Cash, "CN-9", "inicial", DateTime.UtcNow);
        context.Marca.Add(marca);
        context.Modelo.Add(modelo);
        context.Cars.Add(car);
        context.Sales.Add(sale);
        return sale;
    }

    [Fact]
    public async Task Completing_ForAProspectClient_WithoutBillingData_IsRejected()
    {
        using var context = CreateContext();
        var client = new Domain.Clients.Client(DealerId, "Ana", "Pérez", "TEMP-000001", "ana@test.com", "555", "", DateTime.UtcNow);
        context.Clients.Add(client);
        var sale = SeedPendingSale(context, client.Id);
        await context.SaveChangesAsync();

        var result = await CreateHandler(context).Handle(
            new UpdateSaleCommand(sale.Id, 10000m, PaymentMethod.Cash, SaleStatus.Completed, "CN-9", "cierre"),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Sales.ClientDataIncomplete");
    }

    [Fact]
    public async Task Completing_WithBillingData_CompletesTheClientIdentity_AndTheSale()
    {
        using var context = CreateContext();
        var client = new Domain.Clients.Client(DealerId, "Ana", "Pérez", "TEMP-000001", "ana@test.com", "555", "", DateTime.UtcNow);
        context.Clients.Add(client);
        var sale = SeedPendingSale(context, client.Id);
        await context.SaveChangesAsync();

        var result = await CreateHandler(context).Handle(
            new UpdateSaleCommand(sale.Id, 10000m, PaymentMethod.Cash, SaleStatus.Completed, "CN-9", "cierre",
                ClientDni: "30111222",
                ClientAddress: "Av. Siempre Viva 742"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var persistedClient = await context.Clients.AsNoTracking().FirstAsync(c => c.Id == client.Id);
        persistedClient.DNI.Should().Be("30111222");
        persistedClient.Address.Should().Be("Av. Siempre Viva 742");
        var persistedSale = await context.Sales.AsNoTracking().FirstAsync(s => s.Id == sale.Id);
        persistedSale.Status.Should().Be(SaleStatus.Completed);
    }

    [Fact]
    public async Task Updates_PaymentPlan_And_PaperworkNumbers_OnAPendingSale()
    {
        using var context = CreateContext();
        var sale = SeedPendingSale(context);
        await context.SaveChangesAsync();

        var result = await CreateHandler(context).Handle(
            new UpdateSaleCommand(sale.Id, 10000m, PaymentMethod.BankTransfer, SaleStatus.Pending, "CN-9", "plan",
                DownPayment: 4000m,
                FinancedAmount: 6000m,
                InstallmentCount: 12,
                InstallmentAmount: 550m,
                FinancingEntity: "Banco Norte",
                InvoiceNumber: "0001-00001234",
                TransferFormNumber: "08-778",
                RegistrationNumber: "REG-55",
                DeliveryDate: new DateTime(2026, 12, 1)),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var persisted = await context.Sales.AsNoTracking().FirstAsync(s => s.Id == sale.Id);
        persisted.DownPayment!.Amount.Should().Be(4000m);
        persisted.FinancedAmount!.Amount.Should().Be(6000m);
        persisted.InstallmentCount.Should().Be(12);
        persisted.FinancingEntity.Should().Be("Banco Norte");
        persisted.InvoiceNumber.Should().Be("0001-00001234");
        persisted.TransferFormNumber.Should().Be("08-778");
        persisted.RegistrationNumber.Should().Be("REG-55");
    }

    [Fact]
    public async Task NullPaperworkFields_KeepTheCurrentValues()
    {
        using var context = CreateContext();
        var sale = SeedPendingSale(context);
        sale.SetLegalDocuments("0001-00000001", "08-1", "REG-1", null);
        await context.SaveChangesAsync();

        var result = await CreateHandler(context).Handle(
            new UpdateSaleCommand(sale.Id, 10000m, PaymentMethod.Cash, SaleStatus.Pending, "CN-9", "solo comentario",
                RegistrationNumber: "REG-2"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var persisted = await context.Sales.AsNoTracking().FirstAsync(s => s.Id == sale.Id);
        persisted.InvoiceNumber.Should().Be("0001-00000001");
        persisted.TransferFormNumber.Should().Be("08-1");
        persisted.RegistrationNumber.Should().Be("REG-2");
    }

    [Fact]
    public async Task Rejects_PaymentParts_ThatDoNotAddUpToThePrice_AndPersistsNothing()
    {
        using var context = CreateContext();
        var sale = SeedPendingSale(context);
        await context.SaveChangesAsync();

        var result = await CreateHandler(context).Handle(
            new UpdateSaleCommand(sale.Id, 10000m, PaymentMethod.BankTransfer, SaleStatus.Pending, "CN-9", "x",
                DownPayment: 1000m,
                FinancedAmount: 6000m,
                InstallmentCount: 12),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        var persisted = await context.Sales.AsNoTracking().FirstAsync(s => s.Id == sale.Id);
        persisted.DownPayment.Should().BeNull();
        persisted.FinancedAmount.Should().BeNull();
    }

    [Fact]
    public async Task Completing_WithPaymentPartsThatDoNotMatchThePrice_IsRejected_AndTheSaleStaysPending()
    {
        using var context = CreateContext();
        var sale = SeedPendingSale(context);
        await context.SaveChangesAsync();

        var result = await CreateHandler(context).Handle(
            new UpdateSaleCommand(sale.Id, 10000m, PaymentMethod.Cash, SaleStatus.Completed, "CN-9", "cierre",
                DownPayment: 2000m,
                FinancedAmount: 2000m,
                InstallmentCount: 6),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        var persisted = await context.Sales.AsNoTracking().FirstAsync(s => s.Id == sale.Id);
        persisted.Status.Should().Be(SaleStatus.Pending);
    }
}
