using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record ProductRow(Product Product, ProductStatus Status, Booking? Booking);

public enum RemoveOutcome { Deleted, Archived }

public sealed class InventoryService
{
    private const string Missing = "القطعة غير موجودة.";
    private readonly IDataStore _store;
    private readonly IClock _clock;
    private readonly IImageStore _images;

    public InventoryService(IDataStore store, IClock clock, IImageStore images)
    {
        _store = store; _clock = clock; _images = images;
    }

    public Task<List<ProductRow>> ListAsync() { Authorization.Demand("ViewInventory"); return _store.ReadAsync(s =>
    {
        var bookings = s.All<Booking>();
        var today = _clock.Today;
        return s.All<Product>()
            .OrderBy(p => p.Category).ThenBy(p => p.Code)
            .Select(p =>
            {
                var status = Availability.StatusOf(p, bookings, today);
                return new ProductRow(p, status, p.Kind == ProductKind.Rental ? Availability.CurrentBooking(bookings, p.Id) : null);
            })
            .ToList();
    }); }

    public Task<string> SuggestCodeAsync(ProductKind kind) { Authorization.Demand("ViewInventory"); return _store.ReadAsync(s =>
    {
        var prefix = kind == ProductKind.Rental ? "SR-" : "RT-";
        var codes = s.All<Product>().Select(p => p.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int n = 1;
        while (codes.Contains($"{prefix}{n:000}")) n++;
        return $"{prefix}{n:000}";
    }); }

    /// <param name="newImagePath">A file picked by the user, or null to keep the current image.</param>
    public async Task<int> SaveAsync(Product input, string? newImagePath = null, bool removeImage = false)
    {
        Authorization.Demand(input.Id == 0 ? "AddClothing" : "EditClothing");
        string? imported = newImagePath is null ? null : _images.Import(newImagePath);
        string? obsolete = null;
        try
        {
            var saved = await _store.WriteAsync(s =>
            {
                Validate(s, input, _clock.Today);
                var isNew = input.Id == 0;
                var p = isNew ? new Product { CreatedAt = _clock.Now } : s.Require<Product>(input.Id, Missing);

                if (!isNew && p.Kind != input.Kind && (IsReferenced(s, p.Id) || InOpenStocktake(s, p.Id)))
                    throw new RuleException("لا يمكن تغيير نوع قطعة لها حجوزات أو مبيعات أو جرد سابق.");

                p.Kind = input.Kind;
                p.Code = input.Code.Trim();
                p.Name = input.Name.Trim();
                p.Category = input.Category.Trim();
                p.Model = input.Model.Trim();
                p.Size = input.Size.Trim();
                p.Color = input.Color.Trim();
                p.RentalPrice = input.Kind == ProductKind.Rental ? Money.Round(input.RentalPrice) : 0;
                p.SalePrice = Money.Round(input.SalePrice);
                p.PurchaseCost = Money.Round(input.PurchaseCost);
                p.Quantity = input.Quantity;
                p.Condition = input.Condition;
                p.Care = input.Kind == ProductKind.Rental ? input.Care : CareState.None;
                p.Notes = input.Notes.Trim();

                if (imported is not null) { obsolete = p.ImageFile; p.ImageFile = imported; }
                else if (removeImage) { obsolete = p.ImageFile; p.ImageFile = null; }

                if (isNew) s.Add(p);
                s.Log(_clock, ActivityKind.Inventory, $"{(isNew ? "إضافة" : "تعديل")} «{p.Name}» ({p.Code})", p.IsSample);
                return p;
            });
            // Old files are removed only after the database no longer points at them.
            _images.Delete(obsolete);
            return saved.Id;
        }
        catch
        {
            _images.Delete(imported);
            throw;
        }
    }

    private static void Validate(IDataSession s, Product p, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(p.Name)) throw new RuleException("اكتب اسم القطعة.");
        if (string.IsNullOrWhiteSpace(p.Code)) throw new RuleException("اكتب كود القطعة.");
        if (string.IsNullOrWhiteSpace(p.Category)) throw new RuleException("اختر التصنيف أو اكتبه.");
        if (p.RentalPrice < 0 || p.SalePrice < 0 || p.PurchaseCost < 0 || p.Quantity < 0)
            throw new RuleException("الأسعار والكميات لا يمكن أن تكون سالبة.");
        if (p.Kind == ProductKind.Rental && p.RentalPrice <= 0) throw new RuleException("حدد سعر الإيجار.");
        if (p.Kind == ProductKind.Retail && p.SalePrice <= 0) throw new RuleException("حدد سعر البيع.");
        if (s.All<Product>().Any(o => o.Id != p.Id && string.Equals(o.Code, p.Code.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new RuleException($"الكود «{p.Code.Trim()}» مستخدم لقطعة أخرى.");
        if (p.Id > 0 && p.Kind == ProductKind.Rental && s.Find<Product>(p.Id) is { } existing &&
            p.Quantity < Availability.PeakReserved(s.All<Booking>(), p.Id, today, s.Settings().CleaningBufferDays))
            throw new RuleException("لا يمكن خفض الكمية إلى أقل من الكمية المحجوزة خلال الفترات القائمة.");
    }

    private static bool IsReferenced(IDataSession s, int productId) =>
        s.All<Booking>().Any(b => b.Items.Any(i => i.ProductId == productId)) ||
        s.All<Sale>().Any(x => x.Items.Any(i => i.ProductId == productId)) ||
        s.All<DamagedItem>().Any(x => x.ProductId == productId) ||
        s.All<Stocktake>().Any(t => t.Items.Any(i => i.ProductId == productId));

    /// <summary>Stock changes must not be made behind a count that is still open.</summary>
    private static bool InOpenStocktake(IDataSession s, int productId) =>
        s.All<Stocktake>().Any(t => t.Status == StocktakeStatus.InProgress && t.Items.Any(i => i.ProductId == productId));

    /// <summary>Deletes a never-used product; archives one that appears in history.</summary>
    public async Task<RemoveOutcome> RemoveAsync(int id)
    {
        Authorization.Demand("DeleteClothing");
        string? image = null;
        var outcome = await _store.WriteAsync(s =>
        {
            var p = s.Require<Product>(id, Missing);
            if (InOpenStocktake(s, id)) throw new RuleException("القطعة ضمن جرد جارٍ. أكمل الجرد أو ألغِه قبل الحذف أو الأرشفة.");
            var open = s.All<Booking>().FirstOrDefault(b => b.IsOpen && b.Items.Any(i => i.ProductId == id));
            if (open is not null) throw new RuleException($"القطعة مرتبطة بالحجز {open.Number}. أنهِ الحجز أو ألغِه أولًا.");
            if (IsReferenced(s, id))
            {
                p.IsArchived = true;
                s.Log(_clock, ActivityKind.Inventory, $"أرشفة «{p.Name}» ({p.Code})", p.IsSample);
                return RemoveOutcome.Archived;
            }
            image = p.ImageFile;
            s.Remove(p);
            s.Log(_clock, ActivityKind.Inventory, $"حذف «{p.Name}» ({p.Code})", p.IsSample);
            return RemoveOutcome.Deleted;
        });
        _images.Delete(image);
        return outcome;
    }

    public Task RestoreAsync(int id) { Authorization.Demand("DeleteClothing"); return _store.WriteAsync(s =>
    {
        var p = s.Require<Product>(id, Missing);
        p.IsArchived = false;
        s.Log(_clock, ActivityKind.Inventory, $"استعادة «{p.Name}» من الأرشيف", p.IsSample);
        return true;
    }); }

    public Task SetCareAsync(int id, CareState care) { Authorization.Demand("ManageItemStatus"); return _store.WriteAsync(s =>
    {
        var p = s.Require<Product>(id, Missing);
        if (p.Kind != ProductKind.Rental) throw new RuleException("حالات التنظيف والصيانة لقطع الإيجار فقط.");
        if (s.All<Booking>().Any(b => b.Status == BookingStatus.Delivered && b.Items.Any(i => i.ProductId == id)))
            throw new RuleException("القطعة مع العميل حاليًا. سجّل استرجاعها أولًا.");
        p.Care = care;
        s.Log(_clock, ActivityKind.Inventory, $"«{p.Name}» ({p.Code}): {Ar.Care(care)}", p.IsSample);
        return true;
    }); }
}
