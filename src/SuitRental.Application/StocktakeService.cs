using SuitRental.Domain;

namespace SuitRental.Application;

/// <summary>One line of a stocktake together with what the system holds right now.</summary>
public sealed record StocktakeLineData(StocktakeItem Item, int QuantityNow, int OutNow, ProductStatus Status, Booking? Booking);
public sealed record StocktakeDetail(Stocktake Stocktake, List<StocktakeLineData> Lines, int AddedSince);
/// <summary>How many lines posting a count lowered or raised.</summary>
public sealed record StocktakeResult(int Shortage, int Surplus);
public sealed record StocktakeOverview(int RentalProducts, int RetailProducts, Stocktake? Running, Stocktake? LastCompleted, int CompletedCount);
public sealed record StocktakeHistoryData(int Id, DateTime StartedAt, string StartedByName, StocktakeStatus Status,
    DateTime? CompletedAt, DateTime? CancelledAt, string CancelReason, string Notes, int LineCount,
    int DifferenceCount, int ShortageCount, int SurplusCount);

/// <summary>
/// A physical count of the shop. Starting one freezes what the system holds for every active
/// product, staff enter what is really there, and posting the count corrects the stock.
/// </summary>
public sealed class StocktakeService
{
    private const string Missing = "هذا الجرد غير موجود.";
    private const int MaxCount = 1_000_000;
    private readonly IDataStore _store;
    private readonly IClock _clock;

    public StocktakeService(IDataStore store, IClock clock) { _store = store; _clock = clock; }

    public Task<StocktakeOverview> OverviewAsync() { Authorization.Demand("ViewStocktake"); return _store.ReadAsync(s =>
    {
        var active = s.All<Product>().Where(p => !p.IsArchived).ToList();
        var stocktakes = s.All<Stocktake>();
        return new StocktakeOverview(active.Count(p => p.Kind == ProductKind.Rental), active.Count(p => p.Kind == ProductKind.Retail),
            stocktakes.FirstOrDefault(t => t.Status == StocktakeStatus.InProgress),
            stocktakes.Where(t => t.Status == StocktakeStatus.Completed).OrderByDescending(t => t.CompletedAt).FirstOrDefault(),
            stocktakes.Count(t => t.Status == StocktakeStatus.Completed));
    }); }

    /// <summary>Newest first. Every stocktake comes with its lines.</summary>
    public Task<List<Stocktake>> ListAsync() { Authorization.Demand("ViewStocktake"); return _store.ReadAsync(s =>
        s.All<Stocktake>().OrderByDescending(t => t.StartedAt).ThenByDescending(t => t.Id).ToList()); }

    /// <summary>Searches and pages stocktake history in the database. Lines are included for the history summary and report actions.</summary>
    public Task<PagedResult<StocktakeHistoryData>> ListHistoryPageAsync(string? search, int page, int pageSize = 25)
    {
        Authorization.Demand("ViewStocktake");
        var terms = Input.Searchable(search).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var numberText = Input.NormalizeDigits(search).Trim();
        if (numberText.StartsWith("J-", StringComparison.OrdinalIgnoreCase)) numberText = numberText[2..];
        var hasNumber = int.TryParse(numberText, out var number) && number > 0 && terms.Length == 1;
        return _store.ReadPageAsync(s =>
        {
            var stocktakes = s.Query<Stocktake>();
            foreach (var term in hasNumber ? Array.Empty<string>() : terms)
            {
                var shortage = term == Input.Searchable("نقص");
                var surplus = term == Input.Searchable("زيادة");
                var matching = term == Input.Searchable("مطابق");
                var completed = term == Input.Searchable("مكتمل");
                var cancelled = term == Input.Searchable("ملغي");
                var running = term == Input.Searchable("جاري");
                stocktakes = stocktakes.Where(t => Input.Searchable(t.StartedByName).Contains(term)
                    || Input.Searchable(t.Notes).Contains(term) || Input.Searchable(t.CancelReason).Contains(term)
                    || (shortage && t.Items.Any(i => i.CountedQuantity != null && i.CountedQuantity - (i.SystemQuantity - i.OutQuantity) < 0))
                    || (surplus && t.Items.Any(i => i.CountedQuantity != null && i.CountedQuantity - (i.SystemQuantity - i.OutQuantity) > 0))
                    || (matching && t.Status == StocktakeStatus.Completed && !t.Items.Any(i => i.CountedQuantity != null && i.CountedQuantity - (i.SystemQuantity - i.OutQuantity) != 0))
                    || (completed && t.Status == StocktakeStatus.Completed)
                    || (cancelled && t.Status == StocktakeStatus.Cancelled)
                    || (running && t.Status == StocktakeStatus.InProgress));
            }
            if (hasNumber)
                stocktakes = stocktakes.Where(t => t.Id == number);
            return stocktakes.OrderByDescending(t => t.StartedAt).ThenByDescending(t => t.Id)
                .Select(t => new StocktakeHistoryData(t.Id, t.StartedAt, t.StartedByName, t.Status, t.CompletedAt,
                    t.CancelledAt, t.CancelReason, t.Notes, t.Items.Count,
                    t.Items.Count(i => i.CountedQuantity != null && i.CountedQuantity - (i.SystemQuantity - i.OutQuantity) != 0),
                    t.Items.Count(i => i.CountedQuantity != null && i.CountedQuantity - (i.SystemQuantity - i.OutQuantity) < 0),
                    t.Items.Count(i => i.CountedQuantity != null && i.CountedQuantity - (i.SystemQuantity - i.OutQuantity) > 0)));
        }, page, pageSize);
    }

