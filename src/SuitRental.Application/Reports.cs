using SuitRental.Domain;

namespace SuitRental.Application;

public enum ReportType { Bookings, Revenue, Demand, Customers, Inventory }

/// <summary>A report cell. Numbers stay numbers so Excel can add them up.</summary>
public sealed record Cell(string Text, decimal? Number = null)
{
    public static implicit operator Cell(string text) => new(text);
    public static Cell Count(int n) => new(n.ToString(), n);
    public static Cell Money(decimal m) => new(Ar.Money(m), m);
}

public sealed record Metric(string Label, string Value, string Hint = "");

public sealed record ReportTable(string Title, IReadOnlyList<string> Headers, List<Cell[]> Rows, string EmptyText = "لا توجد بيانات في هذه الفترة.");

public sealed class ReportDocument
{
    public string Title { get; init; } = "";
    public string Period { get; init; } = "";
    public List<Metric> Metrics { get; init; } = new();
    public List<ReportTable> Tables { get; init; } = new();
}

public sealed class ReportService
{
    private readonly IDataStore _store;
    private readonly IClock _clock;

    public ReportService(IDataStore store, IClock clock) { _store = store; _clock = clock; }

    public Task<ReportDocument> BuildAsync(ReportType type, DateOnly from, DateOnly to)
    {
        Authorization.Demand("ViewReports"); Authorization.Demand("ViewFinancialInformation");
        if (to < from) throw new RuleException("تاريخ النهاية يجب أن يكون بعد تاريخ البداية.");
        return _store.ReadAsync(s => type switch
        {
            ReportType.Bookings => Bookings(s, from, to),
            ReportType.Revenue => Revenue(s, from, to),
            ReportType.Demand => Demand(s, from, to),
            ReportType.Customers => Customers(s, from, to),
            _ => Inventory(s)
        });
    }

    private static string Period(DateOnly from, DateOnly to) => $"من {Ar.Date(from)} إلى {Ar.Date(to)}";
    private static bool Within(DateOnly d, DateOnly from, DateOnly to) => d >= from && d <= to;
    private static bool Within(DateTime d, DateOnly from, DateOnly to) => Within(DateOnly.FromDateTime(d), from, to);
    private static string Suits(Booking b) => string.Join("، ", b.Items.Select(i => $"{i.Product?.Name} ({i.Product?.Code})"));

    private static readonly string[] BookingHeaders = { "رقم الحجز", "العميل", "الهاتف", "الاستلام", "الإرجاع", "القطع", "الحالة", "الإجمالي", "المتبقي" };

    private Cell[] BookingRow(Booking b) => new Cell[]
    {
        b.Number, b.Customer?.FullName ?? "", b.Customer?.Phone ?? "", Ar.Date(b.PickupDate), Ar.Date(b.ReturnDate),
        Suits(b), Ar.Status(b, _clock.Today), Cell.Money(b.Total), Cell.Money(b.Remaining)
    };

    /// <summary>Period figures use the pickup date. Upcoming and late lists describe today.</summary>
    private ReportDocument Bookings(IDataSession s, DateOnly from, DateOnly to)
    {
        var today = _clock.Today;
        var all = s.All<Booking>();
        var inPeriod = all.Where(b => Within(b.PickupDate, from, to)).OrderBy(b => b.PickupDate).ToList();
        var live = inPeriod.Where(b => b.Status != BookingStatus.Cancelled).ToList();
        var cancelled = inPeriod.Where(b => b.Status == BookingStatus.Cancelled).ToList();
        // The shop's week runs Saturday to Friday.
        var weekEnd = today.AddDays(((int)DayOfWeek.Friday - (int)today.DayOfWeek + 7) % 7);
        var upcoming = all.Where(b => b.IsOpen && b.Status != BookingStatus.Delivered && Within(b.PickupDate, today, weekEnd)).OrderBy(b => b.PickupDate).ToList();
        var late = all.Where(b => b.IsLate(today)).OrderBy(b => b.PickupDate).ToList();
        var byDay = live.GroupBy(b => b.PickupDate.DayOfWeek).OrderByDescending(g => g.Count())
            .Select(g => new Cell[] { Ar.DayName(g.Key), Cell.Count(g.Count()), Cell.Count(g.Sum(b => b.Items.Sum(i => i.Quantity))) }).ToList();

        return new ReportDocument
        {
            Title = "تقرير الحجوزات", Period = Period(from, to),
            Metrics =
            {
                new("حجوزات الفترة", inPeriod.Count.ToString(), "حسب تاريخ الاستلام"),
                new("حجوزات اليوم", upcoming.Count(b => b.PickupDate == today).ToString()),
                new("حتى نهاية الأسبوع", upcoming.Count.ToString()),
                new("ملغاة", cancelled.Count.ToString()),
                new("متأخرة الآن", late.Count.ToString())
            },
            Tables =
            {
                new("الحجوزات القادمة (اليوم وحتى الجمعة)", BookingHeaders, upcoming.Select(BookingRow).ToList(), "لا توجد استلامات قادمة هذا الأسبوع."),
                new("الحجوزات المتأخرة في الاستلام أو الإرجاع", BookingHeaders, late.Select(BookingRow).ToList(), "لا توجد حجوزات متأخرة."),
                new("الحجوزات الملغاة وأسبابها", new[] { "رقم الحجز", "العميل", "الاستلام", "تاريخ الإلغاء", "السبب", "المبلغ المحتفظ به" },
                    cancelled.Select(b => new Cell[] { b.Number, b.Customer?.FullName ?? "", Ar.Date(b.PickupDate),
                        b.CancelledAt is { } c ? Ar.Date(c) : "", b.CancelReason, Cell.Money(b.Collected) }).ToList()),
                new("أيام الذروة", new[] { "اليوم", "عدد الحجوزات", "عدد القطع" }, byDay),
                new("كل حجوزات الفترة", BookingHeaders, inPeriod.Select(BookingRow).ToList())
            }
        };
    }

