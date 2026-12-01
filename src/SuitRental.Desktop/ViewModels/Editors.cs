using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.ViewModels;

public sealed class MeasureField
{
    public MeasureField(string label, decimal? value)
    {
        Label = label;
        Text = value is { } v ? Ar.Number(v) : "";
    }

    public string Label { get; }
    public string Text { get; set; }

    public decimal? Value => string.IsNullOrWhiteSpace(Text) ? null : Input.Amount(Text, Label);
}

public static class Measurements
{
    public static (string Label, decimal? Value)[] Fields(Measurement? m) => new[]
    {
        ("الكتف", m?.Shoulder), ("الصدر", m?.Chest), ("الخصر", m?.Waist), ("الأرداف", m?.Hips),
        ("طول الجاكيت", m?.JacketLength), ("طول الكم", m?.SleeveLength), ("طول البنطلون", m?.TrouserLength), ("الرقبة", m?.Neck)
    };

    public static string Summary(Measurement? m)
    {
        if (m is null) return "لا توجد مقاسات محفوظة لهذا العميل.";
        var parts = Fields(m).Where(f => f.Value is not null).Select(f => $"{f.Label} {Ar.Number(f.Value!.Value)}").ToList();
        if (m.Notes.Length > 0) parts.Add(m.Notes);
        return $"مقاسات {Ar.Date(m.TakenAt)}: " + string.Join("  ·  ", parts);
    }
}

public sealed class CustomerEditorViewModel : DialogViewModel
{
    private readonly CustomerService _service;
    private readonly Customer? _original;

    public CustomerEditorViewModel(Ui ui, CustomerService service, Customer? original) : base(ui)
    {
        _service = service; _original = original;
        FullName = original?.FullName ?? "";
        Phone = original?.Phone ?? "";
        Address = original?.Address ?? "";
        Notes = original?.Notes ?? "";
        var latest = original?.LatestMeasurement;
        Fields = Measurements.Fields(latest).Select(f => new MeasureField(f.Label, f.Value)).ToList();
        MeasureNotes = latest?.Notes ?? "";
    }

    public override string Title => _original is null ? "عميل جديد" : "تعديل بيانات العميل";
    public override double Width => 720;
    public int SavedId { get; private set; }
    public string FullName { get; set; }
    public string Phone { get; set; }
    public string Address { get; set; }
    public string Notes { get; set; }
    public List<MeasureField> Fields { get; }
    public string MeasureNotes { get; set; }

    protected override async Task SubmitAsync()
    {
        var measurement = new Measurement
        {
            Shoulder = Fields[0].Value, Chest = Fields[1].Value, Waist = Fields[2].Value, Hips = Fields[3].Value,
            JacketLength = Fields[4].Value, SleeveLength = Fields[5].Value, TrouserLength = Fields[6].Value, Neck = Fields[7].Value,
            Notes = MeasureNotes
        };
        SavedId = await _service.SaveAsync(new Customer
        {
            Id = _original?.Id ?? 0, FullName = FullName, Phone = Phone, Address = Address, Notes = Notes
        }, measurement);
    }
}

public sealed class ProductEditorViewModel : DialogViewModel
{
    private readonly InventoryService _service;
    private readonly IImageStore _images;
    private readonly Product? _original;
    private Option<ProductKind> _kind;
    private string _code = "";
    private string? _newImage, _preview;
    private bool _removeImage;

