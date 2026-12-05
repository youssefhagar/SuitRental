using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.ViewModels;

/// <summary>A suit in the booking editor's picker.</summary>
public sealed class SuitChoice : ObservableObject
{
    private bool _isSelected, _isAvailable;
    private int _availableQuantity = 1;
    private string _message = "";
    private Tone _tone;

    public SuitChoice(Product product, string? imagePath) { Product = product; ImagePath = imagePath; }

    public Product Product { get; }
    public string? ImagePath { get; }
    public string Name => Product.Name;
    public string Details => $"{Product.Category} · مقاس {Product.Size} · {Product.Color}";
    public string Price => Ar.Money(Product.RentalPrice);
    public bool IsSelected { get => _isSelected; set { SetProperty(ref _isSelected, value); OnPropertyChanged(nameof(CanToggle)); OnPropertyChanged(nameof(ToggleText)); } }
    public bool IsAvailable { get => _isAvailable; set { SetProperty(ref _isAvailable, value); OnPropertyChanged(nameof(CanToggle)); } }
    public int AvailableQuantity { get => _availableQuantity; set => SetProperty(ref _availableQuantity, Math.Max(0, value)); }
    public string Message { get => _message; set => SetProperty(ref _message, value); }
    public Tone Tone { get => _tone; set => SetProperty(ref _tone, value); }
    public bool CanToggle => IsSelected || IsAvailable;
    public string ToggleText => IsSelected ? "إزالة" : "إضافة";
}

public sealed class LineEdit : ObservableObject
{
    private int _quantity;
    public LineEdit(SuitChoice suit, decimal price, string notes, int quantity = 1)
    { Suit = suit; Price = Ar.Number(price); Notes = notes; _quantity = Math.Max(1, quantity); }

    public SuitChoice Suit { get; }
    public string Notes { get; set; }
    public string Price { get; }
    public int Quantity
    {
        get => _quantity;
        set { var safe = Math.Clamp(value, 1, Math.Max(1, Suit.AvailableQuantity)); SetProperty(ref _quantity, safe); }
    }
}

public sealed record OutfitPriceRow(int OutfitId, string Name, OutfitPricingMode PricingMode, decimal Total)
{
    public string TotalText => Ar.Money(Total);
}

public sealed class BookingEditorViewModel : DialogViewModel
{
    private readonly BookingService _bookings;
    private readonly CustomerService _customers;
    private readonly InventoryService _inventory;
    private readonly SettingsService _settings;
    private readonly ReadyMadeOutfitService _outfits;
    private readonly IImageStore _images;
    private readonly IClock _clock;

    private Booking? _original;
    private List<Booking> _allBookings = new();
    private readonly List<SuitChoice> _allSuits = new();
    private int _buffer = 1;
    private int _customerRequest;

    private DateTime? _pickup, _return;
    private Customer? _customer;
    private string _customerSearch = "", _suitSearch = "", _outfitSearch = "", _productSearch = "";
    private string _newCustomerName = "", _newCustomerPhone = "", _newCustomerAddress = "", _inlineCustomerError = "";
    private bool _isOutfitPickerOpen, _isIndependentProductPickerOpen;
    private string _pickerError = "";
    private string _productPickerCategory = "الكل";
    private readonly HashSet<int> _pendingOutfitIds = new();
    private readonly Dictionary<int, int> _pendingOutfitUnits = new();
    private readonly HashSet<int> _pendingProductIds = new();
    private string _selectionError = "";
    private OutfitCatalogChoice? _selectedOutfit;
    private BookingProductOption? _selectedIndependentProduct;
    private bool _availableOnly = true;
    private Option<string> _outfitAvailabilityFilter = new("الكل", "الكل");
    private string _discount = "", _extra = "", _extraNote = "", _notes = "", _deposit = "";
    private Option<PaymentMethod> _depositMethod = Options.Methods[0];

    public BookingEditorViewModel(Ui ui, BookingService bookings, CustomerService customers, InventoryService inventory,
        SettingsService settings, ReadyMadeOutfitService outfits, IImageStore images, IClock clock) : base(ui)
    {
        _bookings = bookings; _customers = customers; _inventory = inventory; _settings = settings; _outfits = outfits; _images = images; _clock = clock;
        CustomerPagination.PageChanged += (_, _) => _ = LoadCustomerResultsAsync();
        OutfitCompositions.CollectionChanged += (_, _) =>
        {
            Recalculate();
            if (_allSuits.Count > 0) RefreshAvailability();
            else FilterSuits();
        };
        Lines.CollectionChanged += (_, e) =>
        {
            if (e.OldItems is not null)
                foreach (LineEdit line in e.OldItems) line.PropertyChanged -= OnLineChanged;
            if (e.NewItems is not null)
                foreach (LineEdit line in e.NewItems) line.PropertyChanged += OnLineChanged;
            Recalculate();
            if (_allSuits.Count > 0) RefreshAvailability();
        };
        PickCustomerCommand = Commands.For<CustomerRow>(r => Customer = r.Customer);
        ChangeCustomerCommand = new RelayCommand(() => Customer = null);
        AddOutfitCommand = new RelayCommand<OutfitCatalogChoice>(AddOutfit);
        OpenOutfitPickerCommand = new RelayCommand(OpenOutfitPicker, () => SuitsEditable);
        OpenIndependentProductPickerCommand = new RelayCommand(OpenIndependentProductPicker, () => SuitsEditable);
        ConfirmOutfitPickerCommand = new RelayCommand(ConfirmOutfitPicker);
        ConfirmIndependentProductPickerCommand = new RelayCommand(ConfirmIndependentProductPicker);
        CancelSelectionPickerCommand = new RelayCommand(CancelSelectionPicker);
        RemoveOutfitCommand = new RelayCommand<BookingOutfitEditorState>(RemoveOutfit);
        AddIndependentProductCommand = new RelayCommand(AddIndependentProduct);
        RemoveIndependentProductCommand = Commands.For<LineEdit>(l => Toggle(l.Suit));
        ToggleSuitCommand = Commands.For<SuitChoice>(Toggle);
        RemoveLineCommand = Commands.For<LineEdit>(l => Toggle(l.Suit));
    }

    public override string Title => _original is null ? "حجز جديد" : $"تعديل الحجز {_original.Number}";
    public override string ConfirmText => _original is null ? "تأكيد الحجز" : "حفظ التعديلات";
    public override double Width => 1120;
    public bool IsNew => _original is null;
    /// <summary>After delivery the suits and pickup date can no longer change.</summary>
    public bool SuitsEditable => _original?.Status != BookingStatus.Delivered;

