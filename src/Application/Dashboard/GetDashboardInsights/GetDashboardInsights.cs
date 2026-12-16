using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Tenancy;
using Application.Common;
using Domain.Cars;
using Domain.Cars.Attributes;
using Domain.Leads;
using Domain.Sales.Attributes;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Dashboard.GetDashboardInsights;

/// <summary>
/// Dealer dashboard insights: how this month compares with the last one, where the stock is ageing, which lead
/// sources work, who sells and what sells, plus the items that need attention today. All tenant-scoped.
/// </summary>
public sealed record GetDashboardInsightsQuery : IQuery<DashboardInsightsDto>;

/// <param name="GrossMargin">Sale price − purchase cost − completed reconditioning, only for the sales whose costs are
/// in the sale currency (<see cref="MarginSampleSize"/> of them); null when none qualifies.</param>
public sealed record PeriodPerformanceDto(
    decimal Revenue,
    int Sales,
    decimal AverageTicket,
    decimal? GrossMargin,
    int MarginSampleSize,
    int NewLeads,
    int WonLeads);

public sealed record InventoryAgingDto(
    int InStock,
    decimal StockValue,
    int AverageDaysInStock,
    int Days0To30,
    int Days31To60,
    int Days61To90,
    int Over90,
    int AverageDaysToSell);

public sealed record LeadSourceDto(string Source, int Leads, int Won, decimal ConversionRate);

public sealed record SalespersonPerformanceDto(Guid? SalespersonId, string Name, int Sales, decimal Revenue);

public sealed record TopModelDto(string Model, int Sales, decimal Revenue);

public sealed record StaleVehicleDto(Guid CarId, string Name, string Patente, int DaysInStock, decimal Price);

public sealed record AttentionDto(int UnattendedLeads, int StaleVehicles, IReadOnlyList<StaleVehicleDto> OldestVehicles);

public sealed record DashboardInsightsDto(
    PeriodPerformanceDto ThisMonth,
    PeriodPerformanceDto LastMonth,
    InventoryAgingDto Inventory,
    IReadOnlyList<LeadSourceDto> LeadSources,
    IReadOnlyList<SalespersonPerformanceDto> TopSalespeople,
    IReadOnlyList<TopModelDto> TopModels,
    AttentionDto Attention);