    /// <summary>Keeps booked value (by pickup date) apart from cash movement (by payment date).</summary>
    private ReportDocument Revenue(IDataSession s, DateOnly from, DateOnly to)
    {
        var bookings = s.All<Booking>();
        var booked = bookings.Where(b => b.Status != BookingStatus.Cancelled && Within(b.PickupDate, from, to)).ToList();
        var payments = bookings.SelectMany(b => b.Payments.Select(p => (Booking: b, Payment: p)))
            .Where(x => Within(x.Payment.PaidAt, from, to)).OrderBy(x => x.Payment.PaidAt).ToList();
        var sales = s.All<Sale>().Where(x => !x.IsVoided && Within(x.SoldAt, from, to)).ToList();
        var deposits = payments.Where(x => x.Payment.Kind == PaymentKind.Deposit).Sum(x => x.Payment.Amount);
        var others = payments.Where(x => x.Payment.Kind == PaymentKind.Payment).Sum(x => x.Payment.Amount);
        var refunds = payments.Where(x => x.Payment.Kind == PaymentKind.Refund).Sum(x => x.Payment.Amount);
        var salesTotal = sales.Sum(x => x.Total);
        var owing = bookings.Where(b => b.Remaining > 0).OrderBy(b => b.PickupDate).ToList();

        var daily = payments.Select(x => (Day: DateOnly.FromDateTime(x.Payment.PaidAt), Rent: x.Payment.SignedAmount, Sale: 0m))
            .Concat(sales.Select(x => (Day: DateOnly.FromDateTime(x.SoldAt), Rent: 0m, Sale: x.Total)))
            .GroupBy(x => x.Day).OrderBy(g => g.Key)
            .Select(g => new Cell[] { Ar.Date(g.Key), Cell.Money(g.Sum(x => x.Rent)), Cell.Money(g.Sum(x => x.Sale)), Cell.Money(g.Sum(x => x.Rent + x.Sale)) })
            .ToList();

        return new ReportDocument
        {
            Title = "تقرير الإيرادات والتحصيل", Period = Period(from, to),
            Metrics =
            {
                new("قيمة حجوزات الفترة", Ar.Money(booked.Sum(b => b.Total)), "قيمة دفترية، وليست نقدية"),
                new("عربون محصل", Ar.Money(deposits), "حسب تاريخ الدفع"),
                new("دفعات أخرى", Ar.Money(others)),
                new("مبالغ مردودة", Ar.Money(refunds)),
                new("مبيعات", Ar.Money(salesTotal)),
                new("صافي النقدية الداخلة", Ar.Money(deposits + others - refunds + salesTotal), "العربون + الدفعات − المردود + المبيعات"),
                new("متبقٍ على العملاء الآن", Ar.Money(owing.Sum(b => b.Remaining)), "كل الحجوزات")
            },
            Tables =
            {
                new("النقدية الداخلة يوميًا", new[] { "اليوم", "من الإيجار (صافي)", "من المبيعات", "الإجمالي" }, daily),
                new("حركة المدفوعات", new[] { "التاريخ", "رقم الحجز", "العميل", "النوع", "الطريقة", "المبلغ" },
                    payments.Select(x => new Cell[] { Ar.DateTimeText(x.Payment.PaidAt), x.Booking.Number, x.Booking.Customer?.FullName ?? "",
                        Ar.Kind(x.Payment.Kind), Ar.Method(x.Payment.Method), Cell.Money(x.Payment.SignedAmount) }).ToList()),
                new("المبالغ المتبقية على العملاء", BookingHeaders, owing.Select(BookingRow).ToList(), "لا توجد مبالغ مستحقة.")
            }
        };
    }

