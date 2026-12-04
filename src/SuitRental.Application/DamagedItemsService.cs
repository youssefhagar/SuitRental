using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record DamagedItemRow(DamagedItem Item, int UsableQuantity);

/// <summary>Moves one physical unit between usable and damaged stock atomically.</summary>
public sealed class DamagedItemsService
{
    private readonly IDataStore _store;
    private readonly IClock _clock;

    public DamagedItemsService(IDataStore store, IClock clock) { _store = store; _clock = clock; }

    public Task<List<DamagedItemRow>> ListAsync() { Authorization.Demand("ViewInventory"); return _store.ReadAsync(s =>
    {
        var products = s.All<Product>().ToDictionary(p => p.Id);
        return s.All<DamagedItem>().OrderByDescending(x => x.DamagedAt)
            .Select(x => new DamagedItemRow(x, products.GetValueOrDefault(x.ProductId)?.Quantity ?? 0)).ToList();
    }); }

    public Task RegisterAsync(int productId, string reason, string notes) { Authorization.Demand("ManageItemStatus"); return _store.WriteAsync(s =>
    {
        var p = s.Require<Product>(productId, "اختر منتجًا صحيحًا من المخزون.");
        if (p.Kind != ProductKind.Rental || p.IsArchived) throw new RuleException("لا يمكن تسجيل ضرر لمنتج بيع أو منتج مؤرشف.");
        if (p.Care != CareState.None) throw new RuleException("لا يمكن تسجيل هذه القطعة حاليًا لأنها تحت التجهيز أو الرعاية.");
        if (string.IsNullOrWhiteSpace(reason)) throw new RuleException("اكتب سبب الضرر.");
        if (p.Quantity < 1) throw new RuleException("لا توجد كمية متاحة من هذه القطعة للتسجيل في الهوالك.");
        var bookings = s.All<Booking>();
        var peakReserved = Availability.PeakReserved(bookings, p.Id, _clock.Today, s.Settings().CleaningBufferDays);
        var eligible = p.Quantity - peakReserved;
        if (eligible < 1)
        {
            if (peakReserved >= p.Quantity)
                throw new RuleException("لا يمكن تسجيل هذه القطعة كتالفة لأنها مرتبطة بحجز قائم.");
            throw new RuleException("لا يمكن تسجيل هذه القطعة حاليًا لعدم توافر وحدة صالحة.");
        }
        p.Quantity--;
        var item = new DamagedItem { ProductId = p.Id, Product = p, DamagedAt = _clock.Now,
            Reason = reason.Trim(), Notes = notes.Trim(), Status = DamagedItemStatus.AwaitingRepair };
        s.Add(item);
        s.Log(_clock, ActivityKind.Inventory, $"تسجيل قطعة تالفة: «{p.Name}» ({p.Code}) — {reason.Trim()}");
        return true;
    }); }

    public Task ReturnRepairedAsync(int id) { Authorization.Demand("ManageItemStatus"); return _store.WriteAsync(s =>
    {
        var item = s.Require<DamagedItem>(id, "سجل القطعة التالفة غير موجود.");
        if (item.Status != DamagedItemStatus.AwaitingRepair) throw new RuleException("تمت إعادة هذه القطعة إلى المخزون بالفعل.");
        var p = s.Require<Product>(item.ProductId, "المنتج المرتبط بسجل التلف غير موجود.");
        if (p.Kind != ProductKind.Rental) throw new RuleException("لا يمكن إعادة هذا المنتج إلى مخزون الإيجار.");
        item.Status = DamagedItemStatus.RepairedAndReturned;
        item.ReturnedAt = _clock.Now;
        p.Quantity++;
        if (p.Care == CareState.Maintenance && !s.All<DamagedItem>().Any(x => x.Id != item.Id && x.ProductId == p.Id && x.Status == DamagedItemStatus.AwaitingRepair))
            p.Care = CareState.None;
        s.Log(_clock, ActivityKind.Inventory, $"إعادة قطعة مُصلحة للمخزون: «{p.Name}» ({p.Code})");
        return true;
    }); }
}