internal sealed class GetDashboardInsightsQueryHandler(
    IApplicationDbContext context,
    ICurrentTenantService tenantService,
    IDateTimeProvider dateTimeProvider)
    : IQueryHandler<GetDashboardInsightsQuery, DashboardInsightsDto>
{
    /// <summary>A vehicle this long in stock is flagged for a price review.</summary>
    internal const int StaleAfterDays = 90;

    /// <summary>A "Nuevo" lead untouched for this long counts as unattended.</summary>
    internal static readonly TimeSpan UnattendedAfter = TimeSpan.FromHours(48);

    private const int LeadSourceWindowDays = 90;
    private const int RankingWindowDays = 90;

    private static readonly StatusServiceCar[] InStockStatuses =
    [
        StatusServiceCar.Disponible, StatusServiceCar.EnVenta, StatusServiceCar.Reservado,
        StatusServiceCar.Ingreso, StatusServiceCar.Reacondicionamiento, StatusServiceCar.Service,
        StatusServiceCar.NoDisponible,
    ];

    private sealed record SaleRow(Guid CarId, Guid? SalespersonId, DateTime SaleDate, decimal Amount, string Currency);

    private sealed record LeadRow(LeadSource Source, LeadStatus Status, DateTime CreatedAt);

    public async Task<Result<DashboardInsightsDto>> Handle(GetDashboardInsightsQuery query, CancellationToken cancellationToken)
    {
        Result guard = TenantGuard.EnsureHasTenant(tenantService);
        if (guard.IsFailure)
        {
            return Result.Failure<DashboardInsightsDto>(guard.Error);
        }

        DateTime now = dateTimeProvider.UtcNow;
        var thisMonth = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime lastMonth = thisMonth.AddMonths(-1);
        DateTime rankingFrom = now.AddDays(-RankingWindowDays);
        DateTime earliest = rankingFrom < lastMonth ? rankingFrom : lastMonth;

        // Money is a value-converted type: filter in SQL, project amounts in memory (same as GetDashboardSummary).
        List<SaleRow> sales = (await context.Sales.AsNoTracking()
                .Where(s => s.Status == SaleStatus.Completed && s.SaleDate >= earliest)
                .ToListAsync(cancellationToken))
            .Select(s => new SaleRow(s.CarId, s.SalespersonId, s.SaleDate, s.FinalPrice.Amount, s.FinalPrice.Currency))
            .ToList();

        var soldCarIds = sales.Select(s => s.CarId).Distinct().ToList();
        List<Car> soldCars = await context.Cars.AsNoTracking()
            .Include(c => c.Marca)
            .Include(c => c.Modelo)
            .Include(c => c.ReconditioningTasks)
            .Where(c => soldCarIds.Contains(c.Id))
            .ToListAsync(cancellationToken);
        var carsById = soldCars.ToDictionary(c => c.Id);

        DateTime leadsFrom = now.AddDays(-LeadSourceWindowDays) < lastMonth ? now.AddDays(-LeadSourceWindowDays) : lastMonth;
        List<LeadRow> leads = await context.Leads.AsNoTracking()
            .Where(l => l.CreatedAt >= leadsFrom)
            .Select(l => new LeadRow(l.Source, l.Status, l.CreatedAt))
            .ToListAsync(cancellationToken);

        DateTime unattendedCutoff = now - UnattendedAfter;
        int unattendedLeads = await context.Leads.AsNoTracking()
            .CountAsync(l => l.Status == LeadStatus.Nuevo && l.CreatedAt <= unattendedCutoff, cancellationToken);

        List<Car> stock = await context.Cars.AsNoTracking()
            .Include(c => c.Marca)
            .Include(c => c.Modelo)
            .Where(c => InStockStatuses.Contains(c.ServiceCar))
            .ToListAsync(cancellationToken);

        PeriodPerformanceDto current = Period(sales, leads, carsById, thisMonth, thisMonth.AddMonths(1));
        PeriodPerformanceDto previous = Period(sales, leads, carsById, lastMonth, thisMonth);

        var inventory = Inventory(stock, sales.Where(s => s.SaleDate >= rankingFrom), carsById, now);

        var leadSources = leads
            .Where(l => l.CreatedAt >= now.AddDays(-LeadSourceWindowDays))
            .GroupBy(l => l.Source)
            .Select(g =>
            {
                int total = g.Count();
                int won = g.Count(l => l.Status == LeadStatus.Ganado);
                return new LeadSourceDto(g.Key.ToString(), total, won, Percent(won, total));
            })
            .OrderByDescending(s => s.Leads)
            .ToList();

        var recentSales = sales.Where(s => s.SaleDate >= rankingFrom).ToList();
        var topSalespeople = await TopSalespeopleAsync(recentSales, cancellationToken);

        var topModels = recentSales
            .Where(s => carsById.ContainsKey(s.CarId))
            .GroupBy(s => ModelName(carsById[s.CarId]))
            .Select(g => new TopModelDto(g.Key, g.Count(), g.Sum(s => s.Amount)))
            .OrderByDescending(m => m.Sales).ThenByDescending(m => m.Revenue)
            .Take(5)
            .ToList();

        var staleCars = stock
            .Select(c => (Car: c, Days: DaysBetween(c.CreatedAt, now)))
            .Where(x => x.Days > StaleAfterDays)
            .OrderByDescending(x => x.Days)
            .ToList();
        var attention = new AttentionDto(
            unattendedLeads,
            staleCars.Count,
            staleCars.Take(5)
                .Select(x => new StaleVehicleDto(x.Car.Id, $"{ModelName(x.Car)} {x.Car.Anio}", x.Car.Patente.Value, x.Days, x.Car.Price.Amount))
                .ToList());

        return Result.Success(new DashboardInsightsDto(
            current, previous, inventory, leadSources, topSalespeople, topModels, attention));
    }

    private static PeriodPerformanceDto Period(
        List<SaleRow> sales, List<LeadRow> leads, Dictionary<Guid, Car> cars, DateTime from, DateTime to)
    {
        var inPeriod = sales.Where(s => s.SaleDate >= from && s.SaleDate < to).ToList();
        decimal revenue = inPeriod.Sum(s => s.Amount);

        decimal margin = 0m;
        int sample = 0;
        foreach (SaleRow sale in inPeriod)
        {
            if (!cars.TryGetValue(sale.CarId, out Car? car) || car.PurchaseCost is null || car.PurchaseCost.Currency != sale.Currency)
            {
                continue;
            }

            var completedTasks = car.ReconditioningTasks.Where(t => t.Status == ReconditioningStatus.Completed).ToList();
            if (completedTasks.Any(t => t.Cost.Currency != sale.Currency))
            {
                continue;
            }

            margin += sale.Amount - car.PurchaseCost.Amount - completedTasks.Sum(t => t.Cost.Amount);
            sample++;
        }

        var periodLeads = leads.Where(l => l.CreatedAt >= from && l.CreatedAt < to).ToList();

        return new PeriodPerformanceDto(
            revenue,
            inPeriod.Count,
            inPeriod.Count == 0 ? 0m : Math.Round(revenue / inPeriod.Count, 2),
            sample == 0 ? null : margin,
            sample,
            periodLeads.Count,
            periodLeads.Count(l => l.Status == LeadStatus.Ganado));
    }

    private static InventoryAgingDto Inventory(
        List<Car> stock, IEnumerable<SaleRow> recentSales, Dictionary<Guid, Car> cars, DateTime now)
    {
        var days = stock.Select(c => DaysBetween(c.CreatedAt, now)).ToList();
        var daysToSell = recentSales
            .Where(s => cars.ContainsKey(s.CarId))
            .Select(s => DaysBetween(cars[s.CarId].CreatedAt, s.SaleDate))
            .ToList();

        return new InventoryAgingDto(
            stock.Count,
            stock.Sum(c => c.Price.Amount),
            days.Count == 0 ? 0 : (int)Math.Round(days.Average()),
            days.Count(d => d <= 30),
            days.Count(d => d is > 30 and <= 60),
            days.Count(d => d is > 60 and <= 90),
            days.Count(d => d > 90),
            daysToSell.Count == 0 ? 0 : (int)Math.Round(daysToSell.Average()));
    }

    private async Task<IReadOnlyList<SalespersonPerformanceDto>> TopSalespeopleAsync(
        List<SaleRow> sales, CancellationToken cancellationToken)
    {
        var grouped = sales
            .GroupBy(s => s.SalespersonId)
            .Select(g => new { Id = g.Key, Sales = g.Count(), Revenue = g.Sum(s => s.Amount) })
            .OrderByDescending(g => g.Sales).ThenByDescending(g => g.Revenue)
            .Take(5)
            .ToList();

        var ids = grouped.Where(g => g.Id.HasValue).Select(g => g.Id!.Value).ToList();
        var names = await context.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.FirstName, u.LastName })
            .ToDictionaryAsync(u => u.Id, u => $"{u.FirstName} {u.LastName}".Trim(), cancellationToken);

        return grouped
            .Select(g => new SalespersonPerformanceDto(
                g.Id,
                g.Id is null ? "Sin vendedor asignado" : names.GetValueOrDefault(g.Id.Value, "Usuario eliminado"),
                g.Sales,
                g.Revenue))
            .ToList();
    }

    private static string ModelName(Car car) =>
        $"{car.Marca?.Nombre} {car.Modelo?.Nombre}".Trim() is { Length: > 0 } name ? name : "Sin modelo";

    private static int DaysBetween(DateTime from, DateTime to) => Math.Max(0, (to.Date - from.Date).Days);

    private static decimal Percent(int part, int total) =>
        total == 0 ? 0m : Math.Round((decimal)part / total * 100m, 1);
}