    public ProductEditorViewModel(Ui ui, InventoryService service, IImageStore images, Product? original,
        IEnumerable<string> categories, string suggestedCode) : base(ui)
    {
        _service = service; _images = images; _original = original;
        Categories = categories.Concat(new[] { "بدل كلاسيك", "توكسيدو", "بدل أفراح", "إكسسوارات" })
            .Where(c => c.Length > 0).Distinct().OrderBy(c => c).ToList();
        Kinds = Options.Of<ProductKind>(Ar.Kind);
        Conditions = Options.Of<ProductCondition>(Ar.Condition);
        var p = original ?? new Product();
        _kind = Kinds.First(k => k.Value == p.Kind);
        _code = original?.Code ?? suggestedCode;
        Name = p.Name; Category = p.Category; Model = p.Model; Size = p.Size; Color = p.Color; Notes = p.Notes;
        RentalPrice = Text(p.RentalPrice); SalePrice = Text(p.SalePrice); PurchaseCost = Text(p.PurchaseCost);
        Quantity = (original?.Quantity ?? 1).ToString();
        Condition = Conditions.First(c => c.Value == p.Condition);
        Care = Options.CareStates.First(c => c.Value == p.Care);
        _preview = images.Resolve(p.ImageFile);
        PickImageCommand = new RelayCommand(PickImage);
        RemoveImageCommand = new RelayCommand(() => { _newImage = null; _removeImage = true; Preview = null; });
    }

    private static string Text(decimal v) => v > 0 ? Ar.Number(v) : "";

    public override string Title => _original is null ? "إضافة قطعة للمخزون" : "تعديل القطعة";
    public override double Width => 860;
    public int SavedId { get; private set; }

    public Option<ProductKind>[] Kinds { get; }
    public Option<ProductCondition>[] Conditions { get; }
    public Option<CareState>[] CareStates => Options.CareStates;
    public List<string> Categories { get; }

    public Option<ProductKind> Kind
    {
        get => _kind;
        set { if (SetProperty(ref _kind, value)) { OnPropertyChanged(nameof(IsRental)); OnPropertyChanged(nameof(IsRetail)); } }
    }
    public bool IsRental => Kind.Value == ProductKind.Rental;
    public bool IsRetail => !IsRental;
    public string Code { get => _code; set => SetProperty(ref _code, value); }
    public string Name { get; set; }
    public string Category { get; set; }
    public string Model { get; set; }
    public string Size { get; set; }
    public string Color { get; set; }
    public string RentalPrice { get; set; }
    public string SalePrice { get; set; }
    public string PurchaseCost { get; set; }
    public string Quantity { get; set; }
    public Option<ProductCondition> Condition { get; set; }
    public Option<CareState> Care { get; set; }
    public string Notes { get; set; }

    public string? Preview { get => _preview; private set { SetProperty(ref _preview, value); OnPropertyChanged(nameof(HasImage)); OnPropertyChanged(nameof(PickText)); } }
    public bool HasImage => Preview is not null;
    public string PickText => HasImage ? "تغيير الصورة" : "اختيار صورة";
    public IRelayCommand PickImageCommand { get; }
    public IRelayCommand RemoveImageCommand { get; }

    private void PickImage()
    {
        var path = Ui.Dialogs.PickImage();
        if (path is null) return;
        if (!Ui.Dialogs.CanDecodeImage(path))
        {
            Ui.Sounds.Play(UiSound.Warning);
            Error = "تعذر قراءة الصورة. إن كانت بصيغة WebP فثبّت «WebP Image Extensions» من متجر Microsoft، أو استخدم JPG أو PNG.";
            return;
        }
        Error = "";
        _newImage = path;
        _removeImage = false;
        Preview = path;
    }

    protected override async Task SubmitAsync()
    {
        SavedId = await _service.SaveAsync(new Product
        {
            Id = _original?.Id ?? 0, Kind = Kind.Value, Code = Code, Name = Name, Category = Category ?? "", Model = Model,
            Size = Size, Color = Color, Notes = Notes,
            RentalPrice = IsRental ? Input.Amount(RentalPrice, "سعر الإيجار") : 0,
            SalePrice = Input.Amount(SalePrice, "سعر البيع"),
            PurchaseCost = Input.Amount(PurchaseCost, "تكلفة الشراء"),
            Quantity = Input.WholeNumber(Quantity, "الكمية"),
            Condition = Condition.Value, Care = Care.Value
        }, _newImage, _removeImage);
    }
}

