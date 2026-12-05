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
    public string PricingLabel => Row.Outfit.PricingMode == OutfitPricingMode.Fixed ? "Ø³Ø¹Ø± Ø«Ø§Ø¨Øª" : "Ù…Ø¬Ù…ÙˆØ¹ Ø£Ø³Ø¹Ø§Ø± Ø§Ù„Ù‚Ø·Ø¹";
    public string StatusLabel => Row.Outfit.IsActive ? "Ù†Ø´Ø·" : "Ù…ØªÙˆÙ‚Ù";
}

public sealed record OutfitCardComponentViewModel(Product? Product, bool IsRequired)
{
    public bool IsOptional => !IsRequired;
    public string Name => Product?.Name ?? "Ù‚Ø·Ø¹Ø© ØºÙŠØ± Ù…ØªØ§Ø­Ø©";
    public string Category => Product?.Category ?? "";
    public string Attributes => string.Join(" Â· ", new[] { Product?.Size, Product?.Color }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

public sealed class ReadyMadeOutfitsViewModel : PageViewModel
{
    private readonly ReadyMadeOutfitService _service; private readonly IImageStore _images; private int? _id;
    private readonly ObservableCollection<OutfitComponentEdit> _components=new(); private readonly SemaphoreSlim _loadGate=new(1,1); private List<Product> _allProducts=[]; private string _name="",_description="",_fixedPrice="",_error="",_preview=""; private bool? _active; private bool _editing; private Option<OutfitPricingMode> _pricingMode;
    public ReadyMadeOutfitsViewModel(Ui ui,ReadyMadeOutfitService service,IImageStore images):base(ui)
    {
        _service=service;_images=images; Pagination.PageChanged += (_, _) => _ = LoadAsync(); PricingModes=[new(OutfitPricingMode.SumOfComponents,"Ù…Ø¬Ù…ÙˆØ¹ Ø£Ø³Ø¹Ø§Ø± Ø§Ù„Ù‚Ø·Ø¹"),new(OutfitPricingMode.Fixed,"Ø³Ø¹Ø± Ø«Ø§Ø¨Øª")];_pricingMode=PricingModes[0];
        NewCommand=new RelayCommand(New); CancelEditCommand=new RelayCommand(()=>Editing=false); SaveCommand=new AsyncRelayCommand(SaveAsync); OpenComponentPickerCommand=new AsyncRelayCommand(OpenComponentPickerAsync); RemoveComponentCommand=Commands.For<OutfitComponentEdit>(x=>{Components.Remove(x);NormalizeOrder();}); MoveUpCommand=Commands.For<OutfitComponentEdit>(x=>Move(x,-1)); MoveDownCommand=Commands.For<OutfitComponentEdit>(x=>Move(x,1)); EditCommand=Commands.For<OutfitRow>(Edit); ToggleCommand=new AsyncRelayCommand<OutfitRow>(ToggleAsync); DeleteCommand=new AsyncRelayCommand<OutfitRow>(DeleteAsync); PickImageCommand=new RelayCommand(PickImage); FilterCommand=new RelayCommand(ApplyFilter);
    }
    public override string Title=>"Ø§Ù„Ø£Ø·Ù‚Ù… Ø§Ù„Ø¬Ø§Ù‡Ø²Ø©"; public override string Subtitle=>"Ø¥Ø¹Ø¯Ø§Ø¯ ØªØ±ÙƒÙŠØ¨Ø§Øª Ù…Ù† Ù‚Ø·Ø¹ Ø§Ù„Ù…Ø®Ø²ÙˆÙ† ÙˆØ£Ø³Ø¹Ø§Ø±Ù‡Ø§";
    public PaginationViewModel Pagination{get;}=new(); public ObservableCollection<OutfitCardViewModel> Rows{get;}=[]; public ObservableCollection<OutfitComponentEdit> Components=>_components;
    public Option<OutfitPricingMode>[] PricingModes{get;} public Option<OutfitPricingMode> PricingMode{get=>_pricingMode;set{if(SetProperty(ref _pricingMode,value)){OnPropertyChanged(nameof(IsFixedPrice));OnPropertyChanged(nameof(CalculatedPrice));}}}
    public string Search{get=>_search;set{if(SetProperty(ref _search,value))ApplyFilter();}} private string _search=""; public bool? ActiveFilter{get=>_active;set{if(SetProperty(ref _active,value))ApplyFilter();}}
    public string Name{get=>_name;set=>SetProperty(ref _name,value);} public string Description{get=>_description;set=>SetProperty(ref _description,value);}
    public string FixedPrice{get=>_fixedPrice;set=>SetProperty(ref _fixedPrice,value);}
    public string Error{get=>_error;set{if(SetProperty(ref _error,value)){OnPropertyChanged(nameof(HasError));OnPropertyChanged(nameof(IsEmpty));}}} public string Preview{get=>_preview;set=>SetProperty(ref _preview,value);} public bool Editing{get=>_editing;set=>SetProperty(ref _editing,value);}
    public bool HasRows=>Rows.Count>0; public bool IsEmpty=>!IsBusy&&!HasError&&Rows.Count==0; public bool HasError=>Error.Length>0;
    public bool IsFixedPrice=>PricingMode.Value==OutfitPricingMode.Fixed;
    public string CalculatedPrice=>PricingMode.Value==OutfitPricingMode.Fixed?FixedPrice:$"{Ar.Money(Components.Sum(c=>c.Product.RentalPrice))} Ø¬.Ù…";
    public IRelayCommand NewCommand{get;} public IRelayCommand CancelEditCommand{get;} public IAsyncRelayCommand SaveCommand{get;} public IAsyncRelayCommand OpenComponentPickerCommand{get;} public IRelayCommand<object> RemoveComponentCommand{get;} public IRelayCommand<object> MoveUpCommand{get;} public IRelayCommand<object> MoveDownCommand{get;} public IRelayCommand<object> EditCommand{get;} public IAsyncRelayCommand<OutfitRow> ToggleCommand{get;} public IAsyncRelayCommand<OutfitRow> DeleteCommand{get;} public IRelayCommand PickImageCommand{get;} public IRelayCommand FilterCommand{get;}
    protected override async Task FetchAsync(){await _loadGate.WaitAsync();try{Error="";var page=await _service.ListPageAsync(Search,ActiveFilter,Pagination.CurrentPage,Pagination.PageSize);Pagination.SetTotalItems(page.TotalItems);_allProducts=page.Items.SelectMany(r=>r.ComponentProducts??Array.Empty<Product>()).DistinctBy(p=>p.Id).ToList();Rows.Reset(page.Items.Select(r=>new OutfitCardViewModel(r,_allProducts)));OnPropertyChanged(nameof(HasRows));OnPropertyChanged(nameof(IsEmpty));}catch(Exception ex){Ui.Log.Write(ex);Error=ex is RuleException rule?rule.Message:"تعذر تحميل الأطقم.";}finally{_loadGate.Release();}}    private void ApplyFilter(){var old=Pagination.CurrentPage;Pagination.ResetToFirstPage();if(old==1)_ = LoadAsync();}
    private void New(){_id=null;Editing=true;Name=Description=FixedPrice=Preview="";PricingMode=PricingModes[0];Components.Clear();Error="";}
    private async void Edit(OutfitRow? row){if(row is null)return;try{var o=await _service.GetAsync(row.Outfit.Id);_id=o.Id;Editing=true;Name=o.Name;Description=o.Description;FixedPrice=o.FixedPrice is decimal f?Ar.Number(f):"";PricingMode=PricingModes.First(x=>x.Value==o.PricingMode);Preview=_images.Resolve(o.ImageFile)??"";Components.Clear();foreach(var c in o.Components.OrderBy(c=>c.DisplayOrder)){var p=_allProducts.FirstOrDefault(x=>x.Id==c.ProductId);if(p is not null)Components.Add(new(p,c.IsRequired,c.DisplayOrder));}Error="";}catch(Exception ex){Ui.Log.Write(ex);Error="ØªØ¹Ø°Ø± ÙØªØ­ Ø§Ù„Ø·Ù‚Ù….";}}
    private async Task OpenComponentPickerAsync()
    {
        await Ui.RunAsync(async () =>
        {
            var categories=await _service.ProductPickerCategoriesAsync();
            var picker=new OutfitComponentPickerViewModel(Ui,_allProducts,Components.Select(c=>c.Product.Id),
                (search,category,page,pageSize)=>_service.SearchProductsPageAsync(search,category,page,pageSize),categories);
            await picker.InitializeAsync();
            var confirmed=await Ui.Dialogs.ShowOutfitComponentPickerAsync(picker);
            if(!confirmed)return;
            var selected=picker.SelectedProducts.Select(option=>option.Product.Id).ToHashSet();
            var existing=Components.ToDictionary(component=>component.Product.Id);
            var updated=new List<OutfitComponentEdit>();
            foreach(var component in Components)
                if(selected.Contains(component.Product.Id))updated.Add(component);
            foreach(var option in picker.SelectedProducts)
                if(!existing.ContainsKey(option.Product.Id))updated.Add(new(option.Product,true,updated.Count));
            Components.Clear();
            foreach(var component in updated)Components.Add(component);
            NormalizeOrder();
        });
    }
    private void Move(OutfitComponentEdit? item,int offset){if(item is null)return;var i=Components.IndexOf(item);var j=i+offset;if(i<0||j<0||j>=Components.Count)return;Components.Move(i,j);NormalizeOrder();}
    private void NormalizeOrder(){for(var i=0;i<Components.Count;i++)Components[i].DisplayOrder=i;OnPropertyChanged(nameof(CalculatedPrice));}
    private async Task DeleteAsync(OutfitRow? row){if(row is null)return;if(!await Ui.Dialogs.ConfirmAsync("Ø­Ø°Ù Ø§Ù„Ø·Ù‚Ù…",$"Ø­Ø°Ù Â«{row.Outfit.Name}Â»ØŸ", "Ø­Ø°Ù",true))return;try{await _service.DeleteAsync(row.Outfit.Id);await LoadAsync();}catch(RuleException ex){Error=ex.Message;}catch(Exception ex){Ui.Log.Write(ex);Error="ØªØ¹Ø°Ø± Ø­Ø°Ù Ø§Ù„Ø·Ù‚Ù….";}}
    private void PickImage(){var p=Ui.Dialogs.PickImage();if(p is null)return;if(!Ui.Dialogs.CanDecodeImage(p)){Error="ØªØ¹Ø°Ø± Ù‚Ø±Ø§Ø¡Ø© Ø§Ù„ØµÙˆØ±Ø©. Ø§Ø®ØªØ± JPG Ø£Ùˆ PNG.";return;}Preview=p;}
    private async Task SaveAsync(){Error="";try{var path=Path.IsPathRooted(Preview)?Preview:null;
        var id=await _service.SaveAsync(new OutfitDraft{Id=_id,Name=Name,Description=Description,PricingMode=PricingMode.Value,FixedPrice=PricingMode.Value==OutfitPricingMode.Fixed?Input.Amount(FixedPrice,"Ø§Ù„Ø³Ø¹Ø± Ø§Ù„Ø«Ø§Ø¨Øª"):null,Components=Components.Select(c=>new OutfitComponentInput(c.Product.Id,c.IsRequired,c.DisplayOrder)).ToList()},path);
        Editing=false;Preview="";await LoadAsync();Ui.Notify.Show(ToastKind.Success,"ØªÙ… Ø­ÙØ¸ Ø§Ù„Ø·Ù‚Ù….");}
        catch(RuleException ex){Error=ex.Message;}
        catch(Exception ex){Ui.Log.Write(ex);Error="ØªØ¹Ø°Ø± Ø­ÙØ¸ Ø§Ù„Ø·Ù‚Ù….";}}
    private async Task ToggleAsync(OutfitRow? row){if(row is null)return;await _service.SetActiveAsync(row.Outfit.Id,!row.Outfit.IsActive);await LoadAsync();}
}
