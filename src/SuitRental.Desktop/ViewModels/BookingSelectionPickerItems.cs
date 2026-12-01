using CommunityToolkit.Mvvm.ComponentModel;
using SuitRental.Application;

namespace SuitRental.Desktop.ViewModels;

public sealed record BookingSelectionSummaryRow(string Name, string Price);

public sealed class BookingOutfitPickerItem : ObservableObject
{
    private bool _isSelected;
    private int _units;
    private readonly Action<BookingOutfitPickerItem, bool> _changed;
    private readonly Action<BookingOutfitPickerItem> _unitsChanged;

    public BookingOutfitPickerItem(OutfitCatalogChoice choice, bool confirmed, bool canSelect,
        bool selected, int units, Action<BookingOutfitPickerItem, bool> changed, Action<BookingOutfitPickerItem> unitsChanged)
    {
        Choice = choice;
        IsConfirmed = confirmed;
        CanSelect = canSelect && !confirmed;
        _isSelected = selected;
        _units = Math.Max(1, units);
        _changed = changed;
        _unitsChanged = unitsChanged;
    }

    public OutfitCatalogChoice Choice { get; }
    public int OutfitId => Choice.Outfit.Id;
    public string Name => Choice.Name;
    public string Description => Choice.Description;
    public string Summary => Choice.Summary;
    public string PricingMode => Choice.PricingMode;
    public string Price => Choice.Price;
    public string AvailabilityLabel => Choice.AvailabilityLabel;
    public string AvailabilityMessage => Choice.EligibilityMessage;
    public int AvailableUnits => Choice.AvailableUnits;
    public bool IsAvailable => Choice.IsAvailable;
    public int Units { get => _units; set { if (IsConfirmed) return; var safe = Math.Clamp(value, 1, Math.Max(1, AvailableUnits)); if (SetProperty(ref _units, safe)) _unitsChanged(this); } }
    public bool ShowUnits => IsSelected && !IsConfirmed;
    public string? ImagePath => Choice.ImagePath;
    public bool IsConfirmed { get; }
    public bool CanSelect { get; }
    public bool CanToggle => !IsConfirmed && (_isSelected || CanSelect);
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!CanToggle || !SetProperty(ref _isSelected, value)) return;
            _changed(this, value);
        }
    }
}

public sealed class BookingProductPickerItem : ObservableObject
{
    private bool _isSelected;
    private readonly Action<BookingProductPickerItem, bool> _changed;

    public BookingProductPickerItem(BookingProductOption option, bool confirmed, bool selected,
        Action<BookingProductPickerItem, bool> changed)
    {
        Option = option;
        IsConfirmed = confirmed;
        CanSelect = !confirmed && option.IsAvailable && !option.IsAssigned;
        _isSelected = selected;
        _changed = changed;
    }

    public BookingProductOption Option { get; }
    public int ProductId => Option.Product.Id;
    public string Name => Option.Product.Name;
    public string Category => Option.Product.Category;
    public string Size => Option.Product.Size;
    public string Color => Option.Product.Color;
    public string Price => Ar.Money(Option.Product.RentalPrice);
    public string Details => string.Join(" · ", new[] { Category, Size.Length > 0 ? $"مقاس {Size}" : "", Color }
        .Where(value => value.Length > 0));
    public string AvailabilityMessage => Option.AvailabilityMessage;
    public string? ImagePath => Option.ImagePath;
    public bool IsConfirmed { get; }
    public bool CanSelect { get; }
    public bool CanToggle => !IsConfirmed && CanSelect;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!CanToggle || !SetProperty(ref _isSelected, value)) return;
            _changed(this, value);
        }
    }
}
