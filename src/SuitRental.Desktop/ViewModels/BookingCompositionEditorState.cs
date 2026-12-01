using CommunityToolkit.Mvvm.ComponentModel;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.ViewModels;

/// <summary>A catalog product option with current availability feedback for the booking dates.</summary>
public sealed class BookingProductOption : ObservableObject
{
    private bool _isAvailable;
    private bool _isAssigned;
    private string _availabilityMessage = "";
    public required Product Product { get; init; }
    public string? ImagePath { get; init; }
    public bool IsAvailable { get => _isAvailable; set { if (SetProperty(ref _isAvailable, value)) OnPropertyChanged(nameof(CanSelect)); } }
    public bool IsAssigned { get => _isAssigned; set { if (SetProperty(ref _isAssigned, value)) OnPropertyChanged(nameof(CanSelect)); } }
    public bool CanSelect => IsAvailable && !IsAssigned;
    public string AvailabilityMessage { get => _availabilityMessage; set => SetProperty(ref _availabilityMessage, value); }
    public string Display => $"{Product.Name} · {Product.Category} · مقاس {Product.Size} · {Product.Color} · {Ar.Money(Product.RentalPrice)}";
    public BookingProductSnapshot Snapshot => new(Product.Id, Product.Code, Product.Name, Product.RentalPrice,
        Product.Category, Product.Kind, Product.Size, Product.Color);
}

public sealed class BookingComponentEditorState : ObservableObject
{
    private BookingProductSnapshot _selected;
    private bool _removed;
    private BookingProductOption? _replacementChoice;
    private readonly Action _changed;

    public BookingComponentEditorState(BookingOutfitComponent original, BookingProductSnapshot selected,
        bool removed, IReadOnlyList<BookingProductOption> replacements, bool locked, Action changed)
    {
        Original = original; _selected = selected; _removed = removed; ReplacementChoices = replacements;
        IsLocked = locked; _changed = changed;
        _replacementChoice = replacements.FirstOrDefault(x => x.Product.Id == selected.ProductId);
    }

    public BookingOutfitComponent Original { get; }
    public int ComponentId => Original.ComponentId;
    public string Name => Original.OriginalProduct.Name;
    public bool IsRequired => Original.IsRequired;
    public bool IsLocked { get; }
    public IReadOnlyList<BookingProductOption> ReplacementChoices { get; }
    public BookingProductSnapshot SelectedProduct
    {
        get => _selected;
        set
        {
            if (IsLocked || !SetProperty(ref _selected, value)) return;
            OnPropertyChanged(nameof(IsReplaced)); OnPropertyChanged(nameof(SelectedPrice));
            OnPropertyChanged(nameof(StatusLabel)); OnPropertyChanged(nameof(StateLabel)); _changed();
        }
    }
    public bool IsRemoved
    {
        get => _removed;
        set
        {
            if (IsLocked || IsRequired || !SetProperty(ref _removed, value)) return;
            OnPropertyChanged(nameof(IsActive)); OnPropertyChanged(nameof(StatusLabel)); OnPropertyChanged(nameof(StateLabel)); _changed();
        }
    }
    public bool IsReplaced => SelectedProduct.ProductId != Original.OriginalProduct.ProductId;
    public bool IsActive => !IsRemoved;
    public string SelectedPrice => Ar.Money(SelectedProduct.RentalPrice);
    public string StatusLabel => IsRemoved ? "مكون اختياري · تمت الإزالة"
        : IsReplaced ? IsRequired ? "تم تبديل المكون · مطلوب" : "تم تبديل المكون · اختياري"
        : IsRequired ? "المكون الأصلي · مطلوب" : "مكون اختياري";
    public string StateLabel => IsRemoved ? "مكون اختياري · تمت الإزالة"
        : IsReplaced ? $"بديل: {SelectedProduct.Name} · {(IsRequired ? "مطلوب" : "اختياري")}"
        : IsRequired ? "المكون الأصلي · مطلوب" : "مكون اختياري";
    public BookingProductOption? ReplacementChoice
    {
        get => _replacementChoice;
        set { if (SetProperty(ref _replacementChoice, value) && value is not null) SelectedProduct = value.Snapshot; }
    }
}

public sealed class BookingAdditionalProductEditorState : ObservableObject
{
    public BookingAdditionalProductEditorState(BookingProductOption option) => Option = option;
    public BookingProductOption Option { get; }
    public BookingProductSnapshot Product => Option.Snapshot;
    public string Price => Ar.Money(Product.RentalPrice);
}

public sealed class BookingOutfitEditorState : ObservableObject
{
    private decimal _total;
    private string _validationError = "";
    public BookingOutfitEditorState(BookingComposition composition, string? imagePath, bool historicalLocked,
        IReadOnlyList<BookingProductOption> replacements, Action changed)
    {
        Composition = composition; ImagePath = imagePath; IsHistoricalLocked = historicalLocked;
        Components = new System.Collections.ObjectModel.ObservableCollection<BookingComponentEditorState>(
            composition.OriginalComponents.Select(component => new BookingComponentEditorState(component,
                composition.Replacements.FirstOrDefault(r => r.OriginalComponentId == component.ComponentId)?.Product ?? component.OriginalProduct,
                composition.RemovedOptionalComponentIds.Contains(component.ComponentId), replacements, historicalLocked, changed)));
        AdditionalProducts = new System.Collections.ObjectModel.ObservableCollection<BookingAdditionalProductEditorState>(
            composition.AdditionalProducts.Select(p => new BookingAdditionalProductEditorState(new BookingProductOption
            {
                // A saved composition must always resubmit the historical product identity and price.
                Product = new Product { Id = p.Product.ProductId, Code = p.Product.Code, Name = p.Product.Name,
                    Category = p.Product.Category, Kind = p.Product.Kind, Size = p.Product.Size,
                    Color = p.Product.Color, RentalPrice = p.Product.RentalPrice }, IsAvailable = true
            })));
        AdditionalProducts.CollectionChanged += (_, _) => Recalculate(changed);
        foreach (var component in Components) component.PropertyChanged += (_, _) => Recalculate(changed);
        Recalculate(changed);
    }

