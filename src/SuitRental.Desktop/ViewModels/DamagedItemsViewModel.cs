using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.ViewModels;

public sealed record DamagedListRow(DamagedItem Item)
{
    public string Product => Item.Product is null ? "منتج غير متاح" : $"{Item.Product.Name} · {Item.Product.Code}";
    public string Specs => Item.Product is null ? "" : string.Join(" · ", new[] { Item.Product.Category, Item.Product.Size, Item.Product.Color }.Where(x => !string.IsNullOrWhiteSpace(x)));
    public string Date => Ar.Date(DateOnly.FromDateTime(Item.DamagedAt));
    public string Status => Item.Status == DamagedItemStatus.AwaitingRepair ? "بانتظار الإصلاح" : "أُصلحت وأُعيدت للمخزون";
    public string ReturnDate => Item.ReturnedAt is DateTime date ? Ar.Date(DateOnly.FromDateTime(date)) : "—";
    public bool CanReturn => Item.Status == DamagedItemStatus.AwaitingRepair;
}

public sealed class DamagedItemsViewModel : PageViewModel
{
    private readonly DamagedItemsService _service;
    private readonly InventoryService _inventory;
    private string _search = "", _reason = "", _notes = "";
    private Product? _selectedProduct;
    private DamagedListRow? _selectedRow;
    private Option<DamagedItemStatus?> _filter;
    private List<DamagedListRow> _allRows = new();

    public DamagedItemsViewModel(Ui ui, DamagedItemsService service, InventoryService inventory) : base(ui)
    {
        _service = service; _inventory = inventory;
        Filters = [new(null, "الكل"), new(DamagedItemStatus.AwaitingRepair, "بانتظار الإصلاح"), new(DamagedItemStatus.RepairedAndReturned, "أُعيدت للمخزون")];
        _filter = Filters[0];
        RegisterCommand = Action(RegisterAsync, () => Authorization.Allows("ManageItemStatus"));
        ReturnCommand = Action<DamagedListRow>(ReturnAsync, row => Authorization.Allows("ManageItemStatus") && row.CanReturn);
    }

    public override string Title => "الهوالك";
    public override string Subtitle => "سجلات مستقلة لكل قطعة تالفة وإعادتها بعد الإصلاح";
    public ObservableCollection<DamagedListRow> Rows { get; } = new();
    public ObservableCollection<Product> Products { get; } = new();
    public Option<DamagedItemStatus?>[] Filters { get; }
    public Option<DamagedItemStatus?> Filter { get => _filter; set { if (value is not null && SetProperty(ref _filter, value)) Apply(); } }
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) Apply(); } }
    public string Reason { get => _reason; set => SetProperty(ref _reason, value); }
    public string Notes { get => _notes; set => SetProperty(ref _notes, value); }
    public Product? SelectedProduct { get => _selectedProduct; set { if (SetProperty(ref _selectedProduct, value)) OnPropertyChanged(nameof(AvailableText)); } }
    public DamagedListRow? SelectedRow { get => _selectedRow; set => SetProperty(ref _selectedRow, value); }
    public string AvailableText => SelectedProduct is null ? "اختر منتجًا" : $"الكمية الصالحة حاليًا: {SelectedProduct.Quantity}";
    public int TotalCount => _allRows.Count;
    public int AwaitingCount => _allRows.Count(x => x.Item.Status == DamagedItemStatus.AwaitingRepair);
    public int ReturnedCount => _allRows.Count(x => x.Item.Status == DamagedItemStatus.RepairedAndReturned);
    public bool CanManage => Authorization.Allows("ManageItemStatus");
    public IAsyncRelayCommand RegisterCommand { get; }
    public IAsyncRelayCommand<object> ReturnCommand { get; }

    protected override async Task FetchAsync()
    {
        var stock = await _inventory.ListAsync();
        Products.Reset(stock.Select(x => x.Product).Where(p => p.Kind == ProductKind.Rental && !p.IsArchived).OrderBy(p => p.Name));
        var selectedId = SelectedProduct?.Id;
        SelectedProduct = Products.FirstOrDefault(p => p.Id == selectedId) ?? Products.FirstOrDefault();
        _allRows = (await _service.ListAsync()).Select(x => new DamagedListRow(x.Item)).ToList();
        Apply();
    }

    private void Apply()
    {
        IEnumerable<DamagedListRow> rows = _allRows;
        if (Filter.Value is { } status) rows = rows.Where(x => x.Item.Status == status);
        if (!string.IsNullOrWhiteSpace(Search)) rows = rows.Where(x => Input.Matches(Search, x.Product, x.Specs, x.Item.Reason, x.Item.Notes));
        var filtered = rows.ToList();
        Rows.Reset(filtered);
        OnPropertyChanged(nameof(TotalCount)); OnPropertyChanged(nameof(AwaitingCount)); OnPropertyChanged(nameof(ReturnedCount));
    }

    private async Task RegisterAsync()
    {
        if (SelectedProduct is null) throw new RuleException("اختر منتجًا صحيحًا من المخزون.");
        if (!await Ui.Dialogs.ConfirmAsync("تسجيل قطعة تالفة", $"سيتم خصم وحدة واحدة من «{SelectedProduct.Name}». هل تريد المتابعة؟", "تسجيل كتالفة", true)) return;
        try { await _service.RegisterAsync(SelectedProduct.Id, Reason, Notes); }
        catch (RuleException ex) { Ui.Notify.Show(ToastKind.Warning, ex.Message); return; }
        catch (Exception ex) { Ui.Log.Write(ex); Ui.Notify.Show(ToastKind.Error, "تعذر حفظ سجل التلف. لم يتم تنفيذ العملية."); return; }
        Reason = ""; Notes = "";
        Ui.Succeeded("تم تسجيل القطعة التالفة وحفظ خصم وحدة واحدة.");
        await FetchAsync();
    }

    private async Task ReturnAsync(DamagedListRow? row)
    {
        if (row is null) return;
        if (!await Ui.Dialogs.ConfirmAsync("إعادة القطعة للمخزون", $"تأكيد إعادة «{row.Product}»؟ ستُتاح للحجوزات فورًا.", "إعادة للمخزون")) return;
        try { await _service.ReturnRepairedAsync(row.Item.Id); }
        catch (RuleException ex) { Ui.Notify.Show(ToastKind.Warning, ex.Message); return; }
        catch (Exception ex) { Ui.Log.Write(ex); Ui.Notify.Show(ToastKind.Error, "تعذر إعادة القطعة للمخزون. لم يتم تنفيذ العملية."); return; }
        Ui.Succeeded("أُعيدت القطعة إلى المخزون وأصبحت متاحة فورًا.");
        await FetchAsync();
    }
}
