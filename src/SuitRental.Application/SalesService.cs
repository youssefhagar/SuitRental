using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record SaleLine(int ProductId, int Quantity, decimal UnitPrice);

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
                if (p.Kind == ProductKind.Rental)
                {
                    var open = bookings.FirstOrDefault(b => b.IsOpen && b.Items.Any(i => i.ProductId == p.Id));
                    if (open is not null) throw new RuleException($"لا يمكن بيع «{p.Name}»: مرتبطة بالحجز {open.Number}.");
                }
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