    private ReportDocument Demand(IDataSession s, DateOnly from, DateOnly to)
    {
        var lines = s.All<Booking>().Where(b => b.Status != BookingStatus.Cancelled && Within(b.PickupDate, from, to))
            .SelectMany(b => b.Items).ToList();
        var suits = s.All<Product>().Where(p => p.Kind == ProductKind.Rental && !p.IsArchived && p.Quantity > 0).ToList();
        var counts = lines.GroupBy(i => i.ProductId).ToDictionary(g => g.Key, g => (Count: g.Sum(i => i.Quantity), Value: g.Sum(i => i.Price * i.Quantity)));

        var ranked = lines.Where(i => i.Product is not null).GroupBy(i => i.ProductId)
            .OrderByDescending(g => g.Sum(i => i.Quantity)).ThenByDescending(g => g.Sum(i => i.Price * i.Quantity))
            .Select(g => { var p = g.First().Product!; return new Cell[] { p.Code, p.Name, p.Model, p.Size, Cell.Count(g.Sum(i => i.Quantity)), Cell.Money(g.Sum(i => i.Price * i.Quantity)) }; }).ToList();
        var models = lines.Where(i => i.Product is not null)
            .GroupBy(i => (Model: ModelOf(i.Product!), i.Product!.Size))
            .OrderByDescending(g => g.Sum(i => i.Quantity))
            .Select(g => new Cell[] { g.Key.Model, g.Key.Size, Cell.Count(g.Sum(i => i.Quantity)), Cell.Money(g.Sum(i => i.Price * i.Quantity)) }).ToList();
        var slow = suits.Select(p => (p, n: counts.TryGetValue(p.Id, out var c) ? c.Count : 0))
            .Where(x => x.n <= 1).OrderBy(x => x.n).ThenBy(x => x.p.Code)
            .Select(x => new Cell[] { x.p.Code, x.p.Name, ModelOf(x.p), x.p.Size, Cell.Count(x.n) }).ToList();

        return new ReportDocument
        {
            Title = "تقرير البدل الأكثر طلبًا", Period = Period(from, to),
            Metrics =
            {
                new("مرات التأجير", lines.Count.ToString()),
                new("قطع تم تأجيرها", counts.Count.ToString()),
                new("بدل راكدة", slow.Count.ToString(), "حجزت مرة أو لم تحجز")
            },
            Tables =
            {
                new("القطع الأكثر تأجيرًا", new[] { "الكود", "القطعة", "الموديل", "المقاس", "مرات التأجير", "قيمة الإيجار" }, ranked),
                new("حسب الموديل والمقاس", new[] { "الموديل", "المقاس", "مرات التأجير", "قيمة الإيجار" }, models),
                new("البدل الراكدة قليلة الحجز", new[] { "الكود", "القطعة", "الموديل", "المقاس", "مرات التأجير" }, slow, "لا توجد بدل راكدة.")
            }
        };
    }

    private static string ModelOf(Product p) => string.IsNullOrWhiteSpace(p.Model) ? p.Name : p.Model;

    private ReportDocument Customers(IDataSession s, DateOnly from, DateOnly to)
    {
        var bookings = s.All<Booking>().Where(b => b.Status != BookingStatus.Cancelled && b.Customer is not null).ToList();
        var period = bookings.Where(b => Within(b.PickupDate, from, to)).ToList();
        var frequent = period.GroupBy(b => b.CustomerId).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Sum(b => b.Total))
            .Select(g => { var c = g.First().Customer!; return new Cell[] { c.FullName, c.Phone, Cell.Count(g.Count()), Cell.Money(g.Sum(b => b.Total)), Ar.Date(g.Max(b => b.PickupDate)) }; }).ToList();
        var debtors = bookings.Where(b => b.Remaining > 0).GroupBy(b => b.CustomerId).OrderByDescending(g => g.Sum(b => b.Remaining))
            .Select(g => { var c = g.First().Customer!; return new Cell[] { c.FullName, c.Phone, Cell.Count(g.Count()), Cell.Money(g.Sum(b => b.Remaining)) }; }).ToList();
        string M(decimal? v) => v is { } x ? Ar.Number(x) : "—";
        var measures = period.Select(b => b.CustomerId).Distinct()
            .Select(id => period.First(b => b.CustomerId == id).Customer!).OrderBy(c => c.FullName)
            .Select(c => { var m = c.LatestMeasurement; return new Cell[] { c.FullName, M(m?.Shoulder), M(m?.Chest), M(m?.Waist), M(m?.JacketLength), M(m?.SleeveLength), m is null ? "—" : Ar.Date(m.TakenAt) }; }).ToList();

