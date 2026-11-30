using System.Collections.ObjectModel;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.ViewModels;

public sealed class OutfitComponentEdit : ObservableObject
{
    public OutfitComponentEdit(Product product,bool required,int order){Product=product;IsRequired=required;DisplayOrder=order;}
    public Product Product { get; }
    public bool IsRequired { get=>_required;set=>SetProperty(ref _required,value); } private bool _required;
    public int DisplayOrder { get=>_order;set=>SetProperty(ref _order,value); } private int _order;
    public string ImagePath { get; set; } = "";
}

public sealed class OutfitProductOption : ObservableObject
{
    private bool _selected;
    public OutfitProductOption(Product product,bool selected=false){Product=product;_selected=selected;}
    public Product Product { get; }
    public bool IsSelected { get=>_selected;set=>SetProperty(ref _selected,value); }
}

/// <summary>Presentation state for one outfit in the management card list.</summary>
public sealed class OutfitCardViewModel : ObservableObject
{
    private bool _isExpanded;
    public OutfitCardViewModel(OutfitRow row, IEnumerable<Product> products)
    {
        Row = row;
        var byId = products.ToDictionary(p => p.Id);
        Components = row.Outfit.Components.OrderBy(c => c.DisplayOrder)
            .Select(c => new OutfitCardComponentViewModel(byId.GetValueOrDefault(c.ProductId), c.IsRequired)).ToList();
    }
    public OutfitRow Row { get; }
    public List<OutfitCardComponentViewModel> Components { get; }
    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }
    public int RequiredCount => Components.Count(c => c.IsRequired);
    public int OptionalCount => Components.Count(c => !c.IsRequired);
    public string PricingLabel => Row.Outfit.PricingMode == OutfitPricingMode.Fixed ? "سعر ثابت" : "مجموع أسعار القطع";
    public string StatusLabel => Row.Outfit.IsActive ? "نشط" : "متوقف";
}

