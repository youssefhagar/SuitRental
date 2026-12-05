using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record ProductRow(Product Product, ProductStatus Status, Booking? Booking);

public enum RemoveOutcome { Deleted, Archived }
public enum InventoryAvailabilityFilter { Any, AvailableNow, InUse, NeedsCare, SoldOut, ForDates }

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

    public sealed record ProductPageItem(Product Product, ProductStatus Status, int? BookingId, string? BookingCustomer,
        DateOnly? BookingPickup, DateOnly? BookingReturn, BookingStatus? BookingStatus, bool AvailableForDates);

    public async Task<PagedResult<ProductPageItem>> ListPageAsync(string? search, string? category, string? size,
        ProductStatus? status, bool showArchived, InventoryAvailabilityFilter availability,
        DateOnly? fromDate, DateOnly? toDate, int bufferDays, DateOnly today, int page, int pageSize = 25)
    {
        Authorization.Demand("ViewInventory");
        var terms = Input.Searchable(search).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var result = await _store.ReadPageAsync(s =>
        {
            var products = s.Query<Product>();
            var bookings = s.Query<Booking>();
            if (!showArchived) products = products.Where(p => !p.IsArchived);
            if (!string.IsNullOrWhiteSpace(category) && category != "الكل") products = products.Where(p => p.Category == category);
            if (!string.IsNullOrWhiteSpace(size) && size != "الكل") products = products.Where(p => p.Size == size);
            foreach (var term in terms)
                products = products.Where(p => Input.Searchable(p.Name).Contains(term) || Input.Searchable(p.Code).Contains(term) ||
                    Input.Searchable(p.Model).Contains(term) || Input.Searchable(p.Color).Contains(term) ||
                    Input.Searchable(p.Category).Contains(term) || Input.Searchable(p.Size).Contains(term));

            var projected = from p in products.OrderBy(x => x.Category).ThenBy(x => x.Code).ThenBy(x => x.Id)
                let currentStatus = bookings.Where(b => b.Status != BookingStatus.Returned && b.Status != BookingStatus.Cancelled && b.Items.Any(i => i.ProductId == p.Id))
                    .OrderByDescending(b => b.Status == BookingStatus.Delivered).ThenBy(b => b.PickupDate).ThenBy(b => b.Id).Select(b => (BookingStatus?)b.Status).FirstOrDefault()
                let currentId = bookings.Where(b => b.Status != BookingStatus.Returned && b.Status != BookingStatus.Cancelled && b.Items.Any(i => i.ProductId == p.Id))
                    .OrderByDescending(b => b.Status == BookingStatus.Delivered).ThenBy(b => b.PickupDate).ThenBy(b => b.Id).Select(b => (int?)b.Id).FirstOrDefault()
                let currentCustomer = bookings.Where(b => b.Status != BookingStatus.Returned && b.Status != BookingStatus.Cancelled && b.Items.Any(i => i.ProductId == p.Id))
                    .OrderByDescending(b => b.Status == BookingStatus.Delivered).ThenBy(b => b.PickupDate).ThenBy(b => b.Id).Select(b => b.Customer == null ? null : b.Customer.FullName).FirstOrDefault()
                let currentPickup = bookings.Where(b => b.Status != BookingStatus.Returned && b.Status != BookingStatus.Cancelled && b.Items.Any(i => i.ProductId == p.Id))
                    .OrderByDescending(b => b.Status == BookingStatus.Delivered).ThenBy(b => b.PickupDate).ThenBy(b => b.Id).Select(b => (DateOnly?)b.PickupDate).FirstOrDefault()
                let currentReturn = bookings.Where(b => b.Status != BookingStatus.Returned && b.Status != BookingStatus.Cancelled && b.Items.Any(i => i.ProductId == p.Id))
                    .OrderByDescending(b => b.Status == BookingStatus.Delivered).ThenBy(b => b.PickupDate).ThenBy(b => b.Id).Select(b => (DateOnly?)b.ReturnDate).FirstOrDefault()
                let productStatus = p.IsArchived ? ProductStatus.Archived : p.Kind == ProductKind.Retail ? ProductStatus.Available :
                    currentStatus == BookingStatus.Delivered ?
                        (currentReturn < today ? ProductStatus.Late : ProductStatus.Rented) :
                    p.Care == CareState.Cleaning ? ProductStatus.Cleaning :
                    p.Care == CareState.Maintenance ? ProductStatus.Maintenance :
                    p.Care == CareState.Alteration ? ProductStatus.Alteration :
                    currentStatus == BookingStatus.Preparing ? ProductStatus.Preparing :
                    currentStatus == BookingStatus.Ready ? ProductStatus.Ready :
                    currentStatus == BookingStatus.Reserved && currentPickup <= today.AddDays(Availability.ReservedWindowDays) ? ProductStatus.Reserved :
                    p.Quantity < 1 ? ProductStatus.OutOfStock : ProductStatus.Available
                let availableForDates = fromDate != null && toDate != null && p.Kind == ProductKind.Rental && !p.IsArchived &&
                    (p.Care == CareState.None || fromDate > today) && p.Quantity >
                    (fromDate == null || toDate == null ? 0 : bookings.Where(b => b.Status != BookingStatus.Returned && b.Status != BookingStatus.Cancelled && !b.StockDeducted &&
                        b.Items.Any(i => i.ProductId == p.Id)).Select(b => b.PickupDate).Where(d => d >= fromDate && d <= toDate).Concat(new[] { fromDate.Value })
                        .Select(day => (int?)bookings.Where(b => b.Status != BookingStatus.Returned && b.Status != BookingStatus.Cancelled && !b.StockDeducted &&
                            b.PickupDate <= day && (b.Status == BookingStatus.Delivered && b.ReturnDate < today ? today : b.ReturnDate).AddDays(bufferDays) >= day)
                            .SelectMany(b => b.Items.Where(i => i.ProductId == p.Id).Select(i => i.Quantity)).Sum()).Max() ?? 0)
                where status == null || productStatus == status
                where availability == InventoryAvailabilityFilter.Any ||
                    availability == InventoryAvailabilityFilter.AvailableNow && productStatus == ProductStatus.Available ||
                    availability == InventoryAvailabilityFilter.InUse && (productStatus == ProductStatus.Reserved || productStatus == ProductStatus.Preparing || productStatus == ProductStatus.Ready || productStatus == ProductStatus.Rented || productStatus == ProductStatus.Late) ||
                    availability == InventoryAvailabilityFilter.NeedsCare && p.Care != CareState.None ||
                    availability == InventoryAvailabilityFilter.SoldOut && productStatus == ProductStatus.OutOfStock ||
                    availability == InventoryAvailabilityFilter.ForDates && availableForDates
                select new ProductPageItem(p, productStatus, currentId, currentCustomer, currentPickup, currentReturn, currentStatus, availableForDates);
            return projected;
        }, page, pageSize);
        return result;
    }

    public async Task<(IReadOnlyList<string> Categories, IReadOnlyList<string> Sizes)> FilterOptionsAsync()
    {
        Authorization.Demand("ViewInventory");
        var categories = await _store.ReadPageAsync(s => s.Query<Product>().Select(p => p.Category).Distinct().OrderBy(x => x), 1, 1000);
        var sizes = await _store.ReadPageAsync(s => s.Query<Product>().Select(p => p.Size).Distinct().OrderBy(x => x), 1, 1000);
        return (categories.Items.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray(), sizes.Items.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray());
    }

    public Task<PagedResult<Product>> CarePageAsync(int page, int pageSize = 25)
    {
        Authorization.Demand("ViewInventory");
        return _store.ReadPageAsync(s =>
        {
            var products = s.Query<Product>().Where(p => !p.IsArchived && p.Quantity > 0 && p.Care != CareState.None);
            var bookings = s.Query<Booking>();
            return products.Where(p => !bookings.Any(b => b.Status == BookingStatus.Delivered && b.Items.Any(i => i.ProductId == p.Id)))
                .OrderBy(p => p.Category).ThenBy(p => p.Name).ThenBy(p => p.Id);
        }, page, pageSize);
    }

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