public sealed class SaleLineEdit : ObservableObject
{
    private int _quantity = 1;
    private string _price;
    private readonly Action _changed;

    public SaleLineEdit(Product product, Action changed)
    {
        Product = product; _changed = changed; _price = Ar.Number(product.SalePrice);
        MoreCommand = new RelayCommand(() => Quantity++);
        LessCommand = new RelayCommand(() => Quantity--);
    }

    public Product Product { get; }
    public string Name => $"{Product.Name}  ·  {Product.Code}";
    public int Quantity { get => _quantity; set { if (SetProperty(ref _quantity, Math.Clamp(value, 1, Product.Quantity))) _changed(); } }
    public string Price { get => _price; set { if (SetProperty(ref _price, value)) _changed(); } }
    public IRelayCommand MoreCommand { get; }
    public IRelayCommand LessCommand { get; }
}

public sealed record SellChoice(Product Product, string? ImagePath)
{
    public string Name => Product.Name;
    public string Category => string.IsNullOrWhiteSpace(Product.Category) ? "بدون تصنيف" : Product.Category;
    public string Specifications => string.Join("  ·  ", new[]
    {
        Product.Code,
        string.IsNullOrWhiteSpace(Product.Size) ? "" : $"مقاس {Product.Size}",
        string.IsNullOrWhiteSpace(Product.Color) ? "" : Product.Color
    }.Where(value => value.Length > 0));
    public string TypeText => Product.Kind == ProductKind.Rental ? "للإيجار" : "للبيع";
    public string? CareText => Product.Care == CareState.None ? null : Ar.Care(Product.Care);
    public string Price => Ar.Money(Product.SalePrice);
}

public enum SaleProductTypeFilter { Retail, Rental, All }

public sealed class SaleEditorViewModel : DialogViewModel
{
    private readonly SalesService _service;
    private readonly List<SellChoice> _all;
    private string _search = "", _discount = "", _customerName = "";
    private SaleProductTypeFilter _productTypeFilter = SaleProductTypeFilter.All;
    private Option<CareState?> _careFilter = new(null, "كل الحالات");
    private Option<string?> _categoryFilter = new(null, "كل التصنيفات");

    public SaleEditorViewModel(Ui ui, SalesService service, IEnumerable<SellChoice> products) : base(ui)
    {
        _service = service;
        _all = products.ToList();
        CareFilters = new Option<CareState?>[]
        {
            new(null, "كل الحالات"),
            new(CareState.None, "بدون عناية"),
            new(CareState.Cleaning, Ar.Care(CareState.Cleaning)),
            new(CareState.Maintenance, Ar.Care(CareState.Maintenance)),
            new(CareState.Alteration, Ar.Care(CareState.Alteration))
        };
        CategoryFilters = new[] { new Option<string?>(null, "كل التصنيفات") }
            .Concat(_all.Select(item => item.Product.Category).Where(category => !string.IsNullOrWhiteSpace(category))
                .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(category => category)
                .Select(category => new Option<string?>(category, category!))).ToArray();
        _careFilter = CareFilters[0];
        _categoryFilter = CategoryFilters[0];
        Method = Options.Methods[0];
        AddCommand = Commands.For<SellChoice>(Add);
        RemoveCommand = Commands.For<SaleLineEdit>(l => { Lines.Remove(l); Recalculate(); });
        Filter();
    }

    public override string Title => "فاتورة بيع جديدة";
    public override string ConfirmText => "إتمام البيع";
    public override double Width => 1180;
    public override bool CanResize => true;
    public override double PreferredHeight => 760;

