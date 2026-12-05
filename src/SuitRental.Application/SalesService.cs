using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record SaleLine(int ProductId, int Quantity, decimal UnitPrice);
public sealed record SalesPeriodTotals(decimal Today, decimal Month);

public sealed class SaleDraft
{
    public int? CustomerId { get; set; }
    public string CustomerName { get; set; } = "";
    public List<SaleLine> Lines { get; set; } = new();
    public decimal Discount { get; set; }
    public PaymentMethod Method { get; set; }
    public string Notes { get; set; } = "";
}

public sealed class SalesService
{
    private readonly IDataStore _store;
    private readonly IClock _clock;

    public SalesService(IDataStore store, IClock clock) { _store = store; _clock = clock; }

    public Task<List<Sale>> ListAsync() { Authorization.Demand("ViewSalesHistory"); return _store.ReadAsync(s => s.All<Sale>().OrderByDescending(x => x.SoldAt).ThenByDescending(x => x.Id).ToList()); }

    public Task<PagedResult<Sale>> ListPageAsync(string? search, int page, int pageSize = 25)
    {
        Authorization.Demand("ViewSalesHistory");
        var terms = Input.Searchable(search).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return _store.ReadPageAsync(s =>
        {
            var query = s.Query<Sale>();
            foreach (var term in terms)
            {
                var numberId = term.StartsWith("S-", StringComparison.OrdinalIgnoreCase) && int.TryParse(term.AsSpan(2), out var parsed) ? parsed : (int?)null;
                query = query.Where(x => Input.Searchable(x.CustomerName).Contains(term) || Input.Searchable(x.Notes).Contains(term) ||
                    x.Items.Any(i => i.Product != null && Input.Searchable(i.Product.Name).Contains(term)) || x.Id.ToString().Contains(term) ||
                    (numberId != null && x.Id == numberId));
            }
            return query.OrderByDescending(x => x.SoldAt).ThenByDescending(x => x.Id);
        }, page, pageSize);
    }

    public async Task<SalesPeriodTotals> PeriodTotalsAsync(DateOnly today)
    {
        Authorization.Demand("ViewSalesHistory");
        var monthStart = new DateTime(today.Year, today.Month, 1);
        var nextMonth = monthStart.AddMonths(1);
        var totals = await _store.ReadPageAsync(s => s.Query<Sale>().Where(x => !x.IsVoided && x.SoldAt >= monthStart && x.SoldAt < nextMonth)
            .GroupBy(_ => 1).Select(g => new SalesPeriodTotals(
                g.Where(x => x.SoldAt >= today.ToDateTime(TimeOnly.MinValue) && x.SoldAt < today.AddDays(1).ToDateTime(TimeOnly.MinValue))
                    .Select(x => Math.Max(0m, x.Items.Select(i => i.UnitPrice * i.Quantity).Sum() - x.Discount)).Sum(),
                g.Select(x => Math.Max(0m, x.Items.Select(i => i.UnitPrice * i.Quantity).Sum() - x.Discount)).Sum())), 1, 1);
        return totals.Items.FirstOrDefault() ?? new SalesPeriodTotals(0, 0);
    }

    public Task<List<Product>> SellableAsync() { Authorization.Demand("CreateSalesInvoice"); return _store.ReadAsync(s =>
        s.All<Product>().Where(p => !p.IsArchived && p.Quantity > 0 && p.SalePrice > 0).OrderBy(p => p.Name).ThenBy(p => p.Code).ToList()); }

    public async Task<int> CreateAsync(SaleDraft d)
    {
        Authorization.Demand("CreateSalesInvoice");
        if (d.Discount > 0) Authorization.Demand("ApplyDiscount");
        var sale = await _store.WriteAsync(s =>
        {
            if (d.Lines.Count == 0) throw new RuleException("أضف منتجًا واحدًا على الأقل.");
            if (d.Lines.Select(l => l.ProductId).Distinct().Count() != d.Lines.Count)
                throw new RuleException("تمت إضافة نفس المنتج أكثر من مرة.");
            var customer = d.CustomerId is int cid ? s.Require<Customer>(cid, "العميل غير موجود.") : null;
            var bookings = s.All<Booking>();
            var x = new Sale
            {
                SoldAt = _clock.Now, CustomerId = customer?.Id,
                CustomerName = customer?.FullName ?? d.CustomerName.Trim(),
                Method = d.Method, Notes = d.Notes.Trim()
            };
            var sold = new List<Product>();
            foreach (var line in d.Lines)
            {
                var p = s.Require<Product>(line.ProductId, "أحد المنتجات غير موجود.");
                if (p.IsArchived) throw new RuleException($"«{p.Name}» مؤرشف.");
                if (line.Quantity < 1) throw new RuleException("الكمية يجب أن تكون 1 على الأقل.");
                if (line.Quantity > p.Quantity) throw new RuleException($"المتاح من «{p.Name}» هو {p.Quantity} فقط.");
                if (line.UnitPrice <= 0) throw new RuleException($"حدد سعر بيع «{p.Name}».");
                if (p.Kind == ProductKind.Rental &&
                    p.Quantity - line.Quantity < Availability.PeakReserved(bookings, p.Id, _clock.Today, s.Settings().CleaningBufferDays))
                    throw new RuleException($"لا يمكن بيع هذه الكمية من «{p.Name}»: يوجد مخزون مخصص لحجوزات قائمة.");
                x.Items.Add(new SaleItem { ProductId = p.Id, Product = p, Quantity = line.Quantity, UnitPrice = Money.Round(line.UnitPrice) });
                sold.Add(p);
            }
            if (d.Discount < 0 || d.Discount > x.Subtotal) throw new RuleException("الخصم يجب أن يكون بين صفر وقيمة الفاتورة.");
            x.Discount = Money.Round(d.Discount);
            foreach (var item in x.Items) item.Product!.Quantity -= item.Quantity;
            x.IsSample = sold.All(p => p.IsSample) && (customer?.IsSample ?? true);
            s.Add(x);
            s.Log(_clock, ActivityKind.Sale, $"بيع بقيمة {Ar.Money(x.Total)}{(x.CustomerName.Length > 0 ? " — " + x.CustomerName : "")}", x.IsSample);
            return x;
        });
        return sale.Id;
    }

    /// <summary>Cancels a sale, returns the money and puts the stock back.</summary>
    public Task VoidAsync(int saleId) { Authorization.Demand("VoidSale"); return _store.WriteAsync(s =>
    {
        var x = s.Require<Sale>(saleId, "الفاتورة غير موجودة.");
        if (x.IsVoided) throw new RuleException("الفاتورة ملغاة بالفعل.");
        x.IsVoided = true;
        x.VoidedAt = _clock.Now;
        foreach (var item in x.Items)
            if (item.Product is { } p) p.Quantity += item.Quantity;
        s.Log(_clock, ActivityKind.Sale, $"إلغاء الفاتورة {x.Number} بقيمة {Ar.Money(x.Total)}", x.IsSample);
        return true;
    }); }
}