    public ObservableCollection<CustomerRow> CustomerResults { get; } = new();
    public PaginationViewModel CustomerPagination { get; } = new();
    public ObservableCollection<SuitChoice> Suits { get; } = new();
    public ObservableCollection<LineEdit> Lines { get; } = new();
    public ObservableCollection<BookingOutfitEditorState> OutfitCompositions { get; } = new();
    public ObservableCollection<OutfitPriceRow> OutfitPrices { get; } = new();
    public ObservableCollection<OutfitCatalogChoice> OutfitChoices { get; } = new();
    public ObservableCollection<BookingProductOption> ProductOptions { get; } = new();
    public ObservableCollection<BookingProductOption> IndependentProducts { get; } = new();
    public ObservableCollection<BookingOutfitPickerItem> OutfitPickerItems { get; } = new();
    public Option<string>[] OutfitAvailabilityFilters { get; } = [new("الكل", "الكل"), new("متاح", "المتاح فقط"), new("غير متاح", "غير المتاح فقط")];
    public Option<string> OutfitAvailabilityFilter
    {
        get => _outfitAvailabilityFilter;
        set { if (value is not null && SetProperty(ref _outfitAvailabilityFilter, value)) RefreshOutfitPickerItems(); }
    }
    public ObservableCollection<BookingProductPickerItem> ProductPickerItems { get; } = new();
    public ObservableCollection<string> ProductPickerCategories { get; } = new();
    public ObservableCollection<BookingSelectionSummaryRow> OutfitPickerSelectionSummary { get; } = new();
    public ObservableCollection<BookingSelectionSummaryRow> ProductPickerSelectionSummary { get; } = new();
    public IReadOnlyList<Product> CompositionProducts { get; private set; } = [];
    public bool IsCompositionAware { get; private set; }
    public string? CompositionHistoryError { get; private set; }
    public bool CustomerPickerVisible => Customer is null;
    public string DraftCustomerName => Customer?.FullName ?? NewCustomerName.Trim();
    public string DraftCustomerPhone => Customer?.Phone ?? CustomerService.NormalizePhone(NewCustomerPhone);
    public string DraftCustomerAddress => Customer?.Address ?? NewCustomerAddress.Trim();
    public string NewCustomerName { get => _newCustomerName; set { if (SetProperty(ref _newCustomerName, value)) OnPropertyChanged(nameof(DraftCustomerName)); } }
    public string NewCustomerPhone { get => _newCustomerPhone; set { if (SetProperty(ref _newCustomerPhone, value)) OnPropertyChanged(nameof(DraftCustomerPhone)); } }
    public string NewCustomerAddress { get => _newCustomerAddress; set { if (SetProperty(ref _newCustomerAddress, value)) OnPropertyChanged(nameof(DraftCustomerAddress)); } }
    public string InlineCustomerError { get => _inlineCustomerError; set => SetProperty(ref _inlineCustomerError, value); }
    public string SelectionError { get => _selectionError; set => SetProperty(ref _selectionError, value); }
    public bool IsOutfitPickerOpen { get => _isOutfitPickerOpen; private set => SetProperty(ref _isOutfitPickerOpen, value); }
    public bool IsIndependentProductPickerOpen { get => _isIndependentProductPickerOpen; private set => SetProperty(ref _isIndependentProductPickerOpen, value); }
    public string PickerError { get => _pickerError; private set => SetProperty(ref _pickerError, value); }
    public string OutfitPickerCount => $"تم تحديد {_pendingOutfitIds.Count} طقم";
    public string ProductPickerCount => $"تم تحديد {_pendingProductIds.Count} قطعة";
    public string OutfitPickerTotal => Ar.Money(_pendingOutfitIds.Sum(id => OutfitSelectionPrice(id) * _pendingOutfitUnits.GetValueOrDefault(id, 1)));
    public string ProductPickerTotal => Ar.Money(ProductOptions.Where(x => _pendingProductIds.Contains(x.Product.Id)).Sum(x => x.Product.RentalPrice));
    public string ProductPickerCategory
    {
        get => _productPickerCategory;
        set { if (SetProperty(ref _productPickerCategory, value)) RefreshProductPickerItems(); }
    }
    public string OutfitSearch { get => _outfitSearch; set { if (SetProperty(ref _outfitSearch, value)) FilterOutfits(); } }
    public string ProductSearch { get => _productSearch; set { if (SetProperty(ref _productSearch, value)) FilterProducts(); } }
    public OutfitCatalogChoice? SelectedOutfit { get => _selectedOutfit; set => SetProperty(ref _selectedOutfit, value); }
    public BookingProductOption? SelectedIndependentProduct { get => _selectedIndependentProduct; set => SetProperty(ref _selectedIndependentProduct, value); }
    public bool HasOutfits => OutfitChoices.Count > 0;
    public bool HasSelectedOutfits => OutfitCompositions.Count > 0;
    public bool HasIndependentProducts => Lines.Count > 0;
    public Option<PaymentMethod>[] Methods => Options.Methods;

    public IRelayCommand<object> PickCustomerCommand { get; }
    public IRelayCommand ChangeCustomerCommand { get; }
    public IRelayCommand<OutfitCatalogChoice> AddOutfitCommand { get; }
    public IRelayCommand OpenOutfitPickerCommand { get; }
    public IRelayCommand OpenIndependentProductPickerCommand { get; }
    public IRelayCommand ConfirmOutfitPickerCommand { get; }
    public IRelayCommand ConfirmIndependentProductPickerCommand { get; }
    public IRelayCommand CancelSelectionPickerCommand { get; }
    public IRelayCommand<BookingOutfitEditorState> RemoveOutfitCommand { get; }
    public IRelayCommand AddIndependentProductCommand { get; }
    public IRelayCommand<LineEdit> RemoveIndependentProductCommand { get; }
    public IRelayCommand<object> ToggleSuitCommand { get; }
    public IRelayCommand<object> RemoveLineCommand { get; }

    public DateTime? Pickup
    {
        get => _pickup;
        set
        {
            if (!SetProperty(ref _pickup, value)) return;
            if (value is not null && (_return is null || _return < value)) Return = value.Value.AddDays(1);
            RefreshAvailability();
        }
    }
    public DateTime? Return { get => _return; set { if (SetProperty(ref _return, value)) RefreshAvailability(); } }

    public Customer? Customer
    {
        get => _customer;
        private set
        {
            SetProperty(ref _customer, value);
            OnPropertyChanged(nameof(HasCustomer));
            OnPropertyChanged(nameof(CustomerName));
            OnPropertyChanged(nameof(CustomerPhone));
            OnPropertyChanged(nameof(MeasurementSummary));
            OnPropertyChanged(nameof(CustomerPickerVisible));
            OnPropertyChanged(nameof(DraftCustomerName));
            OnPropertyChanged(nameof(DraftCustomerPhone));
            OnPropertyChanged(nameof(DraftCustomerAddress));
        }
    }
    public bool HasCustomer => Customer is not null;
    public string CustomerName => Customer?.FullName ?? "";
    public string CustomerPhone => Customer?.Phone ?? "";
    public string MeasurementSummary => Measurements.Summary(Customer?.LatestMeasurement);

    public string CustomerSearch { get => _customerSearch; set { if (SetProperty(ref _customerSearch, value)) ApplyCustomerSearch(); } }
    public string SuitSearch { get => _suitSearch; set { if (SetProperty(ref _suitSearch, value)) FilterSuits(); } }
    public bool AvailableOnly { get => _availableOnly; set { if (SetProperty(ref _availableOnly, value)) FilterSuits(); } }
    public bool NoSuits => Suits.Count == 0;
    public bool NoLines => Lines.Count == 0;

    public string Discount { get => _discount; set { if (SetProperty(ref _discount, value)) Recalculate(); } }
    public string Extra { get => _extra; set { if (SetProperty(ref _extra, value)) Recalculate(); } }
    public string ExtraNote { get => _extraNote; set => SetProperty(ref _extraNote, value); }
    public string Notes { get => _notes; set => SetProperty(ref _notes, value); }
    public string Deposit { get => _deposit; set { if (SetProperty(ref _deposit, value)) Recalculate(); } }
    public Option<PaymentMethod> DepositMethod { get => _depositMethod; set => SetProperty(ref _depositMethod, value); }