    public string CustomerName { get => _customerName; set => SetProperty(ref _customerName, value); }
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) Filter(); } }
    public Option<CareState?>[] CareFilters { get; }
    public Option<string?>[] CategoryFilters { get; }
    public Option<CareState?> CareFilter { get => _careFilter; set { if (value is not null && SetProperty(ref _careFilter, value)) Filter(); } }
    public Option<string?> CategoryFilter { get => _categoryFilter; set { if (value is not null && SetProperty(ref _categoryFilter, value)) Filter(); } }
    public SaleProductTypeFilter ProductTypeFilter
    {
        get => _productTypeFilter;
        set
        {
            if (!SetProperty(ref _productTypeFilter, value)) return;
            OnPropertyChanged(nameof(IsRetailFilter));
            OnPropertyChanged(nameof(IsRentalFilter));
            OnPropertyChanged(nameof(IsAllTypesFilter));
            Filter();
        }
    }
    public bool IsRetailFilter { get => ProductTypeFilter == SaleProductTypeFilter.Retail; set { if (value) ProductTypeFilter = SaleProductTypeFilter.Retail; } }
    public bool IsRentalFilter { get => ProductTypeFilter == SaleProductTypeFilter.Rental; set { if (value) ProductTypeFilter = SaleProductTypeFilter.Rental; } }
    public bool IsAllTypesFilter { get => ProductTypeFilter == SaleProductTypeFilter.All; set { if (value) ProductTypeFilter = SaleProductTypeFilter.All; } }
    public ObservableCollection<SellChoice> Products { get; } = new();
    public ObservableCollection<SaleLineEdit> Lines { get; } = new();
    public bool NoProducts => Products.Count == 0;
    public bool NoLines => Lines.Count == 0;
    public string Discount { get => _discount; set { if (SetProperty(ref _discount, value)) Recalculate(); } }
    public Option<PaymentMethod>[] Methods => Options.Methods;
    public Option<PaymentMethod> Method { get; set; }
    public string Notes { get; set; } = "";
    private static decimal Loose(string t) => Input.TryAmount(t, out var v) ? v : 0;
    public string Total => Ar.Money(Math.Max(0, Lines.Sum(l => Loose(l.Price) * l.Quantity) - Loose(Discount)));

    public IRelayCommand<object> AddCommand { get; }
    public IRelayCommand<object> RemoveCommand { get; }

    private void Filter()
    {
        Products.Reset(_all.Where(item =>
            Input.Matches(Search, item.Product.Name, item.Product.Code, item.Product.Category, item.Product.Size, item.Product.Color) &&
            (ProductTypeFilter == SaleProductTypeFilter.All ||
             ProductTypeFilter == SaleProductTypeFilter.Retail && item.Product.Kind == ProductKind.Retail ||
             ProductTypeFilter == SaleProductTypeFilter.Rental && item.Product.Kind == ProductKind.Rental) &&
            (CareFilter.Value is null || item.Product.Care == CareFilter.Value) &&
            (CategoryFilter.Value is null || string.Equals(item.Product.Category, CategoryFilter.Value, StringComparison.CurrentCultureIgnoreCase))));
        OnPropertyChanged(nameof(NoProducts));
    }

    private void Add(SellChoice? choice)
    {
        if (choice is null) return;
        var line = Lines.FirstOrDefault(l => l.Product.Id == choice.Product.Id);
        if (line is null) Lines.Add(new SaleLineEdit(choice.Product, Recalculate));
        else line.Quantity++;
        Recalculate();
    }

    private void Recalculate() { OnPropertyChanged(nameof(Total)); OnPropertyChanged(nameof(NoLines)); }

    protected override async Task SubmitAsync() => await _service.CreateAsync(new SaleDraft
    {
        CustomerId = null,
        CustomerName = CustomerName,
        Lines = Lines.Select(l => new SaleLine(l.Product.Id, l.Quantity, Input.Amount(l.Price, "سعر البيع"))).ToList(),
        Discount = Input.Amount(Discount, "الخصم"),
        Method = Method.Value,
        Notes = Notes
    });
}
