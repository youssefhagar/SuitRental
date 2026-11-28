using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record AnalyticsPoint(DateOnly Date, string Label, decimal Value);
public sealed record AnalyticsStatus(string Name, int Count, decimal Percent, string Color)
{
    public string PercentText => $"{Percent:0.0}%";
    public string LegendText => $"{Count} ({Percent:0.#}%)";
}
public sealed record AnalyticsSuit(string Name, string Code, string Size, int Count, decimal Value);
public sealed record AnalyticsCategory(string Name, decimal Value)
{
    public string AmountLabel => Ar.Money(Value);
}
public sealed record AnalyticsSnapshot(DateOnly From, DateOnly To, string Grouping, decimal Collected,
    List<AnalyticsPoint> Collection, List<AnalyticsStatus> Statuses, int SuitTotal, List<AnalyticsSuit> TopSuits,
    List<AnalyticsCategory> Categories, decimal Gross, decimal Refunds, decimal PreviousCollected);

/// <summary>Calculations for the shop analytics page. The view only presents these values.</summary>
public sealed class AnalyticsService(IDataStore store, IClock clock)
{
    private readonly IDataStore _store = store;
    private readonly IClock _clock = clock;

    public Task<AnalyticsSnapshot> LoadAsync(DateOnly from, DateOnly to)
    {
        if (to < from) throw new RuleException("تاريخ النهاية يجب أن يكون في نفس تاريخ البداية أو بعده.");
        var today = _clock.Today;
        return _store.ReadAsync(s =>
        {
            var bookings=s.All<Booking>(); var sales=s.All<Sale>(); var products=s.All<Product>();
            var current=Build(bookings,sales,products,from,to,today);
            var length=to.DayNumber-from.DayNumber+1;
            var previous=Build(bookings,sales,products,from.AddDays(-length),from.AddDays(-1),today);
            return current with { PreviousCollected=previous.Collected };
        });
    }

    public static AnalyticsSnapshot Build(IReadOnlyList<Booking> bookings, IReadOnlyList<Sale> sales,
        IReadOnlyList<Product> products, DateOnly from, DateOnly to, DateOnly today)
    {
        if (to < from) throw new RuleException("تاريخ النهاية يجب أن يكون في نفس تاريخ البداية أو بعده.");
        int days = to.DayNumber - from.DayNumber + 1;
        var unit = days <= 31 ? 1 : days <= 120 ? 7 : 30;
        var grouping = unit == 1 ? "day" : unit == 7 ? "week" : "month";
        DateOnly Start(DateOnly d) => unit == 1 ? d : unit == 7 ? d.AddDays(-(((int)d.DayOfWeek + 6) % 7)) : new DateOnly(d.Year, d.Month, 1);
        var first = Start(from); var last = Start(to);
        var buckets = new List<DateOnly>();
        for (var d = first; d <= last; d = unit == 1 ? d.AddDays(1) : unit == 7 ? d.AddDays(7) : d.AddMonths(1)) buckets.Add(d);
        var values = buckets.ToDictionary(d => d, _ => 0m);
        var cash = 0m; var gross=0m; var refunds=0m;
        foreach (var b in bookings)
            foreach (var p in b.Payments.Where(p => DateOnly.FromDateTime(p.PaidAt) >= from && DateOnly.FromDateTime(p.PaidAt) <= to))
            { cash += p.SignedAmount; if(p.Kind==PaymentKind.Refund) refunds+=p.Amount; else gross+=p.Amount; values[Start(DateOnly.FromDateTime(p.PaidAt))] += p.SignedAmount; }
        foreach (var sale in sales.Where(s => !s.IsVoided && DateOnly.FromDateTime(s.SoldAt) >= from && DateOnly.FromDateTime(s.SoldAt) <= to))
        { cash += sale.Total; gross+=sale.Total; values[Start(DateOnly.FromDateTime(sale.SoldAt))] += sale.Total; }
        var points = buckets.Select(d => new AnalyticsPoint(d, unit == 1 ? Ar.Date(d) : unit == 7 ? Ar.Date(d) : d.ToString("MM/yyyy"), values[d])).ToList();
        var best = points.OrderByDescending(p => p.Value).FirstOrDefault();
        var groupCounts = new (string Name, ProductStatus[] Statuses, string Color)[]
        {
            ("متاحة", new[]{ProductStatus.Available}, "#1F7A4D"),
            ("محجوزة / جاهزة", new[]{ProductStatus.Reserved, ProductStatus.Ready}, "#23609F"),
            ("خارج المحل", new[]{ProductStatus.Rented}, "#203B53"),
            ("تجهيز وعناية", new[]{ProductStatus.Preparing, ProductStatus.Cleaning, ProductStatus.Maintenance, ProductStatus.Alteration}, "#E08A1E"),
            ("متأخرة", new[]{ProductStatus.Late}, "#B42318")
        };
        var eligible = products.Where(p => !p.IsArchived && p.Kind == ProductKind.Rental && p.Quantity > 0).ToList();
        var statuses = groupCounts.Select(g => (g.Name, Count: eligible.Count(p => g.Statuses.Contains(Availability.StatusOf(p, bookings, today))), g.Color)).Where(x => x.Count > 0).ToList();
        var total = statuses.Sum(x => x.Count);
        var statusRows = statuses.Select((x, i) => new AnalyticsStatus(x.Name, x.Count,
            i == statuses.Count - 1 ? 100m - statuses.Take(i).Sum(y => decimal.Round(y.Count * 100m / total, 1)) : decimal.Round(x.Count * 100m / total, 1), x.Color)).ToList();
        var selected = bookings.Where(b => b.Status != BookingStatus.Cancelled && b.PickupDate >= from && b.PickupDate <= to).ToList();
        var suitRows = selected.SelectMany(b => b.Items).GroupBy(i => i.ProductId).Select(g =>
        { var p = g.First().Product ?? products.FirstOrDefault(p => p.Id == g.Key); return p is null ? null : new AnalyticsSuit(p.Name, p.Code, p.Size, g.Count(), g.Sum(i => i.Price)); })
            .Where(x => x is not null).Select(x => x!).OrderByDescending(x => x.Count).ThenByDescending(x => x.Value).ThenBy(x => x.Name).Take(10).ToList();
        var cats = selected.SelectMany(b => b.Items).GroupBy(i => i.Product?.Category ?? products.FirstOrDefault(p => p.Id == i.ProductId)?.Category ?? "غير محدد")
            .Select(g => new AnalyticsCategory(g.Key, g.Sum(i => i.Price))).OrderByDescending(x => x.Value).ThenBy(x => x.Name).ToList();
        if (cats.Count > 7) cats = cats.Take(7).Append(new AnalyticsCategory("أخرى", cats.Skip(7).Sum(x => x.Value))).ToList();
        return new(from, to, grouping, cash, points, statusRows, total, suitRows, cats, gross, refunds, 0m);
    }
}