    private static decimal Loose(string text) => Input.TryAmount(text, out var v) ? v : 0;
    private void OnLineChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LineEdit.Quantity)) return;
        Recalculate();
        RefreshAvailability();
    }
    private decimal SubtotalValue => Money.Round(Lines.Sum(l => Money.Round(Loose(l.Price)) * l.Quantity) +
        OutfitCompositions.Sum(c => c.Total));
    private decimal TotalValue => Math.Max(0, SubtotalValue - Loose(Discount) + Loose(Extra));
    private decimal PaidValue => _original?.Collected ?? Loose(Deposit);
    public string Subtotal => Ar.Money(SubtotalValue);
    public string Total => Ar.Money(TotalValue);
    public string Paid => Ar.Money(PaidValue);
    public string Remaining => Ar.Money(Math.Max(0, TotalValue - PaidValue));
    public string Duration => Pickup is { } a && Return is { } b && b >= a ? $"مدة الإيجار: {(b.Date - a.Date).Days + 1} يوم" : "";

    public async Task InitializeAsync(Booking? original, int? customerId, int? productId)
    {
        _original = original;
        Lines.Clear();
        OutfitCompositions.Clear();
        CompositionHistoryError = null;
        IsCompositionAware = original?.OutfitSnapshots.Count > 0;
        _allBookings = await _bookings.ListAsync();
        await LoadCustomerResultsAsync();
        _buffer = (await _settings.GetAsync()).CleaningBufferDays;
        var inventoryRows = Authorization.Allows("ViewInventory") ? await _inventory.ListAsync() : new List<ProductRow>();

        if (Authorization.Allows("ViewOutfits") && Authorization.Allows("ViewInventory"))
        {
            CompositionProducts = inventoryRows.Select(r => r.Product).ToList();
            _outfitRows.Clear();
            _outfitRows.AddRange((await _outfits.ListAsync(active: true)).Select(r => new OutfitCatalogChoice(r, CompositionProducts)));
            OutfitChoices.Reset(_outfitRows);
            OnPropertyChanged(nameof(CompositionProducts));
        }

        if (CompositionProducts.Count == 0) CompositionProducts = inventoryRows.Select(r => r.Product).ToList();
        _allSuits.Clear();
        foreach (var product in inventoryRows.Select(r => r.Product).Where(p => p.Kind == ProductKind.Rental))
            _allSuits.Add(new SuitChoice(product, _images.Resolve(product.ImageFile)));
        ProductOptions.Reset(_allSuits.Select(s => new BookingProductOption { Product = s.Product, ImagePath = s.ImagePath }));
        ProductPickerCategories.Reset(new[] { "الكل" }.Concat(ProductOptions
            .Where(x => !x.Product.IsArchived && x.Product.Quantity > 0).Select(x => x.Product.Category)
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase)));
        ProductPickerCategory = "الكل";
        FilterOutfits();

        if (original is { OutfitSnapshots.Count: > 0 })
        {
            try
            {
                var imagesByOutfit = new Dictionary<int, string?>();
                try
                {
                    foreach (var row in await _outfits.ListAsync()) imagesByOutfit[row.Outfit.Id] = row.ImagePath;
                }
                catch (Exception ex) { Ui.Log.Write(ex); }
                foreach (var composition in BookingCompositionDraftMapper.FromSavedBooking(original))
                {
                    imagesByOutfit.TryGetValue(composition.OutfitId, out var imagePath);
                    OutfitCompositions.Add(new BookingOutfitEditorState(composition, imagePath, true, ProductOptions.ToList(), Recalculate));
                }
            }
            catch (RuleException ex)
            {
                CompositionHistoryError = ex.Message;
                OnPropertyChanged(nameof(CompositionHistoryError));
            }
        }

        var today = _clock.Today;
        _pickup = (original?.PickupDate ?? today).ToDateTime(TimeOnly.MinValue);
        _return = (original?.ReturnDate ?? today.AddDays(1)).ToDateTime(TimeOnly.MinValue);
        OnPropertyChanged(nameof(Pickup));
        OnPropertyChanged(nameof(Return));

        if (original is not null)
        {
            Customer = original.Customer ?? (Authorization.Allows("ViewCustomers")
                ? await _customers.GetPickerCustomerAsync(original.CustomerId) : null);
            foreach (var item in original.Items)
            {
                if (item.OutfitIdSnapshot is int outfitId && original.OutfitSnapshots.Any(x => x.OutfitIdSnapshot == outfitId))
                    continue;
                var suit = _allSuits.FirstOrDefault(s => s.Product.Id == item.ProductId);
                if (suit is null) continue;
                suit.IsSelected = true;
                Lines.Add(new LineEdit(suit, item.Price, item.Notes, item.Quantity));
            }
            _discount = original.Discount > 0 ? Ar.Number(original.Discount) : "";
            _extra = original.ExtraCharges > 0 ? Ar.Number(original.ExtraCharges) : "";
            _extraNote = original.ExtraChargesNote;
            _notes = original.Notes;
        }
        else if (customerId is not null)
        {
            Customer = Authorization.Allows("ViewCustomers") ? await _customers.GetPickerCustomerAsync(customerId.Value) : null;
        }

        RefreshAvailability();
        if (productId is not null && _allSuits.FirstOrDefault(s => s.Product.Id == productId) is { IsAvailable: true } chosen)
            Toggle(chosen);
        Recalculate();
        FilterProducts();
    }

    private void ApplyCustomerSearch()
    {
        var onFirstPage = CustomerPagination.CurrentPage == 1;
        CustomerPagination.ResetToFirstPage();
        if (onFirstPage) _ = LoadCustomerResultsAsync();
    }

    private async Task LoadCustomerResultsAsync()
    {
        if (!Authorization.Allows("ViewCustomers"))
        {
            CustomerResults.Clear(); CustomerPagination.SetTotalItems(0); return;
        }
        var request = ++_customerRequest;
        var page = await _customers.ListPageAsync(CustomerSearch, CustomerPagination.CurrentPage, CustomerPagination.PageSize);
        if (request != _customerRequest) return;
        CustomerPagination.SetTotalItems(page.TotalItems);
        CustomerResults.Reset(page.Items);
    }

    private void FilterSuits()
    {
        Suits.Reset(_allSuits
            .Where(s => !SelectedCompositionProductIds.Contains(s.Product.Id))
            .Where(s => !AvailableOnly || s.IsAvailable || s.IsSelected)
            .Where(s => Input.Matches(SuitSearch, s.Product.Name, s.Product.Code, s.Product.Size, s.Product.Color, s.Product.Category, s.Product.Model))
            .OrderByDescending(s => s.IsAvailable).ThenBy(s => s.Product.Code));
        OnPropertyChanged(nameof(NoSuits));
    }

    private void FilterOutfits()
    {
        var search = OutfitSearch;
        OutfitChoices.Reset(_outfitRows.Where(x => Input.Matches(search, x.Name, x.Description, x.Summary)));
        if (IsOutfitPickerOpen) RefreshOutfitPickerItems();
        OnPropertyChanged(nameof(HasOutfits));
    }

    private readonly List<OutfitCatalogChoice> _outfitRows = new();

    private void FilterProducts()
    {
        var selected = Lines.Select(l => l.Suit.Product.Id).Concat(SelectedCompositionProductIds).ToHashSet();
        foreach (var option in ProductOptions) option.IsAssigned = selected.Contains(option.Product.Id);
        var found = ProductOptions.Where(p => p.IsAvailable && !selected.Contains(p.Product.Id) &&
            Input.Matches(ProductSearch, p.Product.Name, p.Product.Code, p.Product.Category, p.Product.Model, p.Product.Size, p.Product.Color)).ToList();
        IndependentProducts.Reset(found);
        if (IsIndependentProductPickerOpen) RefreshProductPickerItems();
    }

    private void OpenOutfitPicker()
    {
        if (!SuitsEditable) return;
        IsIndependentProductPickerOpen = false;
        _pendingOutfitIds.Clear();
        _pendingOutfitUnits.Clear();
        foreach (var state in OutfitCompositions) { _pendingOutfitIds.Add(state.OutfitId); _pendingOutfitUnits[state.OutfitId] = state.ToComposition().Units; }
        PickerError = "";
        IsOutfitPickerOpen = true;
        RefreshOutfitPickerItems();
        OnPropertyChanged(nameof(OutfitPickerCount));
    }

    private void OpenIndependentProductPicker()
    {
        if (!SuitsEditable) return;
        IsOutfitPickerOpen = false;
        _pendingProductIds.Clear();
        foreach (var line in Lines) _pendingProductIds.Add(line.Suit.Product.Id);
        PickerError = "";
        IsIndependentProductPickerOpen = true;
        RefreshProductPickerItems();
        OnPropertyChanged(nameof(ProductPickerCount));
    }

    private void RefreshOutfitPickerItems()
    {
        var selected = _pendingOutfitIds;
        var confirmed = OutfitCompositions.Select(x => x.OutfitId).ToHashSet();
        RefreshOutfitAvailability();
        OutfitPickerItems.Reset(_outfitRows
            .Where(x => Input.Matches(OutfitSearch, x.Name, x.Description, x.Summary))
            .Where(x => OutfitAvailabilityFilter.Value == "الكل" ||
                (OutfitAvailabilityFilter.Value == "متاح" ? x.IsAvailable : !x.IsAvailable))
            .Select(choice => new BookingOutfitPickerItem(choice, confirmed.Contains(choice.Outfit.Id),
                choice.CanBook && !choice.Outfit.Components.Any(component =>
                    SelectedBookingProductIds().Contains(component.ProductId)), selected.Contains(choice.Outfit.Id),
                _pendingOutfitUnits.GetValueOrDefault(choice.Outfit.Id, 1), OutfitSelectionChanged, OutfitUnitsChanged)));
        RefreshOutfitPickerSummary();
    }

    private void RefreshOutfitAvailability()
    {
        if (Pickup is not { } from || Return is not { } to || to < from)
        {
            foreach (var choice in _outfitRows) choice.SetAvailability(0, "غير متاح: حدد تاريخ الاستلام والإرجاع أولًا.");
            return;
        }
        var fromDate = DateOnly.FromDateTime(from);
        var toDate = DateOnly.FromDateTime(to);
        var today = _clock.Today;
        // The booking being edited is excluded by Availability.QuantityFor. Count its
        // other draft selections here, while each outfit choice's own selected units are
        // handled separately below so they are not subtracted from their own capacity.
        var draftUse = Lines.SelectMany(x => Enumerable.Repeat(x.Suit.Product.Id, x.Quantity)).ToList();
        foreach (var choice in _outfitRows)
        {
            var min = int.MaxValue;
            string reason = "";
            var pendingUse = _pendingOutfitIds.Where(id => id != choice.Outfit.Id)
                .SelectMany(id =>
                {
                    var state = OutfitCompositions.FirstOrDefault(x => x.OutfitId == id);
                    if (state is not null)
                    {
                        var composition = state.ToComposition();
                        var removed = composition.RemovedOptionalComponentIds.ToHashSet();
                        var replacements = composition.Replacements.ToDictionary(x => x.OriginalComponentId, x => x.Product.ProductId);
                        return composition.OriginalComponents.Where(x => !removed.Contains(x.ComponentId))
                            .Select(x => replacements.GetValueOrDefault(x.ComponentId, x.OriginalProduct.ProductId))
                            .Concat(composition.AdditionalProducts.Select(x => x.Product.ProductId))
                            .SelectMany(productId => Enumerable.Repeat(productId, composition.Units));
                    }
                    var other = _outfitRows.FirstOrDefault(x => x.Outfit.Id == id);
                    return (other?.Outfit.Components.Select(x => x.ProductId) ?? Enumerable.Empty<int>())
                        .SelectMany(productId => Enumerable.Repeat(productId, _pendingOutfitUnits.GetValueOrDefault(id, 1)));
                }).ToList();
            foreach (var component in choice.Outfit.Components)
            {
                var product = CompositionProducts.FirstOrDefault(p => p.Id == component.ProductId);
                if (product is null || product.Kind != ProductKind.Rental || product.IsArchived)
                { min = 0; reason = "غير متاح: أحد مكونات الطقم غير مؤهل للإيجار."; break; }
                var units = Availability.QuantityFor(product, _allBookings, fromDate, toDate, today, _buffer, _original?.Id).AvailableQuantity;
                var componentAvailability = Availability.Check(product, _allBookings, fromDate, toDate, today, _buffer, _original?.Id);
                if (!componentAvailability.IsAvailable)
                {
                    units = 0;
                    reason = componentAvailability.Message;
                }
                units -= draftUse.Count(id => id == product.Id) + pendingUse.Count(id => id == product.Id);
                if (units < min) min = units;
                if (units < 1) reason = $"غير متاح: لا توجد كمية كافية من {product.Name}{(product.Size.Length > 0 ? $" مقاس {product.Size}" : "")}.";
            }
            choice.SetAvailability(Math.Max(0, min == int.MaxValue ? 0 : min), reason);
        }
    }

    private void RefreshOutfitPickerSummary()
    {
        OutfitPickerSelectionSummary.Reset(_pendingOutfitIds.Select(id => new BookingSelectionSummaryRow(
            OutfitCompositions.FirstOrDefault(x => x.OutfitId == id)?.OutfitName ?? _outfitRows.FirstOrDefault(x => x.Outfit.Id == id)?.Name ?? "",
            $"{_pendingOutfitUnits.GetValueOrDefault(id, 1)} × {Ar.Money(OutfitSelectionPrice(id))}")).Where(x => x.Name.Length > 0));
        OnPropertyChanged(nameof(OutfitPickerCount));
        OnPropertyChanged(nameof(OutfitPickerTotal));
    }

    private void RefreshProductPickerItems()
    {
        var confirmed = Lines.Select(x => x.Suit.Product.Id).ToHashSet();
        ProductPickerItems.Reset(ProductOptions
            .Where(option => Input.Matches(ProductSearch, option.Product.Name, option.Product.Code,
                option.Product.Category, option.Product.Model, option.Product.Size, option.Product.Color))
            .Where(option => ProductPickerCategory == "الكل" || string.Equals(option.Product.Category, ProductPickerCategory, StringComparison.CurrentCultureIgnoreCase))
            .Where(option => !SelectedCompositionProductIds.Contains(option.Product.Id) || confirmed.Contains(option.Product.Id))
            .Select(option => new BookingProductPickerItem(option, confirmed.Contains(option.Product.Id),
                _pendingProductIds.Contains(option.Product.Id), ProductSelectionChanged)));
        RefreshProductPickerSummary();
    }

    private void RefreshProductPickerSummary()
    {
        ProductPickerSelectionSummary.Reset(ProductOptions.Where(x => _pendingProductIds.Contains(x.Product.Id))
            .Select(x => new BookingSelectionSummaryRow(x.Product.Name, Ar.Money(x.Product.RentalPrice))));
        OnPropertyChanged(nameof(ProductPickerCount));
        OnPropertyChanged(nameof(ProductPickerTotal));
    }

    private decimal OutfitSelectionPrice(int outfitId)
    {
        var composition = OutfitCompositions.FirstOrDefault(x => x.OutfitId == outfitId);
        return composition is null ? _outfitRows.FirstOrDefault(x => x.Outfit.Id == outfitId)?.Row.Price ?? 0m
            : composition.Total / Math.Max(1, composition.ToComposition().Units);
    }

    private void OutfitSelectionChanged(BookingOutfitPickerItem item, bool selected)
    {
        if (selected) _pendingOutfitIds.Add(item.OutfitId);
        else { _pendingOutfitIds.Remove(item.OutfitId); _pendingOutfitUnits.Remove(item.OutfitId); }
        if (selected) _pendingOutfitUnits[item.OutfitId] = item.Units;
        RefreshOutfitPickerSummary();
        if (IsOutfitPickerOpen) RefreshOutfitPickerItems();
    }

    private void OutfitUnitsChanged(BookingOutfitPickerItem item)
    {
        _pendingOutfitUnits[item.OutfitId] = item.Units;
        RefreshOutfitPickerSummary();
        if (IsOutfitPickerOpen) RefreshOutfitPickerItems();
    }

    private void ProductSelectionChanged(BookingProductPickerItem item, bool selected)
    {
        if (selected) _pendingProductIds.Add(item.ProductId);
        else _pendingProductIds.Remove(item.ProductId);
        RefreshProductPickerSummary();
    }

    private void ConfirmOutfitPicker()
    {
        if (!SuitsEditable) return;
        try
        {
            var alreadyAdded = OutfitCompositions.Select(x => x.OutfitId).ToHashSet();
            var occupiedProducts = SelectedBookingProductIds();
            var pendingStates = new List<BookingOutfitEditorState>();
            foreach (var choice in _outfitRows.Where(x => _pendingOutfitIds.Contains(x.Outfit.Id) && !alreadyAdded.Contains(x.Outfit.Id)))
            {
                if (!choice.CanBook) throw new RuleException(choice.EligibilityMessage);
                var composition = CreateComposition(choice.Outfit);
                composition.Units = _pendingOutfitUnits.GetValueOrDefault(choice.Outfit.Id, 1);
                _ = BookingCompositionPricing.Calculate(composition);
                var productIds = composition.OriginalComponents.Select(x => x.OriginalProduct.ProductId).ToList();
                if (productIds.Any(id => _allSuits.FirstOrDefault(suit => suit.Product.Id == id) is not { IsAvailable: true }))
                    throw new RuleException("توجد قطعة من الطقم غير متاحة في المواعيد المحددة.");
                if (productIds.Any(occupiedProducts.Contains) || productIds.Count != productIds.Distinct().Count())
                    throw new RuleException("لا يمكن اختيار أطقم تحتوي على قطع مضافة بالفعل أو مكررة.");
                foreach (var id in productIds) occupiedProducts.Add(id);
                pendingStates.Add(new BookingOutfitEditorState(composition, choice.ImagePath, false,
                    ProductOptions.ToList(), Recalculate) { Description = choice.Description });
            }

            foreach (var state in pendingStates) OutfitCompositions.Add(state);
            if (pendingStates.Count > 0) IsCompositionAware = true;
            SelectionError = "";
            Recalculate();
            RefreshAvailability();
            IsOutfitPickerOpen = false;
            _pendingOutfitIds.Clear();
            _pendingOutfitUnits.Clear();
            PickerError = "";
        }
        catch (Exception ex)
        {
            if (ex is not RuleException) Ui.Log.Write(ex);
            PickerError = ex is RuleException rule ? rule.Message : "تعذر تأكيد اختيار الأطقم.";
        }
    }

    private void ConfirmIndependentProductPicker()
    {
        if (!SuitsEditable) return;
        var occupied = SelectedBookingProductIds();
        var pending = ProductOptions.Where(option => _pendingProductIds.Contains(option.Product.Id) &&
            !Lines.Any(line => line.Suit.Product.Id == option.Product.Id)).ToList();
        foreach (var option in pending)
        {
            if (option.Product.Kind != ProductKind.Rental || !option.IsAvailable || occupied.Contains(option.Product.Id))
            {
                PickerError = option.AvailabilityMessage.Length > 0
                    ? option.AvailabilityMessage : "توجد قطعة غير متاحة أو مضافة بالفعل.";
                return;
            }
            occupied.Add(option.Product.Id);
        }
        foreach (var option in pending) AddIndependentProduct(option);
        IsIndependentProductPickerOpen = false;
        _pendingProductIds.Clear();
        PickerError = "";
    }

    private void CancelSelectionPicker()
    {
        IsOutfitPickerOpen = false;
        IsIndependentProductPickerOpen = false;
        _pendingOutfitIds.Clear();
        _pendingOutfitUnits.Clear();
        _pendingProductIds.Clear();
        PickerError = "";
    }

    private void RefreshAvailability()
    {
        var today = _clock.Today;
        var draftCounts = Lines.ToDictionary(x => x.Suit.Product.Id, x => x.Quantity);
        foreach (var state in OutfitCompositions)
        {
            var composition = state.ToComposition();
            var removed = composition.RemovedOptionalComponentIds.ToHashSet();
            var replacements = composition.Replacements.ToDictionary(x => x.OriginalComponentId, x => x.Product.ProductId);
            foreach (var component in composition.OriginalComponents.Where(x => !removed.Contains(x.ComponentId)))
            {
                var id = replacements.GetValueOrDefault(component.ComponentId, component.OriginalProduct.ProductId);
                draftCounts[id] = draftCounts.GetValueOrDefault(id) + composition.Units;
            }
            foreach (var addition in composition.AdditionalProducts)
                draftCounts[addition.Product.ProductId] = draftCounts.GetValueOrDefault(addition.Product.ProductId) + composition.Units;
        }
        foreach (var suit in _allSuits)
        {
            if (Pickup is not { } from || Return is not { } to)
            {
                var unavailableOption = ProductOptions.FirstOrDefault(p => p.Product.Id == suit.Product.Id);
                if (unavailableOption is not null) { unavailableOption.IsAvailable = false; unavailableOption.AvailabilityMessage = "Select pickup and return dates."; }
                suit.IsAvailable = false; suit.Message = "حدد تاريخ الاستلام والإرجاع"; suit.Tone = Tone.Neutral;
                continue;
            }
            var result = Availability.Check(suit.Product, _allBookings, DateOnly.FromDateTime(from), DateOnly.FromDateTime(to),
                today, _buffer, _original?.Id);
            var rawQuantity = Availability.QuantityFor(suit.Product, _allBookings, DateOnly.FromDateTime(from), DateOnly.FromDateTime(to),
                today, _buffer, _original?.Id).AvailableQuantity;
            var currentLineQuantity = Lines.FirstOrDefault(x => x.Suit == suit)?.Quantity ?? 0;
            var selectedCompositionQuantity = OutfitCompositions.Sum(state =>
            {
                var composition = state.ToComposition();
                var removed = composition.RemovedOptionalComponentIds.ToHashSet();
                var replacements = composition.Replacements.ToDictionary(x => x.OriginalComponentId, x => x.Product.ProductId);
                var componentCount = composition.OriginalComponents.Count(component => !removed.Contains(component.ComponentId) &&
                    replacements.GetValueOrDefault(component.ComponentId, component.OriginalProduct.ProductId) == suit.Product.Id);
                var additionCount = composition.AdditionalProducts.Count(addition => addition.Product.ProductId == suit.Product.Id);
                return (componentCount + additionCount) * composition.Units;
            });
            var otherDraftUse = draftCounts.GetValueOrDefault(suit.Product.Id) - currentLineQuantity - selectedCompositionQuantity;
            suit.AvailableQuantity = Math.Max(0, rawQuantity - Math.Max(0, otherDraftUse));
            if (!SuitsEditable && (suit.IsSelected || SelectedCompositionProductIds.Contains(suit.Product.Id)))
            {
                var currentOption = ProductOptions.FirstOrDefault(p => p.Product.Id == suit.Product.Id);
                if (currentOption is not null) { currentOption.IsAvailable = true; currentOption.AvailabilityMessage = "Already with this customer."; }
                // Already with the customer: only the extension can clash, and the service verifies it on save.
                suit.IsAvailable = true; suit.Message = "مع العميل حاليًا"; suit.Tone = Tone.Brand;
                continue;
            }
            suit.IsAvailable = suit.AvailableQuantity > 0 && result.IsAvailable &&
                (selectedCompositionQuantity == 0 || suit.AvailableQuantity >= selectedCompositionQuantity);
            suit.Message = result.Warning ?? result.Message;
            suit.Tone = !result.IsAvailable ? Tone.Danger : result.Warning is null ? Tone.Success : Tone.Warning;
            var productOption = ProductOptions.FirstOrDefault(p => p.Product.Id == suit.Product.Id);
            if (productOption is not null)
            {
                productOption.IsAvailable = suit.IsAvailable;
                productOption.AvailabilityMessage = suit.Message;
            }
        }
        FilterSuits();
        OnPropertyChanged(nameof(Duration));
        OnPropertyChanged(nameof(ReviewDates));
        OnPropertyChanged(nameof(HasConflict));
        FilterProducts();
        if (IsOutfitPickerOpen) RefreshOutfitPickerItems();
    }

    private HashSet<int> SelectedCompositionProductIds => OutfitCompositions
        .SelectMany(c => c.ToComposition().OriginalComponents.Where(x => !c.ToComposition().RemovedOptionalComponentIds.Contains(x.ComponentId))
            .Select(x => c.ToComposition().Replacements.FirstOrDefault(r => r.OriginalComponentId == x.ComponentId)?.Product.ProductId ?? x.OriginalProduct.ProductId)
            .Concat(c.ToComposition().AdditionalProducts.Select(x => x.Product.ProductId)))
        .ToHashSet();

    public bool HasConflict => Lines.Any(l => !l.Suit.IsAvailable || l.Quantity > l.Suit.AvailableQuantity) ||
        (SuitsEditable && SelectedCompositionProductIds.Any(id => _allSuits.FirstOrDefault(s => s.Product.Id == id) is not { IsAvailable: true }));

    public string ReviewDates => Pickup is { } from && Return is { } to
        ? $"{Ar.Date(DateOnly.FromDateTime(from))} – {Ar.Date(DateOnly.FromDateTime(to))}" : "يلزم تحديد المواعيد";

    private void Toggle(SuitChoice? suit)
    {
        if (suit is null || !SuitsEditable || SelectedCompositionProductIds.Contains(suit.Product.Id) || !suit.CanToggle) return;
        var line = Lines.FirstOrDefault(l => l.Suit == suit);
        if (line is not null) { Lines.Remove(line); suit.IsSelected = false; }
        else { suit.IsSelected = true; Lines.Add(new LineEdit(suit, suit.Product.RentalPrice, "")); }
        FilterSuits();
        Recalculate();
        OnPropertyChanged(nameof(HasConflict));
        OnPropertyChanged(nameof(HasIndependentProducts));
        FilterProducts();
    }

    private void Recalculate()
    {
        OutfitPrices.Reset(OutfitCompositions.Select(c => new OutfitPriceRow(c.OutfitId, c.OutfitName,
            c.PricingMode, c.Total)));
        foreach (var name in new[] { nameof(Subtotal), nameof(Total), nameof(Paid), nameof(Remaining), nameof(NoLines) })
            OnPropertyChanged(name);
        OnPropertyChanged(nameof(HasConflict));
        OnPropertyChanged(nameof(HasSelectedOutfits));
        OnPropertyChanged(nameof(ReviewDates));
        FilterProducts();
    }

    public BookingComposition CreateComposition(ReadyMadeOutfit outfit)
    {
        var products = CompositionProducts.ToDictionary(p => p.Id);
        var components = outfit.Components.OrderBy(c => c.DisplayOrder).Select(component =>
        {
            if (!products.TryGetValue(component.ProductId, out var product))
                throw new RuleException("An outfit component is no longer available for booking.");
            if (product.Kind != ProductKind.Rental || product.IsArchived || product.Quantity < 1)
                throw new RuleException($"المكون {product.Name} غير مؤهل للحجز للإيجار.");
            return new BookingOutfitComponent(component.Id, Snapshot(product), component.IsRequired);
        }).ToList();
        var composition = new BookingComposition
        {
            OutfitId = outfit.Id,
            OutfitName = outfit.Name,
            PricingMode = outfit.PricingMode,
            OriginalConfiguredPrice = ReadyMadeOutfitService.CalculatePrice(outfit, products.Values),
            OriginalComponents = components
        };
        _ = BookingCompositionPricing.Calculate(composition);
        return composition;
    }

    private static BookingProductSnapshot Snapshot(Product product) => new(product.Id, product.Code, product.Name,
        product.RentalPrice, product.Category, product.Kind, product.Size, product.Color);

    private void AddOutfit(OutfitCatalogChoice? choice)
    {
        if (choice is null || !SuitsEditable) return;
        if (OutfitCompositions.Any(x => x.OutfitId == choice.Outfit.Id))
        {
            SelectionError = "لا يمكن إضافة الطقم نفسه أكثر من مرة للحجز.";
            return;
        }
        try
        {
            var composition = CreateComposition(choice.Outfit);
            var assigned = SelectedBookingProductIds();
            var outfitProducts = composition.OriginalComponents.Select(x => x.OriginalProduct.ProductId).ToList();
            if (outfitProducts.Any(assigned.Contains))
                throw new RuleException("يحتوي هذا الطقم على قطعة مختارة بالفعل في موضع آخر من الحجز.");
            var state = new BookingOutfitEditorState(composition, choice.ImagePath, false, ProductOptions.ToList(), Recalculate)
            { Description = choice.Description };
            OutfitCompositions.Add(state);
            SelectionError = "";
            IsCompositionAware = true;
            SelectedOutfit = null;
            Recalculate();
        }
        catch (Exception ex)
        {
            if (ex is not RuleException) Ui.Log.Write(ex);
            SelectionError = ex is RuleException rule ? rule.Message : "تعذر إضافة هذا الطقم.";
        }
    }

    private void RemoveOutfit(BookingOutfitEditorState? state)
    {
        if (state is null || state.IsHistoricalLocked || !SuitsEditable) return;
        OutfitCompositions.Remove(state);
        IsCompositionAware = _original?.OutfitSnapshots.Count > 0 || OutfitCompositions.Count > 0;
        Recalculate();
    }

    private void AddIndependentProduct()
    {
        AddIndependentProduct(SelectedIndependentProduct);
    }

    private bool AddIndependentProduct(BookingProductOption? option)
    {
        if (option is null || !option.IsAvailable || SelectedBookingProductIds().Contains(option.Product.Id)) return false;
        var suit = _allSuits.FirstOrDefault(x => x.Product.Id == option.Product.Id);
        if (suit is null || suit.Product.Kind != ProductKind.Rental) return false;
        Toggle(suit);
        if (SelectedIndependentProduct == option) SelectedIndependentProduct = null;
        FilterProducts();
        return Lines.Any(line => line.Suit.Product.Id == option.Product.Id);
    }

    private HashSet<int> SelectedBookingProductIds() => Lines.Select(l => l.Suit.Product.Id).Concat(SelectedCompositionProductIds).ToHashSet();

    public BookingDraft CreateDraftForReview() => CreateValidatedDraft();

    public void ShowReviewValidationError(string message) => Error = message;

    public async Task<int> SaveReviewedBookingAsync()
    {
        if (!IsNew) throw new InvalidOperationException("Only a new booking can be saved from the review page.");
        var draft = CreateValidatedDraft();
        return await _bookings.SaveAsync(draft);
    }

    /// <summary>The booking exactly as it was stored, read back after a save so its number comes from the saved record.</summary>
    public Task<Booking> GetSavedBookingAsync(int id) => _bookings.GetAsync(id);

    public async Task ResetForNewBookingAsync()
    {
        foreach (var suit in _allSuits) suit.IsSelected = false;
        Customer = null;
        NewCustomerName = NewCustomerPhone = NewCustomerAddress = "";
        InlineCustomerError = CustomerSearch = "";
        SuitSearch = OutfitSearch = ProductSearch = "";
        SelectedOutfit = null;
        SelectedIndependentProduct = null;
        ProductPickerCategory = "الكل";
        Discount = Extra = ExtraNote = Notes = Deposit = "";
        DepositMethod = Options.Methods[0];
        _availableOnly = true;
        _original = null;
        IsCompositionAware = false;
        CompositionHistoryError = null;
        OnPropertyChanged(nameof(CompositionHistoryError));
        _pendingOutfitIds.Clear();
        _pendingOutfitUnits.Clear();
        _pendingProductIds.Clear();
        IsOutfitPickerOpen = IsIndependentProductPickerOpen = false;
        PickerError = SelectionError = "";
        OutfitPickerItems.Clear();
        ProductPickerItems.Clear();
        OutfitPickerSelectionSummary.Clear();
        ProductPickerSelectionSummary.Clear();
        Lines.Clear();
        OutfitCompositions.Clear();
        _pickup = _return = null;
        OnPropertyChanged(nameof(Pickup));
        OnPropertyChanged(nameof(Return));
        OnPropertyChanged(nameof(AvailableOnly));
        OnPropertyChanged(nameof(IsNew));
        Error = "";
        await InitializeAsync(null, null, null);
    }

    protected override async Task SubmitAsync()
    {
        if (IsNew) throw new RuleException("يجب إتمام تأكيد الحجز من صفحة المراجعة.");
        var draft = CreateValidatedDraft();
        await _bookings.SaveAsync(draft);
    }

    private BookingDraft CreateValidatedDraft()
    {
        if (CompositionHistoryError is not null) throw new RuleException(CompositionHistoryError);
        foreach (var composition in OutfitCompositions)
            if (composition.ValidationError.Length > 0) throw new RuleException(composition.ValidationError);
        if (Lines.Count == 0 && OutfitCompositions.All(c =>
        {
            var state = c.ToComposition();
            return state.OriginalComponents.All(x => state.RemovedOptionalComponentIds.Contains(x.ComponentId)) && state.AdditionalProducts.Count == 0;
        }))
            throw new RuleException("أضف قطعة مستقلة أو طقمًا يحتوي على قطعة مختارة واحدة على الأقل.");
        if (Customer is null && !IsNew) throw new RuleException("اختر العميل أولًا.");
        var newCustomer = Customer is null
            ? CustomerService.ValidateBookingCustomer(NewCustomerName, NewCustomerPhone, NewCustomerAddress)
            : null;
        if (Pickup is not { } from || Return is not { } to) throw new RuleException("حدد تاريخ الاستلام والإرجاع.");
        var draft = new BookingDraft
        {
            Id = _original?.Id,
            CustomerId = Customer?.Id ?? 0,
            NewCustomer = newCustomer,
            PickupDate = DateOnly.FromDateTime(from),
            ReturnDate = DateOnly.FromDateTime(to),
            Lines = Lines.Select(l => new BookingLine(l.Suit.Product.Id, Input.Amount(l.Price, "سعر الإيجار"), l.Notes, l.Quantity)).ToList(),
            Discount = Input.Amount(Discount, "الخصم"),
            ExtraCharges = Input.Amount(Extra, "رسوم إضافية"),
            ExtraChargesNote = ExtraNote,
            Notes = Notes,
            Deposit = IsNew ? Input.Amount(Deposit, "العربون") : 0,
            DepositMethod = DepositMethod.Value
        };
        if (to < from) throw new RuleException("يجب ألا يسبق تاريخ الإرجاع تاريخ الاستلام.");
        var assigned = Lines.Select(l => l.Suit.Product.Id)
            .Concat(OutfitCompositions.SelectMany(c =>
            {
                var composition = c.ToComposition();
                return composition.OriginalComponents.Where(x => !composition.RemovedOptionalComponentIds.Contains(x.ComponentId))
                    .Select(x => composition.Replacements.FirstOrDefault(r => r.OriginalComponentId == x.ComponentId)?.Product.ProductId ?? x.OriginalProduct.ProductId)
                    .Concat(composition.AdditionalProducts.Select(x => x.Product.ProductId));
            })).ToList();
        if (assigned.Distinct().Count() != assigned.Count) throw new RuleException("لا يمكن إضافة القطعة نفسها أكثر من مرة للحجز.");
        if (HasConflict) throw new RuleException("توجد قطعة مختارة غير متاحة في هذه المواعيد.");
        if (draft.Discount > SubtotalValue + draft.ExtraCharges)
            throw new RuleException("الخصم أكبر من قيمة الحجز.");
        if (IsNew && draft.Deposit > TotalValue)
            throw new RuleException("العربون أكبر من إجمالي الحجز.");
        if (draft.Discount > 0) Authorization.Demand("ApplyDiscount");
        return BookingCompositionDraftMapper.ApplyCompositionState(
            draft, OutfitCompositions.Select(c => c.ToComposition()), IsCompositionAware || OutfitCompositions.Count > 0);
    }
}