        return new ReportDocument
        {
            Title = "تقرير العملاء وسجلهم", Period = Period(from, to),
            Metrics =
            {
                new("عملاء حجزوا في الفترة", frequent.Count.ToString()),
                new("إجمالي العملاء", s.All<Customer>().Count.ToString()),
                new("عملاء عليهم مبالغ", debtors.Count.ToString()),
                new("إجمالي المستحق", Ar.Money(bookings.Sum(b => b.Remaining)))
            },
            Tables =
            {
                new("العملاء الأكثر حجزًا وتعاملًا", new[] { "العميل", "الهاتف", "عدد الحجوزات", "إجمالي التعامل", "آخر استلام" }, frequent),
                new("عملاء لديهم مبالغ مستحقة", new[] { "العميل", "الهاتف", "حجوزات غير مسددة", "المتبقي" }, debtors, "لا توجد مبالغ مستحقة."),
                new("سجل التأجير", BookingHeaders, period.OrderBy(b => b.Customer!.FullName).ThenBy(b => b.PickupDate).Select(BookingRow).ToList()),
                new("المقاسات المسجلة (سم)", new[] { "العميل", "الكتف", "الصدر", "الخصر", "الطول", "الأكمام", "تاريخ القياس" }, measures)
            }
        };
    }

    private ReportDocument Inventory(IDataSession s)
    {
        var today = _clock.Today;
        var bookings = s.All<Booking>();
        var rows = s.All<Product>().Where(p => !p.IsArchived).OrderBy(p => p.Category).ThenBy(p => p.Code)
            .Select(p => (P: p, Status: Availability.StatusOf(p, bookings, today))).ToList();
        var suits = rows.Where(r => r.P.Kind == ProductKind.Rental && r.P.Quantity > 0).ToList();
        var available = suits.Where(r => r.Status == ProductStatus.Available).ToList();
        var busy = suits.Where(r => r.Status is ProductStatus.Reserved or ProductStatus.Preparing or ProductStatus.Ready or ProductStatus.Rented or ProductStatus.Late).ToList();
        var care = suits.Where(r => r.P.Care != CareState.None).ToList();
        var retail = rows.Where(r => r.P.Kind == ProductKind.Retail).ToList();
        string[] headers = { "الكود", "القطعة", "التصنيف", "المقاس", "اللون", "الحالة", "سعر الإيجار" };
        Cell[] Row((Product P, ProductStatus Status) r) => new Cell[] { r.P.Code, r.P.Name, r.P.Category, r.P.Size, r.P.Color, Ar.Status(r.Status), Cell.Money(r.P.RentalPrice) };

        return new ReportDocument
        {
            Title = "تقرير حالة البدل والمخزون", Period = $"الوضع حتى {Ar.Date(today)}",
            Metrics =
            {
                new("قطع الإيجار", suits.Count.ToString()),
                new("متاحة فورًا", available.Count.ToString()),
                new("محجوزة أو قيد التجهيز", busy.Count(r => r.Status is not (ProductStatus.Rented or ProductStatus.Late)).ToString()),
                new("خارج المحل", busy.Count(r => r.Status is ProductStatus.Rented or ProductStatus.Late).ToString()),
                new("تنظيف / صيانة / تعديل", care.Count.ToString())
            },
            Tables =
            {
                new("المتاحة فورًا للتأجير", headers, available.Select(Row).ToList(), "لا توجد قطع متاحة الآن."),
                new("المحجوزة أو المؤجرة حاليًا", headers, busy.Select(Row).ToList(), "لا توجد قطع محجوزة."),
                new("تحتاج تنظيف أو صيانة أو تعديل", new[] { "الكود", "القطعة", "المقاس", "المطلوب" },
                    care.Select(r => new Cell[] { r.P.Code, r.P.Name, r.P.Size, Ar.Care(r.P.Care) }).ToList(), "كل القطع سليمة."),
                new("منتجات البيع", new[] { "الكود", "المنتج", "التصنيف", "المقاس", "الكمية", "سعر البيع" },
                    retail.Select(r => new Cell[] { r.P.Code, r.P.Name, r.P.Category, r.P.Size, Cell.Count(r.P.Quantity), Cell.Money(r.P.SalePrice) }).ToList(), "لا توجد منتجات بيع.")
            }
        };
    }
}
