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
public sealed record OutfitRow(ReadyMadeOutfit Outfit, decimal Price, string? ImagePath, IReadOnlyList<Product>? ComponentProducts = null);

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

    public async Task<PagedResult<OutfitRow>> ListPageAsync(string? search, bool? active, int page, int pageSize = 25)
    {
        Authorization.Demand("ViewOutfits");
        var terms = Input.Searchable(search).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var outfits = await _store.ReadPageAsync(s =>
        {
            var query = s.Query<ReadyMadeOutfit>();
            if (active is { } enabled) query = query.Where(o => o.IsActive == enabled);
            foreach (var term in terms) query = query.Where(o => Input.Searchable(o.Name).Contains(term) || Input.Searchable(o.Description).Contains(term));
            return query.OrderBy(o => o.Name).ThenBy(o => o.Id);
        }, page, pageSize);
        var productIds = outfits.Items.SelectMany(o => o.Components.Select(c => c.ProductId)).Distinct().ToArray();
        var products = productIds.Length == 0 ? Array.Empty<Product>() :
            (await _store.ReadPageAsync(s => s.Query<Product>().Where(p => productIds.Contains(p.Id)), 1, productIds.Length)).Items.ToArray();
        var rows = outfits.Items.Select(o => new OutfitRow(o, CalculatePrice(o, products), _images.Resolve(o.ImageFile), products)).ToArray();
        return new PagedResult<OutfitRow>(rows, outfits.CurrentPage, outfits.PageSize, outfits.TotalItems);
    }
    public Task<ReadyMadeOutfit> GetAsync(int id) { Authorization.Demand("ViewOutfits"); return _store.ReadAsync(s=>s.Require<ReadyMadeOutfit>(id,"الطقم غير موجود.")); }
    public Task<List<Product>> SearchProductsAsync(string search="") { Authorization.Demand("ViewInventory"); return _store.ReadAsync(s=>s.All<Product>().Where(p=>!p.IsArchived && p.Quantity>0 && (string.IsNullOrWhiteSpace(search)||$"{p.Name} {p.Code} {p.Category} {p.Size}".Contains(search.Trim(),StringComparison.CurrentCultureIgnoreCase))).OrderBy(p=>p.Category).ThenBy(p=>p.Name).ToList()); }
    public Task<IReadOnlyList<string>> ProductPickerCategoriesAsync()
    {
        Authorization.Demand("ViewInventory");
        return _store.ReadAsync<IReadOnlyList<string>>(s => s.Query<Product>().Where(p => !p.IsArchived && p.Quantity > 0)
            .Select(p => p.Category).Distinct().OrderBy(c => c).ToList());
    }

    public Task<PagedResult<Product>> SearchProductsPageAsync(string? search, string? category, int page, int pageSize = 25)
    {
        Authorization.Demand("ViewInventory");
        var terms = Input.Searchable(search).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return _store.ReadPageAsync(s =>
        {
            var products = s.Query<Product>().Where(p => !p.IsArchived && p.Quantity > 0);
            if (!string.IsNullOrWhiteSpace(category)) products = products.Where(p => p.Category == category);
            foreach (var term in terms)
                products = products.Where(p => Input.Searchable(p.Name).Contains(term) || Input.Searchable(p.Code).Contains(term)
                    || Input.Searchable(p.Category).Contains(term) || Input.Searchable(p.Model).Contains(term)
                    || Input.Searchable(p.Size).Contains(term) || Input.Searchable(p.Color).Contains(term));
            return products.OrderBy(p => p.Category).ThenBy(p => p.Name).ThenBy(p => p.Id);
        }, page, pageSize);
    }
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
                if(!products.Any(p=>p.Id==c.ProductId && !p.IsArchived && p.Quantity>0)) throw new RuleException("إحدى القطع غير موجودة أو غير مؤهلة لإضافتها إلى الطقم.");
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