public sealed record DetailLine(string Name, string Details, string Price, string? ImagePath);
public sealed record PaymentLine(string Date, string Kind, string Method, string Amount, string Note);

public sealed class BookingDetailsViewModel : DialogViewModel
{
    private readonly BookingWorkflow _workflow;
    private readonly BookingService _service;
    private readonly IImageStore _images;
    private readonly IClock _clock;
    private BookingRow? _row;

    public BookingDetailsViewModel(Ui ui, BookingWorkflow workflow, BookingService service, IImageStore images, IClock clock) : base(ui)
    {
        _workflow = workflow; _service = service; _images = images; _clock = clock;
        NextStepCommand = Do(() => _workflow.NextStepAsync(Row.Id));
        PayCommand = Do(() => _workflow.PaymentAsync(Row.Id, PaymentKind.Payment));
        RefundCommand = Do(() => _workflow.PaymentAsync(Row.Id, PaymentKind.Refund));
        EditCommand = Do(() => _workflow.EditAsync(Row.Id));
        CancelBookingCommand = Do(() => _workflow.CancelAsync(Row.Id));
    }

    public override string Title => _row is null ? "تفاصيل الحجز" : $"الحجز {_row.Number}";
    public override string Subtitle => _row is null ? "" : $"{_row.Customer}  ·  {_row.Phone}";
    public override bool ShowConfirm => false;
    public override string CancelText => "إغلاق";
    public override double Width => 900;