    public Task<StocktakeDetail> GetAsync(int id) { Authorization.Demand("ViewStocktake"); return _store.ReadAsync(s =>
    {
        var stocktake = s.Require<Stocktake>(id, Missing);
        var bookings = s.All<Booking>();
        var today = _clock.Today;
        var lines = stocktake.Items.OrderBy(i => i.ProductCategorySnapshot).ThenBy(i => i.ProductCodeSnapshot)
            .Select(i => i.Product is { } p
                ? new StocktakeLineData(i, p.Quantity, Out(p.Id, bookings), Availability.StatusOf(p, bookings, today),
                    p.Kind == ProductKind.Rental ? Availability.CurrentBooking(bookings, p.Id) : null)
                // The product cannot be deleted while a line points at it; this only guards a damaged file.
                : new StocktakeLineData(i, i.SystemQuantity, i.OutQuantity, ProductStatus.Archived, null)).ToList();
        var counted = stocktake.Items.Select(i => i.ProductId).ToHashSet();
        return new StocktakeDetail(stocktake, lines, s.All<Product>().Count(p => !p.IsArchived && !counted.Contains(p.Id)));
    }); }

    /// <summary>Freezes the recorded quantity of every product that is not archived. Only one count can be open.</summary>
    public async Task<int> StartAsync(string notes)
    {
        Authorization.Demand("PerformStocktake");
        // The id is read after the task completes: the store fills it while saving.
        var created = await _store.WriteAsync(s =>
        {
            if (s.All<Stocktake>().Any(t => t.Status == StocktakeStatus.InProgress))
                throw new RuleException("يوجد جرد جارٍ بالفعل. أكمله أو ألغِه قبل بدء جرد جديد.");
            var bookings = s.All<Booking>();
            var products = s.All<Product>().Where(p => !p.IsArchived).OrderBy(p => p.Category).ThenBy(p => p.Code).ToList();
            if (products.Count == 0) throw new RuleException("لا توجد قطع لجردها. أضف القطع إلى المخزون أولًا.");
            var stocktake = new Stocktake
            {
                StartedAt = _clock.Now, StartedByName = Authorization.Current?.FullName.Trim() ?? "",
                Notes = notes.Trim(), IsSample = products.All(p => p.IsSample)
            };
            foreach (var p in products)
                stocktake.Items.Add(new StocktakeItem
                {
                    ProductId = p.Id, Product = p, ProductNameSnapshot = p.Name, ProductCodeSnapshot = p.Code,
                    ProductCategorySnapshot = p.Category, ProductKindSnapshot = p.Kind,
                    SystemQuantity = p.Quantity, OutQuantity = Out(p.Id, bookings)
                });
            s.Add(stocktake);
            s.Log(_clock, ActivityKind.Inventory, $"بدء جرد {stocktake.Number} يشمل {products.Count} قطعة", stocktake.IsSample);
            return stocktake;
        });
        return created.Id;
    }

