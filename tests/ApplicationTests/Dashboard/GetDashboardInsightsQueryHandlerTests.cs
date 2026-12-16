using Application.Abstractions.Tenancy;
using Application.Dashboard.GetDashboardInsights;
using Domain.Cars;
using Domain.Cars.Attributes;
using Domain.Financial.Attributes;
using Domain.Leads;
using Domain.Sales;
using Domain.Users;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using SharedKernel;

namespace Application.UnitTests.Dashboard;

public class GetDashboardInsightsQueryHandlerTests
{
    private static readonly Guid DealerId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    private static TestApplicationDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<TestApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, DealerId);

    private static ICurrentTenantService Tenant(bool hasTenant = true)
    {
        var tenant = new Mock<ICurrentTenantService>();
        tenant.SetupGet(t => t.HasTenant).Returns(hasTenant);
        tenant.SetupGet(t => t.DealerId).Returns(DealerId);
        return tenant.Object;
    }

    private static GetDashboardInsightsQueryHandler Handler(TestApplicationDbContext context, bool hasTenant = true) =>
        new(context, Tenant(hasTenant), new FakeDateTimeProvider { UtcNow = Now });

    private static Car NewCar(TestApplicationDbContext context, string plate, string brand, DateTime enteredAt, decimal price,
        StatusServiceCar status = StatusServiceCar.Disponible, decimal? purchaseCost = null)
    {
        var marca = new Marca(brand + plate);
        var modelo = new Modelo("Corolla", marca.Id);
        var car = new Car(DealerId, marca, modelo, Color.Red, TypeCar.Sedan, StatusCar.Used, status,
            4, 5, 1600, 1000, 2021, plate, "desc", price, enteredAt, purchaseCost: purchaseCost);
        context.Marca.Add(marca);
        context.Modelo.Add(modelo);
        context.Cars.Add(car);
        return car;
    }

    private static Sale CompletedSale(Car car, decimal price, DateTime date, Guid? salesperson = null)
    {
        var sale = new Sale(DealerId, car.Id, Guid.NewGuid(), price, PaymentMethod.Cash, "C-" + car.Patente.Value, "c", date,
            salespersonId: salesperson);
        sale.Complete();
        return sale;
    }

    [Fact]
    public async Task Handle_WithoutTenant_ReturnsForbidden()
    {
        using var context = CreateContext();

        var result = await Handler(context, hasTenant: false).Handle(new GetDashboardInsightsQuery(), CancellationToken.None);

        result.Error.Type.Should().Be(ErrorType.Forbidden);
    }

    [Fact]
    public async Task Handle_ComparesThisMonthWithLastMonth_IncludingGrossMargin()
    {
        using var context = CreateContext();
        var soldNow = NewCar(context, "AAA001", "Toyota", Now.AddDays(-40), 1_000m, StatusServiceCar.Vendido, purchaseCost: 700m);
        var soldNoCost = NewCar(context, "AAA002", "Ford", Now.AddDays(-20), 500m, StatusServiceCar.Vendido);
        var soldLastMonth = NewCar(context, "AAA003", "Fiat", Now.AddDays(-60), 800m, StatusServiceCar.Vendido);
        context.Sales.AddRange(
            CompletedSale(soldNow, 1_000m, Now.AddDays(-2)),
            CompletedSale(soldNoCost, 500m, Now.AddDays(-1)),
            CompletedSale(soldLastMonth, 800m, new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc)));
        context.Leads.AddRange(
            Lead.Create(DealerId, "A", "a@x.com", "1", LeadSource.Web, Now.AddDays(-3)),
            Lead.Create(DealerId, "B", "b@x.com", "2", LeadSource.Web, new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc)));
        await context.SaveChangesAsync();

        var result = await Handler(context).Handle(new GetDashboardInsightsQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ThisMonth.Revenue.Should().Be(1_500m);
        result.Value.ThisMonth.Sales.Should().Be(2);
        result.Value.ThisMonth.AverageTicket.Should().Be(750m);
        result.Value.ThisMonth.GrossMargin.Should().Be(300m);
        result.Value.ThisMonth.MarginSampleSize.Should().Be(1);
        result.Value.ThisMonth.NewLeads.Should().Be(1);
        result.Value.LastMonth.Revenue.Should().Be(800m);
        result.Value.LastMonth.GrossMargin.Should().BeNull();
        result.Value.LastMonth.NewLeads.Should().Be(1);
    }

    [Fact]
    public async Task Handle_BucketsStockByAge_AndFlagsStaleVehicles()
    {
        using var context = CreateContext();
        NewCar(context, "BBB001", "VW", Now.AddDays(-10), 100m);
        NewCar(context, "BBB002", "VW", Now.AddDays(-45), 200m, StatusServiceCar.EnVenta);
        NewCar(context, "BBB003", "VW", Now.AddDays(-75), 300m, StatusServiceCar.Reservado);
        NewCar(context, "BBB004", "VW", Now.AddDays(-120), 400m);
        NewCar(context, "BBB005", "VW", Now.AddDays(-200), 999m, StatusServiceCar.Vendido);
        await context.SaveChangesAsync();

        var result = await Handler(context).Handle(new GetDashboardInsightsQuery(), CancellationToken.None);

        var inventory = result.Value.Inventory;
        inventory.InStock.Should().Be(4);
        inventory.StockValue.Should().Be(1_000m);
        (inventory.Days0To30, inventory.Days31To60, inventory.Days61To90, inventory.Over90).Should().Be((1, 1, 1, 1));
        result.Value.Attention.StaleVehicles.Should().Be(1);
        result.Value.Attention.OldestVehicles.Single().Patente.Should().Be("BBB004");
        result.Value.Attention.OldestVehicles.Single().DaysInStock.Should().Be(120);
    }

    [Fact]
    public async Task Handle_RanksLeadSources_Salespeople_AndModels_AndCountsUnattendedLeads()
    {
        using var context = CreateContext();
        var seller = new User(DealerId, "ana@x.com", "Ana", "Gómez", "hash", Guid.NewGuid());
        context.Users.Add(seller);
        var c1 = NewCar(context, "CCC001", "Toyota", Now.AddDays(-30), 100m, StatusServiceCar.Vendido);
        var c2 = NewCar(context, "CCC002", "Toyota", Now.AddDays(-30), 100m, StatusServiceCar.Vendido);
        context.Sales.AddRange(
            CompletedSale(c1, 100m, Now.AddDays(-5), seller.Id),
            CompletedSale(c2, 150m, Now.AddDays(-4)));

        var won = Lead.Create(DealerId, "W", "w@x.com", "1", LeadSource.WhatsApp, Now.AddDays(-10));
        context.Leads.AddRange(
            won,
            Lead.Create(DealerId, "X", "x@x.com", "2", LeadSource.WhatsApp, Now.AddDays(-1)),
            Lead.Create(DealerId, "Y", "y@x.com", "3", LeadSource.Web, Now.AddDays(-5)));
        won.AssignAgent(seller.Id);
        won.LinkVehicle(c1.Id);
        foreach (var stage in new[] { LeadStatus.Contactado, LeadStatus.Demostracion, LeadStatus.Negociacion, LeadStatus.Ganado })
        {
            won.UpdateStatus(stage, null);
        }
        await context.SaveChangesAsync();

        var result = await Handler(context).Handle(new GetDashboardInsightsQuery(), CancellationToken.None);

        var whatsapp = result.Value.LeadSources.First();
        whatsapp.Should().Be(new LeadSourceDto("WhatsApp", 2, 1, 50m));
        result.Value.TopSalespeople.Should().Contain(new SalespersonPerformanceDto(seller.Id, "Ana Gómez", 1, 100m));
        result.Value.TopSalespeople.Should().Contain(s => s.SalespersonId == null && s.Name == "Sin vendedor asignado");
        result.Value.TopModels.Should().HaveCount(2).And.OnlyContain(m => m.Sales == 1);
        // "Y" (Web, 5 days old) is still Nuevo; "X" is only one day old.
        result.Value.Attention.UnattendedLeads.Should().Be(1);
    }
}