    public BookingRow Row => _row!;
    public ObservableCollection<DetailLine> Items { get; } = new();
    public ObservableCollection<PaymentLine> Payments { get; } = new();

    public IAsyncRelayCommand NextStepCommand { get; }
    public IAsyncRelayCommand PayCommand { get; }
    public IAsyncRelayCommand RefundCommand { get; }
    public IAsyncRelayCommand EditCommand { get; }
    public IAsyncRelayCommand CancelBookingCommand { get; }

    private Booking B => Row.Booking;
    public bool CanEdit => B.IsOpen && Authorization.Allows("EditBooking");
    public bool CanCancel => B.Status is BookingStatus.Reserved or BookingStatus.Preparing or BookingStatus.Ready && Authorization.Allows("CancelBooking");
    public bool CanPay => B.Remaining > 0 && Authorization.Allows("ManagePayments");
    public bool CanRefund => B.Collected > 0 && Authorization.Allows("ManagePayments");
    public bool CanNextStep => B.Status switch { BookingStatus.Reserved or BookingStatus.Preparing => Authorization.Allows("ManageDelivery"), BookingStatus.Ready => Authorization.Allows("ConfirmDelivery"), BookingStatus.Delivered => Authorization.Allows("ConfirmReturn"), _ => false };
    public bool NoPayments => B.Payments.Count == 0;
    public string Subtotal => Ar.Money(B.Subtotal);
    public string Discount => Ar.Money(B.Discount);
    public string Extra => Ar.Money(B.ExtraCharges);
    public string ExtraNote => B.ExtraChargesNote;
    public string Total => Ar.Money(B.Total);
    public string Deposit => Ar.Money(B.DepositCollected);
    public string Collected => Ar.Money(B.Collected);
    public string Remaining => Ar.Money(B.Remaining);
    public string PaymentState => Ar.State(B.PaymentState);
    public string Notes => B.Notes;
    public string NotesDisplay => string.IsNullOrWhiteSpace(Notes) ? "لا توجد ملاحظات" : Notes;
    public bool IsCancelled => B.Status == BookingStatus.Cancelled;
    public string CancelInfo => $"سبب الإلغاء: {B.CancelReason}";
    public string Timeline => string.Join("   ·   ", new[]
    {
        $"أنشئ {Ar.DateTimeText(B.CreatedAt)}",
        B.DeliveredAt is { } d ? $"سُلّم {Ar.DateTimeText(d)}" : null,
        B.ReturnedAt is { } r ? $"استُرجع {Ar.DateTimeText(r)}" : null,
        B.CancelledAt is { } c ? $"أُلغي {Ar.DateTimeText(c)}" : null
    }.Where(x => x is not null));