    /// <param name="counted">Units found in the shop; null marks the line as not counted.</param>
    public Task SetCountedAsync(int id, int productId, int? counted, string note) { Authorization.Demand("PerformStocktake"); return _store.WriteAsync(s =>
    {
        if (counted is < 0 or > MaxCount) throw new RuleException("العدد المعدود يجب أن يكون عددًا صحيحًا غير سالب.");
        var line = Line(Open(s, id), productId);
        var p = s.Require<Product>(productId, "القطعة غير موجودة.");
        // The number is compared with what the system held at the moment of counting.
        line.SystemQuantity = p.Quantity;
        line.OutQuantity = Out(p.Id, s.All<Booking>());
        line.CountedQuantity = counted;
        line.Note = note.Trim();
        return true;
    }); }

    /// <summary>Records every line nobody has counted yet as matching the system. Returns how many.</summary>
    public Task<int> MarkRemainingMatchingAsync(int id) { Authorization.Demand("PerformStocktake"); return _store.WriteAsync(s =>
    {
        var stocktake = Open(s, id);
        var bookings = s.All<Booking>();
        var marked = 0;
        foreach (var line in stocktake.Items.Where(i => i.CountedQuantity is null))
        {
            if (s.Find<Product>(line.ProductId) is not { } p) continue;
            line.SystemQuantity = p.Quantity;
            line.OutQuantity = Out(p.Id, bookings);
            line.CountedQuantity = line.ExpectedQuantity;
            marked++;
        }
        return marked;
    }); }

    /// <summary>
    /// Closes the count and moves each counted product to the number found in the shop.
    /// A line whose recorded quantity moved since it was counted has to be counted again, so a
    /// sale or a delivery made meanwhile is never mistaken for a difference.
    /// </summary>
    /// <param name="allowUncounted">Post the counted lines only and leave the rest as they are.</param>
    public Task<StocktakeResult> CompleteAsync(int id, bool allowUncounted) { Authorization.Demand("PerformStocktake"); return _store.WriteAsync(s =>
    {
        var stocktake = Open(s, id);
        var bookings = s.All<Booking>();
        foreach (var line in stocktake.Items.Where(i => i.CountedQuantity is not null))
        {
            var p = s.Find<Product>(line.ProductId);
            if (p is null || p.Quantity != line.SystemQuantity || Out(p.Id, bookings) != line.OutQuantity)
                throw new RuleException($"كمية «{line.ProductNameSnapshot}» تغيرت أثناء الجرد. أعد عدّها قبل الاعتماد.");
        }
        var uncounted = stocktake.Items.Count(i => i.CountedQuantity is null);
        if (uncounted > 0 && !allowUncounted)
            throw new RuleException($"بقي {uncounted} قطعة لم تُعدّ. أكمل العد، أو اختر اعتماد القطع المعدودة فقط.");

        // Everything is checked before anything changes, so a refusal never leaves half a count applied.
        foreach (var line in stocktake.Items)
        {
            if (line.Difference is not { } difference || difference == 0) continue;
            var p = s.Require<Product>(line.ProductId, "القطعة غير موجودة.");
            var after = p.Quantity + difference;
            // Same rule as the inventory editor: rental stock cannot drop below what open bookings hold.
            if (difference < 0 && p.Kind == ProductKind.Rental && after < Availability.PeakReserved(bookings, p.Id, _clock.Today, s.Settings().CleaningBufferDays))
                throw new RuleException($"لا يمكن اعتماد نقص «{p.Name}»: الكمية المتبقية أقل من المحجوز في الحجوزات القائمة. عدّل الحجز أولًا.");
            p.Quantity = after;
        }

        stocktake.Status = StocktakeStatus.Completed;
        stocktake.CompletedAt = _clock.Now;
        stocktake.CompletedByName = Authorization.Current?.FullName.Trim() ?? "";
        var result = new StocktakeResult(stocktake.Items.Count(i => i.Difference < 0), stocktake.Items.Count(i => i.Difference > 0));
        s.Log(_clock, ActivityKind.Inventory, result.Shortage + result.Surplus == 0
            ? $"اعتماد {stocktake.Number} — كل الكميات مطابقة"
            : $"اعتماد {stocktake.Number} — نقص {result.Shortage} · زيادة {result.Surplus}", stocktake.IsSample);
        return result;
    }); }

