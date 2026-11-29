using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record Debtor(Customer Customer, decimal Amount);

public sealed class DashboardData
{
    public DateOnly Today { get; init; }
    public List<Booking> DeliveriesToday { get; init; } = new();
    public List<Booking> ReturnsToday { get; init; } = new();
    public List<Booking> Late { get; init; } = new();
    public List<Booking> Upcoming { get; init; } = new();
    public List<ProductRow> Suits { get; init; } = new();
    public List<Debtor> Debtors { get; init; } = new();
    public decimal Outstanding { get; init; }
    public decimal CollectedToday { get; init; }
    public List<ActivityEntry> Activity { get; init; } = new();
}

public sealed class DashboardService
{
    private readonly IDataStore _store;
    private readonly IClock _clock;

    public DashboardService(IDataStore store, IClock clock) { _store = store; _clock = clock; }

    public Task<DashboardData> LoadAsync() { Authorization.Demand("ViewDashboard"); Authorization.Demand("ViewFinancialInformation"); Authorization.Demand("ViewOutstandingBalances"); return _store.ReadAsync(s =>
    {
        var today = _clock.Today;
        var bookings = s.All<Booking>();
        var open = bookings.Where(b => b.IsOpen).ToList();
        var debtors = bookings.Where(b => b.Remaining > 0 && b.Customer is not null)
            .GroupBy(b => b.CustomerId)
            .Select(g => new Debtor(g.First().Customer!, g.Sum(b => b.Remaining)))
            .OrderByDescending(d => d.Amount).ToList();
        var salesToday = s.All<Sale>().Where(x => !x.IsVoided && DateOnly.FromDateTime(x.SoldAt) == today).Sum(x => x.Total);
        var paymentsToday = bookings.SelectMany(b => b.Payments).Where(p => DateOnly.FromDateTime(p.PaidAt) == today).Sum(p => p.SignedAmount);

        return new DashboardData
        {
            Today = today,
            DeliveriesToday = open.Where(b => b.Status != BookingStatus.Delivered && b.PickupDate == today).OrderBy(b => b.Id).ToList(),
            ReturnsToday = open.Where(b => b.Status == BookingStatus.Delivered && b.ReturnDate == today).OrderBy(b => b.Id).ToList(),
            Late = open.Where(b => b.IsLate(today)).OrderBy(b => b.PickupDate).ToList(),
            Upcoming = open.Where(b => b.Status != BookingStatus.Delivered && b.PickupDate > today && b.PickupDate <= today.AddDays(7))
                .OrderBy(b => b.PickupDate).ToList(),
            Suits = s.All<Product>().Where(p => p.Kind == ProductKind.Rental && !p.IsArchived && p.Quantity > 0)
                .OrderBy(p => p.Category).ThenBy(p => p.Code)
                .Select(p => new ProductRow(p, Availability.StatusOf(p, bookings, today), Availability.CurrentBooking(bookings, p.Id))).ToList(),
            Debtors = debtors,
            Outstanding = debtors.Sum(d => d.Amount),
            CollectedToday = paymentsToday + salesToday,
            Activity = s.All<ActivityEntry>().OrderByDescending(a => a.At).ThenByDescending(a => a.Id).Take(12).ToList()
        };
    }); }
}