    public async Task LoadAsync(int id)
    {
        var b = await _service.GetAsync(id);
        _row = new BookingRow(b, _clock.Today, _images);
        Items.Reset(b.Items.Select(i => new DetailLine(i.Product?.Name ?? "",
            $"{i.Product?.Code}  ·  مقاس {i.Product?.Size}  ·  {i.Product?.Color}", Ar.Money(i.Price), _images.Resolve(i.Product?.ImageFile))));
        Payments.Reset(b.Payments.OrderByDescending(p => p.PaidAt).Select(p => new PaymentLine(Ar.DateTimeText(p.PaidAt),
            Ar.Kind(p.Kind), Ar.Method(p.Method), Ar.Money(p.SignedAmount), p.Note)));
        OnPropertyChanged(string.Empty);
    }

    private IAsyncRelayCommand Do(Func<Task> work) => new AsyncRelayCommand(async () =>
    {
        var id = Row.Id;
        await Ui.RunAsync(work);
        await Ui.RunAsync(() => LoadAsync(id));
    });
}

public sealed class PaymentViewModel : DialogViewModel
{
    private readonly BookingService _service;
    private readonly Booking _booking;
    private readonly PaymentKind _kind;
    private string _amount;

    public PaymentViewModel(Ui ui, BookingService service, Booking booking, PaymentKind kind) : base(ui)
    {
        _service = service; _booking = booking; _kind = kind;
        _amount = kind == PaymentKind.Refund ? "" : Ar.Number(booking.Remaining);
        Method = Options.Methods[0];
    }