    public BookingComposition Composition { get; }
    public string? ImagePath { get; }
    public bool IsHistoricalLocked { get; }
    public int OutfitId => Composition.OutfitId;
    public string OutfitName => Composition.OutfitName;
    public string Description { get; init; } = "";
    public OutfitPricingMode PricingMode => Composition.PricingMode;
    public string PricingLabel => PricingMode == OutfitPricingMode.Fixed ? "سعر ثابت للطقم" : "مجموع أسعار المكونات";
    public decimal OriginalConfiguredPrice => Composition.OriginalConfiguredPrice;
    public System.Collections.ObjectModel.ObservableCollection<BookingComponentEditorState> Components { get; }
    public System.Collections.ObjectModel.ObservableCollection<BookingAdditionalProductEditorState> AdditionalProducts { get; }
    public decimal Total => _total;
    public string TotalText => Ar.Money(Total);
    public string ValidationError { get => _validationError; private set => SetProperty(ref _validationError, value); }
    public string EditRestriction => IsHistoricalLocked ? "تكوين الطقم محفوظ كسجل تاريخي ولا يمكن تعديله. يمكن تعديل باقي بيانات الحجز." : "";
    public string ReviewComponents => $"{Composition.Units} طقم × " + string.Join("; ", Components.Select(c => c.StateLabel)
        .Concat(AdditionalProducts.Select(p => $"إضافة {p.Product.Name}")));

    public BookingComposition ToComposition() => new()
    {
        OutfitId = Composition.OutfitId,
        OutfitName = Composition.OutfitName,
        PricingMode = Composition.PricingMode,
        OriginalConfiguredPrice = Composition.OriginalConfiguredPrice,
        Units = Composition.Units,
        OriginalComponents = Composition.OriginalComponents.ToList(),
        Replacements = Components.Where(c => c.IsActive && c.IsReplaced)
            .Select(c => new BookingComponentReplacement(c.ComponentId, c.SelectedProduct)).ToList(),
        RemovedOptionalComponentIds = Components.Where(c => c.IsRemoved).Select(c => c.ComponentId).ToList(),
        AdditionalProducts = AdditionalProducts.Select(p => new BookingAdditionalProduct(p.Product)).ToList()
    };

    private void Recalculate(Action changed)
    {
        try
        {
            _total = BookingCompositionPricing.Calculate(ToComposition());
            ValidationError = "";
        }
        catch (RuleException ex)
        {
            _total = 0;
            ValidationError = ex.Message;
        }
        OnPropertyChanged(nameof(Total)); OnPropertyChanged(nameof(TotalText)); OnPropertyChanged(nameof(ReviewComponents));
        changed();
    }
}

public sealed class OutfitCatalogChoice
{
    private bool _isAvailable;
    private int _availableUnits;
    private string _eligibilityMessage = "";
    public OutfitCatalogChoice(OutfitRow row, IEnumerable<Product> products)
    {
        Row = row;
        var inventory = products.ToDictionary(p => p.Id);
        Summary = string.Join(" · ", row.Outfit.Components.OrderBy(c => c.DisplayOrder).Select(c =>
        {
            var p = inventory.GetValueOrDefault(c.ProductId);
            return p is null ? "قطعة مخزون غير موجودة" : $"{p.Name} ({p.Size}){(c.IsRequired ? " *" : "")}";
        }));
        _isAvailable = row.Outfit.Components.Count > 0 && row.Outfit.Components.All(c =>
            inventory.TryGetValue(c.ProductId, out var p) && p.Kind == ProductKind.Rental && !p.IsArchived && p.Quantity > 0);
        _availableUnits = _isAvailable ? int.MaxValue : 0;
        _eligibilityMessage = _isAvailable ? "" : "غير متاح: يحتوي الطقم على مكون غير مؤهل للإيجار.";
    }
    public OutfitRow Row { get; }
    public ReadyMadeOutfit Outfit => Row.Outfit;
    public string Name => Outfit.Name;
    public string Description => Outfit.Description;
    public string Summary { get; }
    public bool CanBook => IsAvailable;
    public bool IsAvailable { get => _isAvailable; private set => _isAvailable = value; }
    public int AvailableUnits => _availableUnits;
    public string AvailabilityLabel => IsAvailable ? (AvailableUnits == int.MaxValue ? "متاح" : $"متاح: {AvailableUnits}") : "غير متاح";
    public string EligibilityMessage => _eligibilityMessage;
    public void SetAvailability(int units, string reason = "")
    {
        IsAvailable = units > 0;
        _availableUnits = Math.Max(0, units);
        _eligibilityMessage = IsAvailable ? "" : reason.Length > 0 ? reason : "غير متاح: الكمية المتاحة لا تكفي للعدد المطلوب.";
    }
    public string Price => Ar.Money(Row.Price);
    public string PricingMode => Outfit.PricingMode == OutfitPricingMode.Fixed ? "سعر ثابت" : "مجموع المكونات";
    public string? ImagePath => Row.ImagePath;
}