public sealed record OutfitCardComponentViewModel(Product? Product, bool IsRequired)
{
    public bool IsOptional => !IsRequired;
    public string Name => Product?.Name ?? "قطعة غير متاحة";
    public string Category => Product?.Category ?? "";
    public string Attributes => string.Join(" · ", new[] { Product?.Size, Product?.Color }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

public sealed class ReadyMadeOutfitsViewModel : PageViewModel
{
    private readonly ReadyMadeOutfitService _service; private readonly IImageStore _images; private int? _id;
    private readonly ObservableCollection<OutfitComponentEdit> _components=new(); private readonly SemaphoreSlim _loadGate=new(1,1); private List<OutfitProductOption> _allProducts=[]; private string _productSearch="",_name="",_description="",_fixedPrice="",_error="",_preview="",_category="الكل"; private bool? _active; private bool _editing; private Option<OutfitPricingMode> _pricingMode;
    public ReadyMadeOutfitsViewModel(Ui ui,ReadyMadeOutfitService service,IImageStore images):base(ui)
    {
        _service=service;_images=images; PricingModes=[new(OutfitPricingMode.SumOfComponents,"مجموع أسعار القطع"),new(OutfitPricingMode.Fixed,"سعر ثابت")];_pricingMode=PricingModes[0];
        NewCommand=new RelayCommand(New); CancelEditCommand=new RelayCommand(()=>Editing=false); SaveCommand=new AsyncRelayCommand(SaveAsync); AddComponentCommand=Commands.For<OutfitProductOption>(Add); RemoveComponentCommand=Commands.For<OutfitComponentEdit>(x=>{Components.Remove(x);NormalizeOrder();}); MoveUpCommand=Commands.For<OutfitComponentEdit>(x=>Move(x,-1)); MoveDownCommand=Commands.For<OutfitComponentEdit>(x=>Move(x,1)); EditCommand=Commands.For<OutfitRow>(Edit); ToggleCommand=new AsyncRelayCommand<OutfitRow>(ToggleAsync); DeleteCommand=new AsyncRelayCommand<OutfitRow>(DeleteAsync); PickImageCommand=new RelayCommand(PickImage); FilterCommand=new RelayCommand(ApplyFilter);
    }
    public override string Title=>"الأطقم الجاهزة"; public override string Subtitle=>"إعداد تركيبات من قطع المخزون وأسعارها";
    public ObservableCollection<OutfitCardViewModel> Rows{get;}=[]; public ObservableCollection<OutfitProductOption> Products{get;}=[]; public ObservableCollection<OutfitComponentEdit> Components=>_components;
    public Option<OutfitPricingMode>[] PricingModes{get;} public Option<OutfitPricingMode> PricingMode{get=>_pricingMode;set{if(SetProperty(ref _pricingMode,value)){OnPropertyChanged(nameof(IsFixedPrice));OnPropertyChanged(nameof(CalculatedPrice));}}}
    public List<string> Categories=>new[]{"الكل"}.Concat(_allProducts.Select(p=>p.Product.Category).Where(c=>!string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(c=>c)).ToList();
    public string Category{get=>_category;set{if(SetProperty(ref _category,value))FilterProducts();}}
    public string Search{get=>_search;set{if(SetProperty(ref _search,value))ApplyFilter();}} private string _search=""; public bool? ActiveFilter{get=>_active;set{SetProperty(ref _active,value);ApplyFilter();}}
    public string Name{get=>_name;set=>SetProperty(ref _name,value);} public string Description{get=>_description;set=>SetProperty(ref _description,value);}
    public string FixedPrice{get=>_fixedPrice;set=>SetProperty(ref _fixedPrice,value);} public string ProductSearch{get=>_productSearch;set{if(SetProperty(ref _productSearch,value))FilterProducts();}}
    public string Error{get=>_error;set{if(SetProperty(ref _error,value)){OnPropertyChanged(nameof(HasError));OnPropertyChanged(nameof(IsEmpty));}}} public string Preview{get=>_preview;set=>SetProperty(ref _preview,value);} public bool Editing{get=>_editing;set=>SetProperty(ref _editing,value);}
    public bool HasRows=>Rows.Count>0; public bool IsEmpty=>!IsBusy&&!HasError&&Rows.Count==0; public bool HasError=>Error.Length>0;
    public bool IsFixedPrice=>PricingMode.Value==OutfitPricingMode.Fixed;
    public string CalculatedPrice=>PricingMode.Value==OutfitPricingMode.Fixed?FixedPrice:$"{Ar.Money(Components.Sum(c=>c.Product.RentalPrice))} ج.م";
    public IRelayCommand NewCommand{get;} public IRelayCommand CancelEditCommand{get;} public IAsyncRelayCommand SaveCommand{get;} public IRelayCommand<object> AddComponentCommand{get;} public IRelayCommand<object> RemoveComponentCommand{get;} public IRelayCommand<object> MoveUpCommand{get;} public IRelayCommand<object> MoveDownCommand{get;} public IRelayCommand<object> EditCommand{get;} public IAsyncRelayCommand<OutfitRow> ToggleCommand{get;} public IAsyncRelayCommand<OutfitRow> DeleteCommand{get;} public IRelayCommand PickImageCommand{get;} public IRelayCommand FilterCommand{get;}
    protected override async Task FetchAsync(){await _loadGate.WaitAsync();try{Error="";var eligible=await _service.SearchProductsAsync();var selected=Components.Select(c=>c.Product.Id).ToHashSet();_allProducts=eligible.Select(p=>new OutfitProductOption(p,selected.Contains(p.Id))).ToList();OnPropertyChanged(nameof(Categories));FilterProducts();Rows.Reset((await _service.ListAsync(Search,ActiveFilter)).Select(r=>new OutfitCardViewModel(r,eligible)));OnPropertyChanged(nameof(HasRows));OnPropertyChanged(nameof(IsEmpty));}catch(Exception ex){Ui.Log.Write(ex);Error=ex is RuleException rule?rule.Message:"تعذر تحميل الأطقم. أعد المحاولة.";}finally{_loadGate.Release();}}
    private void ApplyFilter()=>_ = LoadAsync();
    private void FilterProducts()=>Products.Reset(_allProducts.Where(p=>(Category=="الكل"||p.Product.Category.Equals(Category,StringComparison.CurrentCultureIgnoreCase))&&Input.Matches(ProductSearch,p.Product.Name,p.Product.Code,p.Product.Category,p.Product.Size)));
    private void New(){_id=null;Editing=true;Name=Description=FixedPrice=Preview="";PricingMode=PricingModes[0];Components.Clear();foreach(var p in _allProducts)p.IsSelected=false;Error="";}
    private async void Edit(OutfitRow? row){if(row is null)return;try{var o=await _service.GetAsync(row.Outfit.Id);_id=o.Id;Editing=true;Name=o.Name;Description=o.Description;FixedPrice=o.FixedPrice is decimal f?Ar.Number(f):"";PricingMode=PricingModes.First(x=>x.Value==o.PricingMode);Preview=_images.Resolve(o.ImageFile)??"";Components.Clear();foreach(var c in o.Components.OrderBy(c=>c.DisplayOrder)){var p=_allProducts.FirstOrDefault(x=>x.Product.Id==c.ProductId)?.Product;if(p is not null)Components.Add(new(p,c.IsRequired,c.DisplayOrder));}foreach(var p in _allProducts)p.IsSelected=Components.Any(c=>c.Product.Id==p.Product.Id);Error="";FilterProducts();}catch(Exception ex){Ui.Log.Write(ex);Error="تعذر فتح الطقم.";}}
    private void Add(OutfitProductOption? option){if(option is null)return;option.IsSelected=!option.IsSelected;if(option.IsSelected){if(!Components.Any(c=>c.Product.Id==option.Product.Id))Components.Add(new(option.Product,true,Components.Count));}else{var component=Components.FirstOrDefault(c=>c.Product.Id==option.Product.Id);if(component is not null){Components.Remove(component);NormalizeOrder();}}OnPropertyChanged(nameof(CalculatedPrice));}
    private void Move(OutfitComponentEdit? item,int offset){if(item is null)return;var i=Components.IndexOf(item);var j=i+offset;if(i<0||j<0||j>=Components.Count)return;Components.Move(i,j);NormalizeOrder();}
    private void NormalizeOrder(){for(var i=0;i<Components.Count;i++)Components[i].DisplayOrder=i;OnPropertyChanged(nameof(CalculatedPrice));}
    private async Task DeleteAsync(OutfitRow? row){if(row is null)return;if(!await Ui.Dialogs.ConfirmAsync("حذف الطقم",$"حذف «{row.Outfit.Name}»؟", "حذف",true))return;try{await _service.DeleteAsync(row.Outfit.Id);await LoadAsync();}catch(RuleException ex){Error=ex.Message;}catch(Exception ex){Ui.Log.Write(ex);Error="تعذر حذف الطقم.";}}
    private void PickImage(){var p=Ui.Dialogs.PickImage();if(p is null)return;if(!Ui.Dialogs.CanDecodeImage(p)){Error="تعذر قراءة الصورة. اختر JPG أو PNG.";return;}Preview=p;}
    private async Task SaveAsync(){Error="";try{var path=Path.IsPathRooted(Preview)?Preview:null;
        var id=await _service.SaveAsync(new OutfitDraft{Id=_id,Name=Name,Description=Description,PricingMode=PricingMode.Value,FixedPrice=PricingMode.Value==OutfitPricingMode.Fixed?Input.Amount(FixedPrice,"السعر الثابت"):null,Components=Components.Select(c=>new OutfitComponentInput(c.Product.Id,c.IsRequired,c.DisplayOrder)).ToList()},path);
        Editing=false;Preview="";await LoadAsync();Ui.Notify.Show(ToastKind.Success,"تم حفظ الطقم.");}
        catch(RuleException ex){Error=ex.Message;}
        catch(Exception ex){Ui.Log.Write(ex);Error="تعذر حفظ الطقم.";}}
    private async Task ToggleAsync(OutfitRow? row){if(row is null)return;await _service.SetActiveAsync(row.Outfit.Id,!row.Outfit.IsActive);await LoadAsync();}
}