    private bool IsRefund => _kind == PaymentKind.Refund;
    public override string Title => IsRefund ? "رد مبلغ للعميل" : "تسجيل دفعة";
    public override string Subtitle => $"{_booking.Number}  ·  {_booking.Customer?.FullName}";
    public override string ConfirmText => IsRefund ? "تسجيل الرد" : "تسجيل الدفعة";
    public override double Width => 440;
    public string Hint => IsRefund ? $"المحصل حتى الآن: {Ar.Money(_booking.Collected)}" : $"المتبقي على العميل: {Ar.Money(_booking.Remaining)}";
    public string Amount { get => _amount; set => SetProperty(ref _amount, value); }
    public Option<PaymentMethod>[] Methods => Options.Methods;
    public Option<PaymentMethod> Method { get; set; }
    public string Note { get; set; } = "";

    protected override Task SubmitAsync() =>
        _service.AddPaymentAsync(_booking.Id, Input.Amount(Amount, "المبلغ"), _kind, Method.Value, Note);
}

public sealed class DeliveryViewModel : DialogViewModel
{
    private readonly BookingService _service;
    private readonly Booking _booking;
    private string _amount;

    public DeliveryViewModel(Ui ui, BookingService service, Booking booking, DateOnly today) : base(ui)
    {
        _service = service; _booking = booking;
        _amount = booking.Remaining > 0 ? Ar.Number(booking.Remaining) : "";
        Method = Options.Methods[0];
        Notice = today < booking.PickupDate ? $"تسليم مبكر: موعد الاستلام {Ar.Date(booking.PickupDate)}." : "";
    }