    /// <summary>Closes the count without touching any quantity.</summary>
    public Task CancelAsync(int id, string reason) { Authorization.Demand("PerformStocktake"); return _store.WriteAsync(s =>
    {
        var stocktake = Open(s, id);
        stocktake.Status = StocktakeStatus.Cancelled;
        stocktake.CancelledAt = _clock.Now;
        stocktake.CancelReason = reason.Trim();
        s.Log(_clock, ActivityKind.Inventory, $"إلغاء {stocktake.Number}{(stocktake.CancelReason.Length > 0 ? ": " + stocktake.CancelReason : "")}", stocktake.IsSample);
        return true;
    }); }

    /// <summary>The signed record of one count: differences first, then every line.</summary>
    public Task<ReportDocument> BuildReportAsync(int id) { Authorization.Demand("ViewStocktake"); return _store.ReadAsync(s =>
    {
        var stocktake = s.Require<Stocktake>(id, Missing);
        var lines = stocktake.Items.OrderBy(i => i.ProductCategorySnapshot).ThenBy(i => i.ProductCodeSnapshot).ToList();
        string[] headers = { "الكود", "القطعة", "التصنيف", "النوع", "المسجل", "خارج المحل", "المتوقع بالمحل", "المعدود", "الفرق", "ملاحظة" };
        Cell[] Row(StocktakeItem i) => new Cell[]
        {
            i.ProductCodeSnapshot, i.ProductNameSnapshot, i.ProductCategorySnapshot, Ar.Kind(i.ProductKindSnapshot),
            Cell.Count(i.SystemQuantity), Cell.Count(i.OutQuantity), Cell.Count(i.ExpectedQuantity),
            i.CountedQuantity is { } counted ? Cell.Count(counted) : new Cell("—"),
            i.Difference is { } difference ? Cell.Count(difference) : new Cell("—"),
            i.Note
        };
        string When(DateTime? at, string verb) => at is { } time ? $" · {verb} {Ar.DateTimeText(time)}" : "";
        int Count(Func<StocktakeItem, bool> where) => lines.Count(where);
        return new ReportDocument
        {
            Title = $"محضر {stocktake.Number}",
            Period = $"بدأ {Ar.DateTimeText(stocktake.StartedAt)}" + When(stocktake.CompletedAt, "اعتُمد") + When(stocktake.CancelledAt, "أُلغي") +
                     $" · {Ar.Status(stocktake.Status)}" + (stocktake.StartedByName.Length > 0 ? $" · بواسطة {stocktake.StartedByName}" : ""),
            Metrics =
            {
                new Metric("القطع", lines.Count.ToString()),
                new Metric("المعدود", Count(i => i.CountedQuantity is not null).ToString()),
                new Metric("مطابق", Count(i => i.Difference == 0).ToString()),
                new Metric("نقص", Count(i => i.Difference < 0).ToString(), "المعدود أقل من المتوقع"),
                new Metric("زيادة", Count(i => i.Difference > 0).ToString(), "المعدود أكثر من المتوقع"),
                new Metric("لم يُعدّ", Count(i => i.CountedQuantity is null).ToString())
            },
            Tables =
            {
                new ReportTable("الفروق بين المسجل والمعدود", headers,
                    lines.Where(i => i.Difference is { } d && d != 0).Select(Row).ToList(), "لا توجد فروق."),
                new ReportTable("كل قطع الجرد", headers, lines.Select(Row).ToList())
            }
        };
    }); }

    private static Stocktake Open(IDataSession s, int id)
    {
        var stocktake = s.Require<Stocktake>(id, Missing);
        if (stocktake.Status != StocktakeStatus.InProgress) throw new RuleException("هذا الجرد مكتمل أو ملغي ولا يقبل التعديل.");
        return stocktake;
    }

    private static StocktakeItem Line(Stocktake stocktake, int productId) =>
        stocktake.Items.FirstOrDefault(i => i.ProductId == productId) ?? throw new RuleException("هذه القطعة ليست ضمن الجرد.");

    /// <summary>Rental units that are with customers right now.</summary>
    private static int Out(int productId, IEnumerable<Booking> bookings) => bookings
        .Where(b => b.Status == BookingStatus.Delivered && !b.StockDeducted)
        .Sum(b => b.Items.Where(i => i.ProductId == productId && i.Quantity > 0).Sum(i => i.Quantity));
}
