using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record OutfitComponentInput(int ProductId, bool IsRequired, int DisplayOrder);
public sealed class OutfitDraft
{
    public int? Id { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public OutfitPricingMode PricingMode { get; init; }
    public decimal? FixedPrice { get; init; }
    public bool IsActive { get; init; } = true;
    public IReadOnlyList<OutfitComponentInput> Components { get; init; } = [];
}
public sealed record OutfitRow(ReadyMadeOutfit Outfit, decimal Price, string? ImagePath);

public sealed class ReadyMadeOutfitService
{
    private readonly IDataStore _store;
    private readonly IClock _clock;
    private readonly IImageStore _images;
    public ReadyMadeOutfitService(IDataStore store, IClock clock, IImageStore images) { _store=store; _clock=clock; _images=images; }

    public Task<List<OutfitRow>> ListAsync(string search="", bool? active=null)
    {
        Authorization.Demand("ViewOutfits");
        return _store.ReadAsync(s=>s.All<ReadyMadeOutfit>().Where(o=>(active is null || o.IsActive==active) &&
            (string.IsNullOrWhiteSpace(search) || o.Name.Contains(search.Trim(),StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(o=>o.Name).Select(o=>new OutfitRow(o,CalculatePrice(o,s.All<Product>()),_images.Resolve(o.ImageFile))).ToList());
    }
    public Task<ReadyMadeOutfit> GetAsync(int id) { Authorization.Demand("ViewOutfits"); return _store.ReadAsync(s=>s.Require<ReadyMadeOutfit>(id,"الطقم غير موجود.")); }
    public Task<List<Product>> SearchProductsAsync(string search="") { Authorization.Demand("ViewInventory"); return _store.ReadAsync(s=>s.All<Product>().Where(p=>p.Kind==ProductKind.Rental && !p.IsArchived && p.Quantity>0 && (string.IsNullOrWhiteSpace(search)||$"{p.Name} {p.Code} {p.Category} {p.Size}".Contains(search.Trim(),StringComparison.CurrentCultureIgnoreCase))).OrderBy(p=>p.Name).Take(100).ToList()); }
    public async Task<int> SaveAsync(OutfitDraft d, string? newImagePath)
    {
        Authorization.Demand("ManageOutfits");
        var name=d.Name.Trim(); var description=d.Description.Trim();
        if(name.Length is <1 or >100) throw new RuleException("اسم الطقم مطلوب (حتى 100 حرف).");
        if(description.Length>500) throw new RuleException("الوصف أطول من المسموح.");
        if(d.Components.Count==0) throw new RuleException("أضف قطعة واحدة على الأقل.");
        if(d.Components.Select(c=>c.ProductId).Distinct().Count()!=d.Components.Count) throw new RuleException("لا يمكن إضافة القطعة نفسها مرتين.");
        if(d.Components.Any(c=>c.DisplayOrder<0) || d.Components.Select(c=>c.DisplayOrder).Distinct().Count()!=d.Components.Count) throw new RuleException("ترتيب مكونات الطقم غير صالح.");
        if(!Enum.IsDefined(d.PricingMode)) throw new RuleException("طريقة تسعير غير صالحة.");
        if(d.PricingMode==OutfitPricingMode.Fixed && (d.FixedPrice is null or <=0)) throw new RuleException("حدد سعرًا ثابتًا أكبر من صفر.");
        if(d.PricingMode==OutfitPricingMode.SumOfComponents && d.FixedPrice is not null) throw new RuleException("احذف السعر الثابت عند اختيار مجموع أسعار القطع.");
        var imported=newImagePath is null?null:_images.Import(newImagePath); string? obsolete=null;
        try
        {
        var saved=await _store.WriteAsync(s=>
        {
            var products=s.All<Product>();
            foreach(var c in d.Components)
                if(!products.Any(p=>p.Id==c.ProductId && p.Kind==ProductKind.Rental && !p.IsArchived && p.Quantity>0)) throw new RuleException("إحدى القطع غير موجودة أو غير مؤهلة للتأجير.");
            var outfit=d.Id is int id?s.Require<ReadyMadeOutfit>(id,"الطقم غير موجود."):new ReadyMadeOutfit();
            outfit.Name=name; outfit.Description=description; outfit.PricingMode=d.PricingMode; outfit.FixedPrice=d.PricingMode==OutfitPricingMode.Fixed?Money.Round(d.FixedPrice!.Value):null; outfit.IsActive=d.IsActive;
            if(imported is not null){obsolete=outfit.ImageFile;outfit.ImageFile=imported;}
            outfit.Components.Clear();
            foreach(var c in d.Components.OrderBy(x=>x.DisplayOrder)) outfit.Components.Add(new ReadyMadeOutfitComponent{OutfitId=outfit.Id,ProductId=c.ProductId,IsRequired=c.IsRequired,DisplayOrder=c.DisplayOrder});
            if(d.Id is null) s.Add(outfit);
            s.Log(_clock,ActivityKind.Inventory,$"حفظ طقم جاهز: {name}"); return outfit;
        });
        _images.Delete(obsolete);
        return saved.Id;
        }
        catch{_images.Delete(imported);throw;}
    }
    public Task SetActiveAsync(int id,bool active) { Authorization.Demand("ManageOutfits"); return _store.WriteAsync(s=>{s.Require<ReadyMadeOutfit>(id,"الطقم غير موجود.").IsActive=active;return true;}); }
    public async Task DeleteAsync(int id)
    {
        Authorization.Demand("ManageOutfits"); string? image=null;
        await _store.WriteAsync(s=>
        {
            var o=s.Require<ReadyMadeOutfit>(id,"الطقم غير موجود.");
            if(s.All<BookingItem>().Any(i=>i.OutfitIdSnapshot==id)) throw new RuleException("لا يمكن حذف طقم مرتبط بحجز سابق. أوقف تفعيله بدلًا من ذلك.");
            image=o.ImageFile; s.Remove(o); return true;
        });
        _images.Delete(image);
    }
    public static decimal CalculatePrice(ReadyMadeOutfit outfit,IEnumerable<Product> products) => outfit.PricingMode==OutfitPricingMode.Fixed
        ? Money.Round(outfit.FixedPrice??0) : Money.Round(outfit.Components.Sum(c=>products.FirstOrDefault(p=>p.Id==c.ProductId)?.RentalPrice??0));
}