    public override string Title => "تسليم البدل";
    public override string Subtitle => $"{_booking.Number}  ·  {_booking.Customer?.FullName}";
    public override string ConfirmText => "تأكيد التسليم";
    public override double Width => 480;
    public string Notice { get; }
    public bool HasNotice => Notice.Length > 0;
    public IEnumerable<string> Items => _booking.Items.Select(i => $"{i.Product?.Name}  ·  {i.Product?.Code}  ·  مقاس {i.Product?.Size}");
    public string ReturnDate => $"موعد الإرجاع: {Ar.Date(_booking.ReturnDate)}";
    public bool HasBalance => _booking.Remaining > 0;
    public string Balance => $"المتبقي على العميل: {Ar.Money(_booking.Remaining)}";
    public string Amount { get => _amount; set => SetProperty(ref _amount, value); }
    public Option<PaymentMethod>[] Methods => Options.Methods;
    public Option<PaymentMethod> Method { get; set; }

    protected override async Task SubmitAsync()
    {
        var amount = HasBalance ? Input.Amount(Amount, "المبلغ المحصل الآن") : 0;
        if (amount > _booking.Remaining) throw new RuleException("المبلغ أكبر من المتبقي على العميل.");
        await _service.DeliverAsync(_booking.Id);
        if (amount > 0) await _service.AddPaymentAsync(_booking.Id, amount, PaymentKind.Payment, Method.Value, "عند التسليم");
    }
}

public sealed class ReturnLine
{
    public required int ProductId { get; init; }
    public required string Name { get; init; }
    public required Option<CareState> Care { get; set; }
    public Option<CareState>[] Choices => Options.CareStates;
}

public sealed class ReturnViewModel : DialogViewModel
{
    private readonly BookingService _service;
    private readonly Booking _booking;
    private string _extra = "", _collect;

    public ReturnViewModel(Ui ui, BookingService service, Booking booking, DateOnly today) : base(ui)
    {
        _service = service; _booking = booking;
        var cleaning = Options.CareStates.First(o => o.Value == CareState.Cleaning);
        Lines = booking.Items.Select(i => new ReturnLine { ProductId = i.ProductId, Name = $"{i.Product?.Name}  ·  {i.Product?.Code}", Care = cleaning }).ToList();
        var late = today.DayNumber - booking.ReturnDate.DayNumber;
        Notice = late > 0 ? $"متأخر عن موعد الإرجاع بـ {late} يوم. أضف رسوم التأخير إن وجدت." : "";
        _collect = booking.Remaining > 0 ? Ar.Number(booking.Remaining) : "";
        Method = Options.Methods[0];
    }

    public override string Title => "استرجاع البدل";
    public override string Subtitle => $"{_booking.Number}  ·  {_booking.Customer?.FullName}";
    public override string ConfirmText => "تأكيد الاسترجاع";
    public override double Width => 560;
    public List<ReturnLine> Lines { get; }
    public string Notice { get; }
    public bool HasNotice => Notice.Length > 0;
    public string Balance => $"المتبقي على العميل قبل أي رسوم: {Ar.Money(_booking.Remaining)}";

    public string Extra
    {
        get => _extra;
        set
        {
            if (!SetProperty(ref _extra, value)) return;
            if (Input.TryAmount(value, out var v)) Collect = _booking.Remaining + v > 0 ? Ar.Number(_booking.Remaining + v) : "";
        }
    }
    public string ExtraNote { get; set; } = "";
    public string Collect { get => _collect; set => SetProperty(ref _collect, value); }
    public Option<PaymentMethod>[] Methods => Options.Methods;
    public Option<PaymentMethod> Method { get; set; }

    protected override async Task SubmitAsync()
    {
        var extra = Input.Amount(Extra, "رسوم إضافية");
        var collect = Input.Amount(Collect, "المبلغ المحصل الآن");
        // Checked before saving so the return and the payment succeed or fail together.
        var owed = Math.Max(0, _booking.Total + extra - _booking.Collected);
        if (collect > owed) throw new RuleException($"المبلغ المحصل أكبر من المستحق ({Ar.Money(owed)}).");
        await _service.ReturnAsync(_booking.Id, Lines.Select(l => new ReturnChoice(l.ProductId, l.Care.Value)).ToList(), extra, ExtraNote);
        if (collect > 0) await _service.AddPaymentAsync(_booking.Id, collect, PaymentKind.Payment, Method.Value, "عند الاسترجاع");
    }
}

public sealed class CancelBookingViewModel : DialogViewModel
{
    private readonly BookingService _service;
    private readonly Booking _booking;
    private string _reason = "";

    public CancelBookingViewModel(Ui ui, BookingService service, Booking booking) : base(ui)
    {
        _service = service; _booking = booking;
        Method = Options.Methods[0];
    }

    public override string Title => "إلغاء الحجز";
    public override string Subtitle => $"{_booking.Number}  ·  {_booking.Customer?.FullName}";
    public override string ConfirmText => "إلغاء الحجز";
    public override string CancelText => "تراجع";
    public override bool IsDestructive => true;
    public override double Width => 480;
    public string[] Reasons { get; } = { "تأجيل المناسبة", "العميل غيّر رأيه", "المقاس غير مناسب", "لم يحضر العميل" };
    public string Reason { get => _reason; set => SetProperty(ref _reason, value); }
    public bool HasCollected => _booking.Collected > 0;
    public string CollectedText => $"المحصل: {Ar.Money(_booking.Collected)}. اكتب المبلغ المردود للعميل (اتركه فارغًا إن لم ترد شيئًا).";
    public string Refund { get; set; } = "";
    public Option<PaymentMethod>[] Methods => Options.Methods;
    public Option<PaymentMethod> Method { get; set; }

    protected override Task SubmitAsync() =>
        _service.CancelAsync(_booking.Id, Reason ?? "", Input.Amount(Refund, "المبلغ المردود"), Method.Value);
}
