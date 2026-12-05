using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.ViewModels;

public sealed class BookingsViewModel : PageViewModel
{
    private readonly BookingService _service;
    private readonly BookingWorkflow _workflow;
    private string _search = "", _summary = "";
    private Option<BookingListFilter> _filter;

    public BookingsViewModel(Ui ui, BookingService service, BookingWorkflow workflow) : base(ui)
    {
        _service = service; _workflow = workflow;
        Pagination.PageChanged += (_, _) => _ = LoadAsync();
        Filters = new Option<BookingListFilter>[]
        {
            new(BookingListFilter.Active, "Ø§Ù„Ù†Ø´Ø·Ø©"), new(BookingListFilter.Today, "Ø§Ù„ÙŠÙˆÙ…"), new(BookingListFilter.Upcoming, "Ø§Ù„Ù‚Ø§Ø¯Ù…Ø©"),
            new(BookingListFilter.Late, "Ø§Ù„Ù…ØªØ£Ø®Ø±Ø©"), new(BookingListFilter.Out, "Ø®Ø§Ø±Ø¬ Ø§Ù„Ù…Ø­Ù„"), new(BookingListFilter.Returned, "Ø§Ù„Ù…Ù†ØªÙ‡ÙŠØ©"),
            new(BookingListFilter.Cancelled, "Ø§Ù„Ù…Ù„ØºØ§Ø©"), new(BookingListFilter.All, "Ø§Ù„ÙƒÙ„")
        };
        _filter = Filters[0];
        NewCommand = Action(() => _workflow.NewAsync(), () => Authorization.Allows("CreateBooking"));
        OpenCommand = Action<BookingRow>(r => _workflow.DetailsAsync(r.Id));
        NextCommand = Action<BookingRow>(r => _workflow.NextStepAsync(r.Id), r => r.CanRunNextAction);
    }

    public override string Title => "Ø§Ù„Ø­Ø¬ÙˆØ²Ø§Øª";
    public override string Subtitle => "Ø¥Ù†Ø´Ø§Ø¡ Ø§Ù„Ø­Ø¬ÙˆØ²Ø§Øª ÙˆÙ…ØªØ§Ø¨Ø¹Ø© Ù…ÙˆØ§Ø¹ÙŠØ¯Ù‡Ø§ ÙˆÙ…Ø¯ÙÙˆØ¹Ø§ØªÙ‡Ø§";
    public Option<BookingListFilter>[] Filters { get; }
    public Option<BookingListFilter> Filter { get => _filter; set { if (value is not null && SetProperty(ref _filter, value)) { Pagination.ResetToFirstPage(); _ = LoadAsync(); } } }
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) { Pagination.ResetToFirstPage(); _ = LoadAsync(); } } }
    public PaginationViewModel Pagination { get; } = new();
    public ObservableCollection<BookingRow> Rows { get; } = new();
    public bool IsEmpty => Rows.Count == 0;
    public string EmptyText => Pagination.TotalItems == 0 ? "لا توجد حجوزات بعد." : "لا توجد نتائج مطابقة.";
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    public IAsyncRelayCommand NewCommand { get; }
    public IAsyncRelayCommand<object> OpenCommand { get; }
    public IAsyncRelayCommand<object> NextCommand { get; }

    protected override async Task FetchAsync()
    {
        var page = await _service.ListPageAsync(Filter.Value, Search, _workflow.Today, Pagination.CurrentPage, Pagination.PageSize);
        Pagination.SetTotalItems(page.TotalItems);
        var pageRows = page.Items.Select(_workflow.Row).ToList();
        Rows.Reset(pageRows);
        Summary = $"{Pagination.TotalItems} Ø­Ø¬Ø² Â· Ø§Ù„Ù…Ø¹Ø±ÙˆØ¶ {pageRows.Count} Ø­Ø¬Ø²";
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }
}

public sealed record CustomerListRow(CustomerRow Data)
{
    public int Id => Data.Customer.Id;
    public string Name => Data.Customer.FullName;
    public string Phone => Data.Customer.Phone;
    public string Count => $"{Data.BookingCount} Ø­Ø¬Ø²";
    public string Outstanding => Data.Outstanding > 0 ? Ar.Money(Data.Outstanding) : "";
    public bool CanViewFinancials => Authorization.Allows("ViewOutstandingBalances");
}

public sealed record MeasureValue(string Label, string Value);
public sealed record HistoryLine(string Date, string Text);

public sealed class CustomersViewModel : PageViewModel
{
    private readonly CustomerService _service;
    private readonly BookingWorkflow _workflow;
    private List<CustomerListRow> _all = new();
    private CustomerListRow? _selected;
    private CustomerProfile? _profile;
    private string _search = "";
    private int? _pendingId;
    private int _request;
    private bool _loadingProfilePages;
    private List<BookingRow> _profileBookings = [];
    private List<HistoryLine> _profilePurchases = [];
    private List<HistoryLine> _profileMeasurements = [];

    public CustomersViewModel(Ui ui, CustomerService service, BookingWorkflow workflow) : base(ui)
    {
        _service = service; _workflow = workflow;
        Pagination.PageChanged += (_, _) => _ = LoadAsync();
        BookingHistoryPagination.PageChanged += (_, _) => _ = LoadProfileCollectionsAsync();
        SalesHistoryPagination.PageChanged += (_, _) => _ = LoadProfileCollectionsAsync();
        MeasurementHistoryPagination.PageChanged += (_, _) => _ = LoadProfileCollectionsAsync();
        NewCommand = Action(() => EditAsync(null), () => Authorization.Allows("AddCustomer"));
        EditCommand = Action(() => EditAsync(_profile?.Customer), () => Authorization.Allows("EditCustomer"));
        DeleteCommand = Action(DeleteAsync, () => Authorization.Allows("DeleteCustomer"));
        BookCommand = new AsyncRelayCommand(async () => await Ui.RunAsync(() => _workflow.NewAsync(_profile?.Customer.Id)), () => Authorization.Allows("CreateBooking"));
        OpenCommand = Action<BookingRow>(r => _workflow.DetailsAsync(r.Id));
    }

    public override string Title => "Ø§Ù„Ø¹Ù…Ù„Ø§Ø¡ ÙˆØ§Ù„Ù…Ù‚Ø§Ø³Ø§Øª";
    public override string Subtitle => "Ù…Ù„Ù Ù„ÙƒÙ„ Ø¹Ù…ÙŠÙ„: Ù…Ù‚Ø§Ø³Ø§ØªÙ‡ ÙˆØ­Ø¬ÙˆØ²Ø§ØªÙ‡ ÙˆÙ…Ø³ØªØ­Ù‚Ø§ØªÙ‡";
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) { Pagination.ResetToFirstPage(); _ = LoadAsync(); } } }
    public PaginationViewModel Pagination { get; } = new();
    public PaginationViewModel BookingHistoryPagination { get; } = new();
    public PaginationViewModel SalesHistoryPagination { get; } = new();
    public PaginationViewModel MeasurementHistoryPagination { get; } = new();
    public ObservableCollection<CustomerListRow> Rows { get; } = new();
    public bool IsEmpty => Rows.Count == 0;
    public string EmptyText => _all.Count == 0 ? "Ù„Ø§ ÙŠÙˆØ¬Ø¯ Ø¹Ù…Ù„Ø§Ø¡ Ø¨Ø¹Ø¯." : "Ù„Ø§ ÙŠÙˆØ¬Ø¯ Ø¹Ù…ÙŠÙ„ Ø¨Ù‡Ø°Ø§ Ø§Ù„Ø§Ø³Ù… Ø£Ùˆ Ø§Ù„Ø±Ù‚Ù….";

    public CustomerListRow? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) _ = Ui.RunAsync(LoadProfileAsync); }
    }

    public bool HasProfile => _profile is not null;
    public bool CanAdd => Authorization.Allows("AddCustomer");
    public bool CanEditCustomer => Authorization.Allows("EditCustomer");
    public bool CanDeleteCustomer => Authorization.Allows("DeleteCustomer");
    public bool CanViewMeasurements => Authorization.Allows("ViewMeasurements");
    public bool CanViewFinancialInformation => Authorization.Allows("ViewFinancialInformation") && Authorization.Allows("ViewOutstandingBalances");
    public bool CanBook => Authorization.Allows("CreateBooking");
    public bool NoProfile => _profile is null;
    public string Name => _profile?.Customer.FullName ?? "";
    public string Phone => _profile?.Customer.Phone ?? "";
    public string Address => _profile?.Customer.Address ?? "";
    public string Notes => _profile?.Customer.Notes ?? "";
    public bool HasNotes => Notes.Length > 0;
    public string Outstanding => Ar.Money(_profile?.Outstanding ?? 0);
    public bool Owes => _profile?.Outstanding > 0;
    public string Collected => Ar.Money(_profile?.Collected ?? 0);
    public string BookingCount => (_profile?.BookingCount ?? 0).ToString();
    public List<MeasureValue> MeasureValues => Measurements.Fields(_profile?.Customer.LatestMeasurement)
        .Select(f => new MeasureValue(f.Label, f.Value is { } v ? Ar.Number(v) : "â€”")).ToList();
    public string MeasureCaption => _profile?.Customer.LatestMeasurement is { } m
        ? $"Ø¢Ø®Ø± Ù‚ÙŠØ§Ø³ {Ar.Date(m.TakenAt)} (Ø¨Ø§Ù„Ø³Ù†ØªÙŠÙ…ØªØ±){(m.Notes.Length > 0 ? " â€” " + m.Notes : "")}"
        : "Ù„Ù… ØªÙØ³Ø¬Ù„ Ù…Ù‚Ø§Ø³Ø§Øª Ø¨Ø¹Ø¯. Ø£Ø¶ÙÙ‡Ø§ Ù…Ù† Â«ØªØ¹Ø¯ÙŠÙ„ Ø§Ù„Ø¨ÙŠØ§Ù†Ø§ØªÂ».";
    public List<HistoryLine> OlderMeasurements => _profileMeasurements;
    public bool HasOlderMeasurements => MeasurementHistoryPagination.TotalItems > 0;
    public List<BookingRow> Bookings => _profileBookings;
    public bool NoBookings => HasProfile && (_profile?.BookingCount ?? 0) == 0;
    public List<HistoryLine> Purchases => _profilePurchases;
    public bool HasPurchases => SalesHistoryPagination.TotalItems > 0;

    public IAsyncRelayCommand NewCommand { get; }
    public IAsyncRelayCommand EditCommand { get; }
    public IAsyncRelayCommand DeleteCommand { get; }
    public IAsyncRelayCommand BookCommand { get; }
    public IAsyncRelayCommand<object> OpenCommand { get; }

    /// <summary>Zero means "open the new customer form".</summary>
    public override void Select(int id) => _pendingId = id;

    protected override async Task FetchAsync()
    {
        var requested = _pendingId;
        _pendingId = null;
        if (requested > 0) { _search = ""; OnPropertyChanged(nameof(Search)); }
        var keepId = requested > 0 ? requested : _selected?.Id;
        var page = await _service.ListPageAsync(Search, Pagination.CurrentPage, Pagination.PageSize);
        Pagination.SetTotalItems(page.TotalItems);
        _all = page.Items.Select(r => new CustomerListRow(r)).ToList();
        Rows.Reset(_all);
        var selected = Rows.FirstOrDefault(r => r.Id == keepId) ?? Rows.FirstOrDefault();
        _selected = selected;
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(EmptyText));
        await LoadProfileAsync();
        if (requested == 0) { await EditAsync(null); await FetchAsync(); }
    }

    private async Task LoadProfileAsync()
    {
        var request = ++_request;
        var profile = _selected is null ? null : await _service.GetProfileAsync(_selected.Id);
        // A slower, older request must not replace the profile the user picked afterwards.
        if (request != _request) return;
        _profile = profile;
        if (profile is null)
        {
            _profileBookings = []; _profilePurchases = []; _profileMeasurements = [];
            BookingHistoryPagination.SetTotalItems(0); SalesHistoryPagination.SetTotalItems(0); MeasurementHistoryPagination.SetTotalItems(0);
        }
        _loadingProfilePages = true;
        BookingHistoryPagination.ResetToFirstPage();
        SalesHistoryPagination.ResetToFirstPage();
        MeasurementHistoryPagination.ResetToFirstPage();
        _loadingProfilePages = false;
        OnPropertyChanged(string.Empty);
        await LoadProfileCollectionsAsync();
    }

    private async Task LoadProfileCollectionsAsync()
    {
        if (_loadingProfilePages || _profile is null) return;
        var customerId = _profile.Customer.Id;
        var bookingsTask = Authorization.Allows("ViewBookings") && Authorization.Allows("ViewFinancialInformation")
            ? _service.BookingHistoryPageAsync(customerId, BookingHistoryPagination.CurrentPage, BookingHistoryPagination.PageSize)
            : Task.FromResult(new PagedResult<Booking>([], 1, BookingHistoryPagination.PageSize, 0));
        var salesTask = Authorization.Allows("ViewSalesHistory") && Authorization.Allows("ViewFinancialInformation")
            ? _service.SalesHistoryPageAsync(customerId, SalesHistoryPagination.CurrentPage, SalesHistoryPagination.PageSize)
            : Task.FromResult(new PagedResult<Sale>([], 1, SalesHistoryPagination.PageSize, 0));
        var measuresTask = Authorization.Allows("ViewMeasurements")
            ? _service.MeasurementHistoryPageAsync(customerId, MeasurementHistoryPagination.CurrentPage, MeasurementHistoryPagination.PageSize)
            : Task.FromResult(new PagedResult<Measurement>([], 1, MeasurementHistoryPagination.PageSize, 0));
        await Task.WhenAll(bookingsTask, salesTask, measuresTask);
        var bookings = await bookingsTask;
        var sales = await salesTask;
        var measures = await measuresTask;
        BookingHistoryPagination.SetTotalItems(bookings.TotalItems);
        SalesHistoryPagination.SetTotalItems(sales.TotalItems);
        MeasurementHistoryPagination.SetTotalItems(measures.TotalItems);
        _profileBookings = bookings.Items.Select(_workflow.Row).ToList();
        _profilePurchases = sales.Items.Select(s => new HistoryLine(Ar.Date(s.SoldAt),
            $"{s.Number}  Â·  {string.Join("ØŒ ", s.Items.Select(i => i.Product?.Name))}  Â·  {Ar.Money(s.Total)}{(s.IsVoided ? " (Ù…Ù„ØºØ§Ø©)" : "")}")).ToList();
        _profileMeasurements = measures.Items.Select(m => new HistoryLine(Ar.Date(m.TakenAt), Measurements.Summary(m))).ToList();
        OnPropertyChanged(nameof(Bookings)); OnPropertyChanged(nameof(NoBookings));
        OnPropertyChanged(nameof(Purchases)); OnPropertyChanged(nameof(HasPurchases));
        OnPropertyChanged(nameof(OlderMeasurements)); OnPropertyChanged(nameof(HasOlderMeasurements));
    }

    private async Task EditAsync(Customer? customer)
    {
        var editor = new CustomerEditorViewModel(Ui, _service, customer);
        if (!await Ui.Dialogs.ShowAsync(editor)) return;
        _pendingId = editor.SavedId;
        Ui.Succeeded("ØªÙ… Ø­ÙØ¸ Ø¨ÙŠØ§Ù†Ø§Øª Ø§Ù„Ø¹Ù…ÙŠÙ„.");
    }

    private async Task DeleteAsync()
    {
        if (_profile is null) return;
        var c = _profile.Customer;
        if (!await Ui.Dialogs.ConfirmAsync("Ø­Ø°Ù Ø§Ù„Ø¹Ù…ÙŠÙ„", $"Ø³ÙŠØªÙ… Ø­Ø°Ù Â«{c.FullName}Â» ÙˆÙ…Ù‚Ø§Ø³Ø§ØªÙ‡ Ù†Ù‡Ø§Ø¦ÙŠÙ‹Ø§.", "Ø­Ø°Ù", true)) return;
        await _service.DeleteAsync(c.Id);
        _selected = null;
        Ui.Succeeded("ØªÙ… Ø­Ø°Ù Ø§Ù„Ø¹Ù…ÙŠÙ„.");
    }
}

public sealed class ProductListRow
{
    public ProductListRow(ProductRow data, IImageStore images, DateOnly today)
    {
        Product = data.Product; Status = data.Status;
        ImagePath = images.Resolve(Product.ImageFile);
        BookingText = data.Booking is { } b
            ? $"{b.Number} Â· {b.Customer?.FullName} Â· {Ar.Date(b.PickupDate)} â† {Ar.Date(b.ReturnDate)} ({Ar.Status(b, today)})" : "";
        BookingId = data.Booking?.Id;
    }

    public Product Product { get; }
    public ProductStatus Status { get; }
    public int? BookingId { get; }
    public string? ImagePath { get; }
    public string BookingText { get; }
    public bool HasBooking => BookingText.Length > 0;
    public string Code => Product.Code;
    public string Name => Product.Name;
    public string Category => Product.Category;
    public string Model => Product.Model;
    public string Size => Product.Size;
    public string Color => Product.Color;
    public string StatusText => Product.Kind == ProductKind.Retail && Status == ProductStatus.Available ? "Ù…ØªÙˆÙØ±" : Ar.Status(Status);
    public Tone Tone => Tones.Of(Status);
    public string Rent => Product.Kind == ProductKind.Rental ? Ar.Money(Product.RentalPrice) : "â€”";
    public decimal RentValue => Product.RentalPrice;
    public string Sale => Product.SalePrice > 0 ? Ar.Money(Product.SalePrice) : "â€”";
    public decimal SaleValue => Product.SalePrice;
    public int Quantity => Product.Quantity;
    public string Cost => Product.PurchaseCost > 0 ? Ar.Money(Product.PurchaseCost) : "â€”";
    public string Condition => Ar.Condition(Product.Condition);
    public string Care => Ar.Care(Product.Care);
    public string Kind => Ar.Kind(Product.Kind);
    public string Notes => Product.Notes;
    public bool HasNotes => Notes.Length > 0;
    public bool IsRental => Product.Kind == ProductKind.Rental;
    public bool IsArchived => Product.IsArchived;
    public bool IsActive => !Product.IsArchived;
    public bool CanBook => Authorization.Allows("CreateBooking") && IsRental && IsActive && Product.Quantity > 0;
    public bool CanSetCare => Authorization.Allows("ManageItemStatus") && Status is not (ProductStatus.Rented or ProductStatus.Late);
}

public sealed class InventoryViewModel : PageViewModel
{
    private const string All = "Ø§Ù„ÙƒÙ„";
    private readonly InventoryService _service;
    private readonly SettingsService _settings;
    private readonly BookingWorkflow _workflow;
    private readonly IImageStore _images;
    private int _buffer;
    private string _search = "", _category = All, _size = All;
    private Option<ProductStatus?> _status;
    private Option<InventoryAvailabilityFilter> _availability;
    private DateTime? _from, _to;
    private bool _gallery, _showArchived, _filling;
    private ProductListRow? _selected;
    private int? _pendingId;

    public InventoryViewModel(Ui ui, InventoryService service, SettingsService settings,
        BookingWorkflow workflow, IImageStore images) : base(ui)
    {
        _service = service; _settings = settings; _workflow = workflow; _images = images;
        Pagination.PageChanged += (_, _) => _ = LoadAsync();
        Statuses = new[] { new Option<ProductStatus?>(null, All) }
            .Concat(Enum.GetValues<ProductStatus>().Where(s => s != ProductStatus.Archived)
                .Select(s => new Option<ProductStatus?>(s, Ar.Status(s)))).ToArray();
        Availabilities = new Option<InventoryAvailabilityFilter>[]
        {
            new(InventoryAvailabilityFilter.Any, All), new(InventoryAvailabilityFilter.AvailableNow, "Ù…ØªØ§ØØ© Ø§Ù„Ø¢Ù†"), new(InventoryAvailabilityFilter.InUse, "Ù…Ø­Ø¬ÙˆØ²Ø© Ø£Ùˆ Ù…Ø¤Ø¬Ø±Ø©"),
            new(InventoryAvailabilityFilter.NeedsCare, "ØªØ­ØªØ§Ø¬ Ø¹Ù†Ø§ÙŠØ©"), new(InventoryAvailabilityFilter.SoldOut, "Ù†ÙØ¯ØØª / Ù…Ø¨Ø§Ø¹ØØ©"), new(InventoryAvailabilityFilter.ForDates, "Ù…ØªØ§ØØ© ÙÙŠ ØªØ§ØØ±ÙŠØØ® Ù…Ø­ØØ¯ØØ¯")
        };
        _status = Statuses[0];
        _availability = Availabilities[0];
        _from = DateTime.Today; _to = DateTime.Today.AddDays(1);

        AddCommand = Action(() => EditAsync(null), () => Authorization.Allows("AddClothing"));
        EditCommand = Action(() => EditAsync(Selected?.Product), () => Authorization.Allows("EditClothing"));
        RemoveCommand = Action(RemoveAsync, () => Authorization.Allows("DeleteClothing"));
        RestoreCommand = Action(async () =>
        {
            if (Selected is null) return;
            await _service.RestoreAsync(Selected.Product.Id);
            Ui.Succeeded("ØªÙ…Øª Ø§Ø³ØªØ¹Ø§Ø¯Ø© Ø§Ù„Ù‚Ø·Ø¹Ø©.");
        }, () => Authorization.Allows("DeleteClothing"));
        SetCareCommand = Action<Option<CareState>>(async care =>
        {
            if (Selected is null) return;
            await _service.SetCareAsync(Selected.Product.Id, care.Value);
            Ui.Succeeded("ØªÙ… ØªØ­Ø¯ÙŠØ« Ø­Ø§Ù„Ø© Ø§Ù„Ù‚Ø·Ø¹Ø©.");
        }, _ => Authorization.Allows("ManageItemStatus"));
        BookCommand = Action(() => _workflow.NewAsync(null, Selected?.Product.Id));
        OpenBookingCommand = Action(() => Selected?.BookingId is int id ? _workflow.DetailsAsync(id) : Task.CompletedTask);
        ClearCommand = new RelayCommand(ClearFilters);
    }

    public override string Title => "Ø§Ù„Ù…Ø®Ø²ÙˆÙ†";
    public override string Subtitle => "Ø§Ù„Ø¨Ø¯Ù„ ÙˆÙ…Ù†ØªØ¬Ø§Øª Ø§Ù„Ø¨ÙŠØ¹ ÙˆØ­Ø§Ù„Ø© ÙƒÙ„ Ù‚Ø·Ø¹Ø©";

    public ObservableCollection<ProductListRow> Rows { get; } = new();
    public ObservableCollection<string> Categories { get; } = new();
    public ObservableCollection<string> Sizes { get; } = new();
    public Option<ProductStatus?>[] Statuses { get; }
    public Option<InventoryAvailabilityFilter>[] Availabilities { get; }
    public Option<CareState>[] CareStates => Options.CareStates;

    public string Search { get => _search; set { if (!_filling && SetProperty(ref _search, value)) ApplyFilter(); } }
    public PaginationViewModel Pagination { get; } = new();
    // While the lists are being refilled the combo boxes write null back; that is ignored.
    public string Category { get => _category; set { if (!_filling && value is not null && SetProperty(ref _category, value)) ApplyFilter(); } }
    public string Size { get => _size; set { if (!_filling && value is not null && SetProperty(ref _size, value)) ApplyFilter(); } }
    public Option<ProductStatus?> Status { get => _status; set { if (!_filling && value is not null && SetProperty(ref _status, value)) ApplyFilter(); } }
    public Option<InventoryAvailabilityFilter> AvailabilityChoice
    {
        get => _availability;
        set { if (!_filling && value is not null && SetProperty(ref _availability, value)) { OnPropertyChanged(nameof(ByDates)); ApplyFilter(); } }
    }
    public bool ByDates => AvailabilityChoice.Value == InventoryAvailabilityFilter.ForDates;
    public DateTime? From { get => _from; set { if (!_filling && SetProperty(ref _from, value)) ApplyFilter(); } }
    public DateTime? To { get => _to; set { if (!_filling && SetProperty(ref _to, value)) ApplyFilter(); } }
    public bool ShowArchived { get => _showArchived; set { if (!_filling && SetProperty(ref _showArchived, value)) ApplyFilter(); } }
    public bool Gallery { get => _gallery; set { SetProperty(ref _gallery, value); OnPropertyChanged(nameof(Table)); } }
    public bool Table { get => !Gallery; set => Gallery = !value; }

    public ProductListRow? Selected
    {
        get => _selected;
        set { SetProperty(ref _selected, value); OnPropertyChanged(nameof(HasSelection)); OnPropertyChanged(nameof(NoSelection)); }
    }
    public bool HasSelection => Selected is not null;
    public bool CanAddProduct => Authorization.Allows("AddClothing");
    public bool CanEditProduct => Authorization.Allows("EditClothing");
    public bool CanDeleteProduct => Authorization.Allows("DeleteClothing");
    public bool CanManageStatus => Authorization.Allows("ManageItemStatus");
    public bool NoSelection => Selected is null;
    public bool IsEmpty => Rows.Count == 0;
    public string EmptyText => Pagination.TotalItems == 0 ? "Ù„Ø§ ØªÙˆØ¬Ø¯ Ù†ØªØ§Ø¦Ø¬ Ù…Ø·Ø§Ø¨Ù‚Ø©." : "";
    public string CountText => $"{Pagination.TotalItems} Ù‚Ø·Ø¹Ø©";

    public IAsyncRelayCommand AddCommand { get; }
    public IAsyncRelayCommand EditCommand { get; }
    public IAsyncRelayCommand RemoveCommand { get; }
    public IAsyncRelayCommand RestoreCommand { get; }
    public IAsyncRelayCommand<object> SetCareCommand { get; }
    public IAsyncRelayCommand BookCommand { get; }
    public IAsyncRelayCommand OpenBookingCommand { get; }
    public IRelayCommand ClearCommand { get; }

    /// <summary>Zero means "open the new product form".</summary>
    public override void Select(int id) => _pendingId = id;

    protected override async Task FetchAsync()
    {
        var requested = _pendingId;
        _pendingId = null;
        if (requested > 0) ResetFilters();
        var selectedId = requested > 0 ? requested : Selected?.Product.Id;

        var options = await _service.FilterOptionsAsync();
        _filling = true;
        Refill(Categories, options.Categories);
        Refill(Sizes, options.Sizes);
        if (!Categories.Contains(_category)) _category = All;
        if (!Sizes.Contains(_size)) _size = All;
        _filling = false;
        OnPropertyChanged(nameof(Category)); OnPropertyChanged(nameof(Size));

        _buffer = (await _settings.GetAsync()).CleaningBufferDays;
        DateOnly? from = From is { } f ? DateOnly.FromDateTime(f) : null;
        DateOnly? to = To is { } t ? DateOnly.FromDateTime(t) : null;
        var page = await _service.ListPageAsync(Search, Category == All ? null : Category, Size == All ? null : Size,
            Status.Value, ShowArchived, AvailabilityChoice.Value, from, to, _buffer, _workflow.Today,
            Pagination.CurrentPage, Pagination.PageSize);
        Pagination.SetTotalItems(page.TotalItems);
        Rows.Reset(page.Items.Select(item =>
        {
            Booking? booking = item.BookingId is int id ? new Booking
            {
                Id = id, Status = item.BookingStatus ?? BookingStatus.Reserved,
                PickupDate = item.BookingPickup ?? default, ReturnDate = item.BookingReturn ?? default,
                Customer = item.BookingCustomer is null ? null : new Customer { FullName = item.BookingCustomer }
            } : null;
            return new ProductListRow(new ProductRow(item.Product, item.Status, booking), _images, _workflow.Today);
        }));
        Selected = Rows.FirstOrDefault(r => r.Product.Id == selectedId) ?? Rows.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(EmptyText)); OnPropertyChanged(nameof(CountText));
        if (requested == 0) { await EditAsync(null); await FetchAsync(); }
    }

    private static void Refill(ObservableCollection<string> list, IEnumerable<string> values) =>
        list.Reset(new[] { All }.Concat(values.Where(v => v.Length > 0).Distinct().OrderBy(v => v)));

    private void ResetFilters()
    {
        _filling = true;
        Search = ""; Category = All; Size = All; Status = Statuses[0]; AvailabilityChoice = Availabilities[0];
        _filling = false;
        OnPropertyChanged(nameof(ByDates));
    }

    private void ClearFilters() { ResetFilters(); ApplyFilter(); }

    private void ApplyFilter()
    {
        if (_filling) return;
        var oldPage = Pagination.CurrentPage;
        Pagination.ResetToFirstPage();
        if (oldPage == 1) _ = LoadAsync();
    }
    private async Task EditAsync(Product? product)
    {
        var code = product is null ? await _service.SuggestCodeAsync(ProductKind.Rental) : "";
        var editor = new ProductEditorViewModel(Ui, _service, _images, product, Categories.Where(c => c != All), code);
        if (!await Ui.Dialogs.ShowAsync(editor)) return;
        _pendingId = editor.SavedId;
        Ui.Succeeded("ØªÙ… Ø­ÙØ¸ Ø§Ù„Ù‚Ø·Ø¹Ø©.");
    }

    private async Task RemoveAsync()
    {
        if (Selected is null) return;
        var p = Selected.Product;
        if (!await Ui.Dialogs.ConfirmAsync("Ø­Ø°Ù Ø§Ù„Ù‚Ø·Ø¹Ø©",
                $"Ø­Ø°Ù Â«{p.Name}Â» ({p.Code})ØŸ\nØ¥Ø°Ø§ ÙƒØ§Ù† Ù„Ù‡Ø§ Ø³Ø¬Ù„ Ø­Ø¬ÙˆØ²Ø§Øª Ø£Ùˆ Ù…Ø¨ÙŠØ¹Ø§Øª ÙØ³ØªÙÙ†Ù‚Ù„ Ø¥Ù„Ù‰ Ø§Ù„Ø£Ø±Ø´ÙŠÙ Ø¨Ø¯Ù„Ù‹Ø§ Ù…Ù† Ø­Ø°ÙÙ‡Ø§.", "Ø­Ø°Ù", true)) return;
        var outcome = await _service.RemoveAsync(p.Id);
        Ui.Succeeded(outcome == RemoveOutcome.Deleted ? "ØªÙ… Ø­Ø°Ù Ø§Ù„Ù‚Ø·Ø¹Ø©." : "ØªÙ…Øª Ø£Ø±Ø´ÙØ© Ø§Ù„Ù‚Ø·Ø¹Ø© Ù„Ù„Ø­ÙØ§Ø¸ Ø¹Ù„Ù‰ Ø³Ø¬Ù„Ù‡Ø§.");
    }
}

public sealed class CareRow
{
    public CareRow(ProductRow data, IImageStore images)
    {
        Product = data.Product;
        ImagePath = images.Resolve(Product.ImageFile);
    }
    public Product Product { get; }
    public string? ImagePath { get; }
    public string Name => Product.Name;
    public string Details => $"{Product.Code}  Â·  Ù…Ù‚Ø§Ø³ {Product.Size}";
    public string Care => Ar.Care(Product.Care);
}

public sealed class BoardColumn
{
    public BoardColumn(string title, string hint, string emptyText, Tone tone)
    { Title = title; Hint = hint; EmptyText = emptyText; Tone = tone; }
    public string Title { get; }
    public string Hint { get; }
    public string EmptyText { get; }
    public Tone Tone { get; }
    public PaginationViewModel Pagination { get; } = new();
    public ObservableCollection<BookingRow> Rows { get; } = new();
    public int Count => Pagination.TotalItems;
    public bool IsEmpty => Pagination.TotalItems == 0;
    public void SetPage(PagedResult<Booking> page, Func<Booking, BookingRow> map)
    { Pagination.SetTotalItems(page.TotalItems); Rows.Reset(page.Items.Select(map)); }
}

public sealed class PreparationViewModel : PageViewModel
{
    private readonly BookingService _bookings;
    private readonly InventoryService _inventory;
    private readonly BookingWorkflow _workflow;
    private readonly IImageStore _images;
    private string _attention = "";

    public PreparationViewModel(Ui ui, BookingService bookings, InventoryService inventory, BookingWorkflow workflow, IImageStore images) : base(ui)
    {
        _bookings = bookings; _inventory = inventory; _workflow = workflow; _images = images;
        Columns.Add(new BoardColumn("محجوزة", "استلامها خلال 7 أيام", "لا توجد حجوزات قريبة تنتظر التجهيز.", Tone.Info));
        Columns.Add(new BoardColumn("تحت التجهيز", "كي وتعديل وتغليف", "لا يوجد شيء تحت التجهيز.", Tone.Warning));
        Columns.Add(new BoardColumn("جاهزة للاستلام", "اتصل بالعميل", "لا توجد طلبات جاهزة.", Tone.Success));
        Columns.Add(new BoardColumn("مع العملاء", "حسب موعد الإرجاع", "كل البدل داخل المحل.", Tone.Brand));
        foreach (var column in Columns) column.Pagination.PageChanged += (_, _) => _ = LoadAsync();
        CarePagination.PageChanged += (_, _) => _ = LoadAsync();
        OpenCommand = Action<BookingRow>(r => _workflow.DetailsAsync(r.Id));
        NextCommand = Action<BookingRow>(r => _workflow.NextStepAsync(r.Id), r => r.CanRunNextAction);
        CareDoneCommand = Action<CareRow>(async r =>
        {
            await _inventory.SetCareAsync(r.Product.Id, CareState.None);
            Ui.Succeeded($"Â«{r.Name}Â» Ø¬Ø§Ù‡Ø²Ø© Ø¹Ù„Ù‰ Ø§Ù„Ø±Ù.");
        });
    }

    public override string Title => "ØªØ¬Ù‡ÙŠØ² ÙˆØªØ³Ù„ÙŠÙ… Ø§Ù„Ø¨Ø¯Ù„";
    public override string Subtitle => Attention;
    public string Attention { get => _attention; private set { SetProperty(ref _attention, value); OnPropertyChanged(nameof(Subtitle)); } }
    public ObservableCollection<BoardColumn> Columns { get; } = new();
    public ObservableCollection<CareRow> CareQueue { get; } = new();
    public PaginationViewModel CarePagination { get; } = new();
    public bool NoCare => CareQueue.Count == 0;

    public IAsyncRelayCommand<object> OpenCommand { get; }
    public IAsyncRelayCommand<object> NextCommand { get; }
    public IAsyncRelayCommand<object> CareDoneCommand { get; }

    protected override async Task FetchAsync()
    {
        var today = _workflow.Today;
        var reserved = await _bookings.ListStatusPageAsync(BookingStatus.Reserved, today.AddDays(7), false, Columns[0].Pagination.CurrentPage, Columns[0].Pagination.PageSize);
        var preparing = await _bookings.ListStatusPageAsync(BookingStatus.Preparing, null, false, Columns[1].Pagination.CurrentPage, Columns[1].Pagination.PageSize);
        var ready = await _bookings.ListStatusPageAsync(BookingStatus.Ready, null, false, Columns[2].Pagination.CurrentPage, Columns[2].Pagination.PageSize);
        var delivered = await _bookings.ListStatusPageAsync(BookingStatus.Delivered, null, true, Columns[3].Pagination.CurrentPage, Columns[3].Pagination.PageSize);
        Columns[0].SetPage(reserved, _workflow.Row); Columns[1].SetPage(preparing, _workflow.Row);
        Columns[2].SetPage(ready, _workflow.Row); Columns[3].SetPage(delivered, _workflow.Row);
        var carePage = await _inventory.CarePageAsync(CarePagination.CurrentPage, CarePagination.PageSize);
        CarePagination.SetTotalItems(carePage.TotalItems);
        CareQueue.Reset(carePage.Items.Select(p => new CareRow(new ProductRow(p,
            p.Care == CareState.Cleaning ? ProductStatus.Cleaning : p.Care == CareState.Maintenance ? ProductStatus.Maintenance : ProductStatus.Alteration,
            null), _images)));
        var due = await _bookings.DueTodayCountAsync(today);
        var back = await _bookings.ReturnsTodayCountAsync(today);
        var late = await _bookings.LateCountAsync(today);
        Attention = $"اليوم: {due} للتسليم · {back} للاسترجاع · {late} متأخرة";
        OnPropertyChanged(nameof(NoCare));    }
}

public sealed record SaleRow(Sale Sale)
{
    public string Number => Sale.Number;
    public DateTime SoldAt => Sale.SoldAt;
    public string Date => Ar.DateTimeText(Sale.SoldAt);
    public string Customer => Sale.CustomerName.Length > 0 ? Sale.CustomerName : "Ø¹Ù…ÙŠÙ„ Ù†Ù‚Ø¯ÙŠ";
    public string Items => string.Join("ØŒ ", Sale.Items.Select(i => $"{i.Product?.Name} Ã— {i.Quantity}"));
    public string Method => Ar.Method(Sale.Method);
    public string Total => Ar.Money(Sale.Total);
    public decimal TotalValue => Sale.Total;
    public string State => Sale.IsVoided ? "Ù…Ù„ØºØ§Ø©" : "Ù…Ø¯ÙÙˆØ¹Ø©";
    public Tone Tone => Sale.IsVoided ? Tone.Neutral : Tone.Success;
    public bool CanVoid => !Sale.IsVoided;
}

public sealed class SalesViewModel : PageViewModel
{
    private readonly SalesService _service;
    private readonly IImageStore _images;
    private readonly IClock _clock;
    private string _search = "", _summary = "";
    private bool _openNew;

    public SalesViewModel(Ui ui, SalesService service, IImageStore images, IClock clock) : base(ui)
    {
        _service = service; _images = images; _clock = clock;
        Pagination.PageChanged += (_, _) => _ = LoadAsync();
        NewCommand = Action(NewAsync, () => Authorization.Allows("CreateSalesInvoice"));
        VoidCommand = Action<SaleRow>(async r =>
        {
            if (!await Ui.Dialogs.ConfirmAsync("Ø¥Ù„ØºØ§Ø¡ Ø§Ù„ÙØ§ØªÙˆØ±Ø©",
                    $"Ø¥Ù„ØºØ§Ø¡ {r.Number} Ø¨Ù‚ÙŠÙ…Ø© {r.Total}ØŸ\nØ³ØªØ¹ÙˆØ¯ Ø§Ù„ÙƒÙ…ÙŠØ© Ø¥Ù„Ù‰ Ø§Ù„Ù…Ø®Ø²ÙˆÙ† ÙˆÙŠÙØ®ØµÙ… Ø§Ù„Ù…Ø¨Ù„Øº Ù…Ù† Ù…Ø¨ÙŠØ¹Ø§Øª ÙŠÙˆÙ…Ù‡Ø§.", "Ø¥Ù„ØºØ§Ø¡ Ø§Ù„ÙØ§ØªÙˆØ±Ø©", true)) return;
            await _service.VoidAsync(r.Sale.Id);
            Ui.Succeeded("ØªÙ… Ø¥Ù„ØºØ§Ø¡ Ø§Ù„ÙØ§ØªÙˆØ±Ø©.");
            await LoadAsync();
        }, _ => Authorization.Allows("VoidSale"));
    }

    public override string Title => "Ø§Ù„Ù…Ø¨ÙŠØ¹Ø§Øª";
    public override string Subtitle => "Ø¨ÙŠØ¹ Ù…Ø¨Ø§Ø´Ø± Ù…Ø¯ÙÙˆØ¹ Ø¨Ø§Ù„ÙƒØ§Ù…Ù„";
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) { Pagination.ResetToFirstPage(); _ = LoadAsync(); } } }
    public PaginationViewModel Pagination { get; } = new();
    public ObservableCollection<SaleRow> Rows { get; } = new();
    public bool IsEmpty => Rows.Count == 0;
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public IAsyncRelayCommand NewCommand { get; }
    public IAsyncRelayCommand<object> VoidCommand { get; }
    public bool CanCreateSale => Authorization.Allows("CreateSalesInvoice");
    public bool CanVoidSale => Authorization.Allows("VoidSale");

    public override void Select(int id) => _openNew = id == 0;

    protected override async Task FetchAsync()
    {
        var page = await _service.ListPageAsync(Search, Pagination.CurrentPage, Pagination.PageSize);
        Pagination.SetTotalItems(page.TotalItems);
        Rows.Reset(page.Items.Select(s => new SaleRow(s)));
        OnPropertyChanged(nameof(IsEmpty));
        var totals = await _service.PeriodTotalsAsync(_clock.Today);
        Summary = $"مبيعات اليوم {Ar.Money(totals.Today)} · هذا الشهر {Ar.Money(totals.Month)}";
        if (_openNew) { _openNew = false; await NewAsync(); await FetchAsync(); }
    }
    private async Task NewAsync()
    {
        var products = (await _service.SellableAsync()).Select(p => new SellChoice(p, _images.Resolve(p.ImageFile)));
        var editor = new SaleEditorViewModel(Ui, _service, products);
        if (await Ui.Dialogs.ShowAsync(editor)) Ui.Succeeded("ØªÙ… ØªØ³Ø¬ÙŠÙ„ Ø§Ù„Ø¨ÙŠØ¹.");
    }
}

public sealed class ReportsViewModel : PageViewModel
{
    private readonly ReportService _service;
    private readonly SettingsService _settings;
    private readonly IReportPrinter _printer;
    private readonly IClock _clock;
    private Option<ReportType> _report;
    private DateTime? _from, _to;
    private ReportDocument? _document;

    public ReportsViewModel(Ui ui, ReportService service, SettingsService settings, IReportPrinter printer, IClock clock) : base(ui)
    {
        _service = service; _settings = settings; _printer = printer; _clock = clock;
        Pagination.PageChanged += (_, _) => UpdateVisibleTableRows();
        Reports = new Option<ReportType>[]
        {
            new(ReportType.Bookings, "Ø§Ù„Ø­Ø¬ÙˆØ²Ø§Øª"), new(ReportType.Revenue, "Ø§Ù„Ø¥ÙŠØ±Ø§Ø¯Ø§Øª ÙˆØ§Ù„ØªØ­ØµÙŠÙ„"), new(ReportType.Demand, "Ø§Ù„Ø¨Ø¯Ù„ Ø§Ù„Ø£ÙƒØ«Ø± Ø·Ù„Ø¨Ù‹Ø§"),
            new(ReportType.Customers, "Ø§Ù„Ø¹Ù…Ù„Ø§Ø¡ ÙˆØ³Ø¬Ù„Ù‡Ù…"), new(ReportType.Inventory, "Ø­Ø§Ù„Ø© Ø§Ù„Ø¨Ø¯Ù„ ÙˆØ§Ù„Ù…Ø®Ø²ÙˆÙ†")
        };
        _report = Reports[0];
        var today = _clock.Today;
        _from = new DateTime(today.Year, today.Month, 1);
        _to = _from.Value.AddMonths(1).AddDays(-1);

        ThisMonthCommand = new AsyncRelayCommand(() => SetPeriod(new DateTime(Now.Year, Now.Month, 1), new DateTime(Now.Year, Now.Month, 1).AddMonths(1).AddDays(-1)));
        LastMonthCommand = new AsyncRelayCommand(() => SetPeriod(new DateTime(Now.Year, Now.Month, 1).AddMonths(-1), new DateTime(Now.Year, Now.Month, 1).AddDays(-1)));
        TodayCommand = new AsyncRelayCommand(() => SetPeriod(Now, Now));
        ThisYearCommand = new AsyncRelayCommand(() => SetPeriod(new DateTime(Now.Year, 1, 1), new DateTime(Now.Year, 12, 31)));
        ExportCommand = new AsyncRelayCommand(ExportAsync);
        PrintCommand = new AsyncRelayCommand(PrintAsync);
    }

    private DateTime Now => _clock.Now.Date;
    public override string Title => "Ø§Ù„ØªÙ‚Ø§Ø±ÙŠØ±";
    public override string Subtitle => "ÙƒÙ„ Ø§Ù„Ø£Ø±Ù‚Ø§Ù… Ù…Ø­Ø³ÙˆØ¨Ø© Ù…Ù† Ø¨ÙŠØ§Ù†Ø§Øª Ø§Ù„Ù…Ø­Ù„ Ø§Ù„Ù…Ø³Ø¬Ù„Ø©";
    public Option<ReportType>[] Reports { get; }
    public Option<ReportType> Report { get => _report; set { if (value is not null && SetProperty(ref _report, value)) { OnPropertyChanged(nameof(UsesDates)); _ = LoadAsync(); } } }
    public bool UsesDates => Report.Value != ReportType.Inventory;
    public DateTime? From { get => _from; set { if (SetProperty(ref _from, value)) _ = LoadAsync(); } }
    public DateTime? To { get => _to; set { if (SetProperty(ref _to, value)) _ = LoadAsync(); } }
    public ReportDocument? Document
    {
        get => _document;
        private set
        {
            SetProperty(ref _document, value);
            SelectedTable = value?.Tables.FirstOrDefault();
            OnPropertyChanged(nameof(HasDocument));
        }
    }
    public bool HasDocument => Document is not null;
    private ReportTable? _table;
    public ReportTable? SelectedTable
    {
        get => _table;
        set
        {
            if (!SetProperty(ref _table, value)) return;
            Pagination.ResetToFirstPage();
            Pagination.SetTotalItems(value?.Rows.Count ?? 0);
            UpdateVisibleTableRows();
            OnPropertyChanged(nameof(TableIsEmpty));
        }
    }
    public bool TableIsEmpty => SelectedTable is { Rows.Count: 0 };
    public PaginationViewModel Pagination { get; } = new();
    public ObservableCollection<Cell[]> VisibleTableRows { get; } = new();

    private void UpdateVisibleTableRows()
    {
        VisibleTableRows.Reset(SelectedTable?.Rows.Skip((Pagination.CurrentPage - 1) * Pagination.PageSize)
            .Take(Pagination.PageSize) ?? Enumerable.Empty<Cell[]>());
    }

    public IAsyncRelayCommand ThisMonthCommand { get; }
    public IAsyncRelayCommand LastMonthCommand { get; }
    public IAsyncRelayCommand TodayCommand { get; }
    public IAsyncRelayCommand ThisYearCommand { get; }
    public IAsyncRelayCommand ExportCommand { get; }
    public IAsyncRelayCommand PrintCommand { get; }

    private Task SetPeriod(DateTime from, DateTime to)
    {
        _from = from; _to = to;
        OnPropertyChanged(nameof(From));
        OnPropertyChanged(nameof(To));
        return LoadAsync();
    }

    protected override async Task FetchAsync()
    {
        // A stale report must not stay on screen under a new selection.
        Document = null;
        if (From is not { } f || To is not { } t) return;
        var type = Report.Value;
        var result = await _service.BuildAsync(type, DateOnly.FromDateTime(f), DateOnly.FromDateTime(t));
        if (type == Report.Value && f == From && t == To) Document = result;
    }

    private async Task ExportAsync()
    {
        if (Document is not { } doc) return;
        var path = Ui.Dialogs.PickSaveFile($"{doc.Title} {_clock.Today:yyyy-MM-dd}.xlsx", "Ù…Ù„Ù Excel (*.xlsx)|*.xlsx");
        if (path is null) return;
        await Ui.RunAsync(() => Task.Run(() => XlsxExporter.Save(doc, path)), "ØªÙ… Ø­ÙØ¸ Ù…Ù„Ù Excel.");
    }

    private Task PrintAsync() => Ui.RunAsync(async () =>
    {
        if (Document is not { } doc) return;
        var shop = (await _settings.GetAsync()).ShopName;
        if (_printer.Print(doc, shop)) Ui.Succeeded("Ø£ÙØ±Ø³Ù„ Ø§Ù„ØªÙ‚Ø±ÙŠØ± Ø¥Ù„Ù‰ Ø§Ù„Ø·Ø¨Ø§Ø¹Ø©.");
    });
}

public sealed record DataLocations(string Database, string Images, string Backups, string Root);

public sealed class PermissionChoice : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    private bool _selected;
    public PermissionChoice(string section, string key, string label, bool selected) { Section=section; Key=key; Label=label; _selected=selected; CanGrant=Authorization.Allows(key); }
    public string Section { get; }
    public string Key { get; }
    public string Label { get; }
    public bool CanGrant { get; }
    public bool Selected { get=>_selected; set=>SetProperty(ref _selected,value); }
}
public sealed record PermissionGroup(string Section, ObservableCollection<PermissionChoice> Items);

public sealed class EmployeesViewModel : PageViewModel
{
    private readonly EmployeeService _service;
    private List<Employee> _all=[];
    private Employee? _selected;
    private string _search="", _name="", _username="", _password="";
    private bool _active=true;
    public EmployeesViewModel(Ui ui, EmployeeService service) : base(ui)
    {
        _service=service; NewCommand=new RelayCommand(NewEmployee); SaveCommand=new AsyncRelayCommand(SaveAsync);
        Pagination.PageChanged += (_, _) => _ = LoadAsync();
        ToggleCommand=new AsyncRelayCommand<Employee>(ToggleAsync);
        SelectAllCommand=new RelayCommand<object>(o=> { if(o is PermissionGroup group) SelectAll(group.Section,true); });
    }
    public override string Title => "Ø§Ù„Ù…ÙˆØ¸ÙÙˆÙ† ÙˆØ§Ù„ØµÙ„Ø§Ø­ÙŠØ§Øª";
    public override string Subtitle => "Ø¥Ø¯Ø§Ø±Ø© Ø­Ø³Ø§Ø¨Ø§Øª Ø§Ù„Ù…ÙˆØ¸ÙÙŠÙ† ÙˆØµÙ„Ø§Ø­ÙŠØ§Øª ÙƒÙ„ Ø¹Ù…Ù„ÙŠØ©";
    public ObservableCollection<Employee> Rows { get; }=[];
    public PaginationViewModel Pagination { get; } = new();
    public ObservableCollection<PermissionChoice> Permissions { get; }=[];
    public ObservableCollection<PermissionGroup> PermissionGroups { get; }=[];
    public IRelayCommand NewCommand { get; }
    public IAsyncRelayCommand SaveCommand { get; }
    public IAsyncRelayCommand<Employee> ToggleCommand { get; }
    public IRelayCommand<object> SelectAllCommand { get; }
    public string Search { get=>_search; set { if(SetProperty(ref _search,value)) { Pagination.ResetToFirstPage(); _ = LoadAsync(); } } }
    public Employee? Selected { get=>_selected; set { if(SetProperty(ref _selected,value)) LoadSelected(); } }
    public string FullName { get=>_name; set=>SetProperty(ref _name,value); }
    public string Username { get=>_username; set=>SetProperty(ref _username,value); }
    public string Password { get=>_password; set=>SetProperty(ref _password,value); }
    public bool IsActive { get=>_active; set=>SetProperty(ref _active,value); }
    public bool IsOwner => Authorization.IsOwner;
    public bool CanManageEmployees => Authorization.Allows("ManageEmployees");
    public bool IsEditingOwner => Selected?.IsOwner == true;
    public string EmptyText => Rows.Count==0 ? "Ù„Ø§ ØªÙˆØ¬Ø¯ Ø­Ø³Ø§Ø¨Ø§Øª Ù…ÙˆØ¸ÙÙŠÙ†." : "Ù„Ø§ ØªÙˆØ¬Ø¯ Ù†ØªØ§Ø¦Ø¬ Ù…Ø·Ø§Ø¨Ù‚Ø©.";
    protected override async Task FetchAsync()
    {
        var requestedId=Selected?.Id;
        var page=await _service.ListPageAsync(Search, Pagination.CurrentPage, Pagination.PageSize);
        Pagination.SetTotalItems(page.TotalItems);
        _all=page.Items.ToList(); Rows.Reset(_all); OnPropertyChanged(nameof(EmptyText));
        Selected=_all.FirstOrDefault(x=>x.Id==requestedId) ?? _all.FirstOrDefault();
    }
    private void NewEmployee()
    {
        Selected=null; FullName=""; Username=""; Password=""; IsActive=true; LoadPermissions([]);
        OnPropertyChanged(nameof(IsEditingOwner));
    }
    private void LoadSelected()
    {
        if(Selected is null) return;
        FullName=Selected.FullName; Username=Selected.Username; Password=""; IsActive=Selected.IsActive;
        LoadPermissions(Authorization.ReadPermissions(Selected)); OnPropertyChanged(nameof(IsEditingOwner));
    }
    private void LoadPermissions(HashSet<string> keys)
    {
        Permissions.Clear();
        PermissionGroups.Clear();
        foreach(var group in PermissionCatalog.Sections)
        {
            var items=new ObservableCollection<PermissionChoice>(group.Value.Select(key=>new PermissionChoice(group.Key,key,PermissionCatalog.Labels[key],keys.Contains(key))));
            foreach(var item in items) Permissions.Add(item);
            PermissionGroups.Add(new PermissionGroup(group.Key,items));
        }
    }
    public void SelectAll(string section, bool selected)
    { foreach(var p in Permissions.Where(p=>p.Section==section)) p.Selected=selected; }
    private async Task SaveAsync()
    {
        await Ui.RunAsync(async()=>
        {
            if(Selected?.IsOwner==true) throw new RuleException("Ù„Ø§ ÙŠÙ…ÙƒÙ† ØªØ¹Ø¯ÙŠÙ„ Ø­Ø³Ø§Ø¨ Ø§Ù„Ù…Ø§Ù„Ùƒ Ù‡Ù†Ø§.");
            await _service.SaveAsync(Selected?.Id??0,FullName,Username,Password,IsActive,Permissions.Where(p=>p.Selected).Select(p=>p.Key));
            Password=""; Ui.Succeeded("ØªÙ… Ø­ÙØ¸ Ø¨ÙŠØ§Ù†Ø§Øª Ø§Ù„Ù…ÙˆØ¸Ù ÙˆØµÙ„Ø§Ø­ÙŠØ§ØªÙ‡."); await FetchAsync();
        });
    }
    private async Task ToggleAsync(Employee? employee)
    {
        if(employee is null) return;
        var active=!employee.IsActive;
        if(!active && !await Ui.Dialogs.ConfirmAsync("Ø¥ÙŠÙ‚Ø§Ù Ø­Ø³Ø§Ø¨ Ø§Ù„Ù…ÙˆØ¸Ù",$"Ø³ÙŠÙÙ…Ù†Ø¹ {employee.FullName} Ù…Ù† ØªØ³Ø¬ÙŠÙ„ Ø§Ù„Ø¯Ø®ÙˆÙ„. Ù‡Ù„ ØªØ±ÙŠØ¯ Ø§Ù„Ù…ØªØ§Ø¨Ø¹Ø©ØŸ","Ø¥ÙŠÙ‚Ø§Ù Ø§Ù„Ø­Ø³Ø§Ø¨",true)) return;
        await Ui.RunAsync(()=>_service.SetActiveAsync(employee.Id,active),active?"ØªÙ… ØªÙØ¹ÙŠÙ„ Ø§Ù„Ø­Ø³Ø§Ø¨.":"ØªÙ… Ø¥ÙŠÙ‚Ø§Ù Ø§Ù„Ø­Ø³Ø§Ø¨.");
        await FetchAsync();
    }
}

public sealed class SettingsViewModel : PageViewModel
{
    private readonly SettingsService _service;
    private readonly SampleDataService _samples;
    private readonly ShellInfo _shell;
    private string _shopName = "", _shopPhone = "", _buffer = "1";
    private bool _soundEnabled = true, _hasSamples, _isEmpty;
    private int _volume = 25;

    public SettingsViewModel(Ui ui, SettingsService service, SampleDataService samples, ShellInfo shell, DataLocations locations) : base(ui)
    {
        _service = service; _samples = samples; _shell = shell; Locations = locations;
        SaveCommand = Action(SaveAsync);
        TestSoundCommand = new RelayCommand(() =>
        {
            Ui.Sounds.Configure(SoundEnabled, Volume);
            Ui.Sounds.Play(UiSound.Success);
        });
        OpenDataCommand = new RelayCommand(() => _ = Ui.RunAsync(() => { Ui.Dialogs.OpenFolder(Locations.Root); return Task.CompletedTask; }));
        AddSamplesCommand = Action(async () =>
        {
            await _samples.AddAsync();
            Ui.Succeeded("Ø£Ø¶ÙŠÙØª Ø¨ÙŠØ§Ù†Ø§Øª ØªØ¬Ø±ÙŠØ¨ÙŠØ©. ØªØ¸Ù‡Ø± Ø£ÙƒÙˆØ§Ø¯Ù‡Ø§ Ø¨Ø§Ù„Ø¨Ø§Ø¯Ø¦Ø© DEMO.");
        });
        RemoveSamplesCommand = Action(async () =>
        {
            if (!await Ui.Dialogs.ConfirmAsync("Ø­Ø°Ù Ø§Ù„Ø¨ÙŠØ§Ù†Ø§Øª Ø§Ù„ØªØ¬Ø±ÙŠØ¨ÙŠØ©",
                    "Ø³ØªÙØ­Ø°Ù Ø§Ù„Ø³Ø¬Ù„Ø§Øª Ø§Ù„ØªØ¬Ø±ÙŠØ¨ÙŠØ© ÙÙ‚Ø·. Ø£ÙŠ Ù‚Ø·Ø¹Ø© Ø£Ùˆ Ø¹Ù…ÙŠÙ„ ØªØ¬Ø±ÙŠØ¨ÙŠ Ø§Ø³ØªØ®Ø¯Ù…ØªÙ‡ ÙÙŠ Ø­Ø¬Ø² Ø­Ù‚ÙŠÙ‚ÙŠ Ø³ÙŠØ¨Ù‚Ù‰.", "Ø­Ø°Ù Ø§Ù„ØªØ¬Ø±ÙŠØ¨ÙŠ", true)) return;
            await _samples.RemoveAsync();
            Ui.Succeeded("Ø­ÙØ°ÙØª Ø§Ù„Ø¨ÙŠØ§Ù†Ø§Øª Ø§Ù„ØªØ¬Ø±ÙŠØ¨ÙŠØ©.");
        });
    }

    public override string Title => "Ø§Ù„Ø¥Ø¹Ø¯Ø§Ø¯Ø§Øª";
    public override string Subtitle => "Ø¨ÙŠØ§Ù†Ø§Øª Ø§Ù„Ù…Ø­Ù„ ÙˆØ§Ù„Ø£ØµÙˆØ§Øª ÙˆØ§Ù„Ø¨ÙŠØ§Ù†Ø§Øª Ø§Ù„Ù…Ø­ÙÙˆØ¸Ø©";
    public string ShopName { get => _shopName; set => SetProperty(ref _shopName, value); }
    public string ShopPhone { get => _shopPhone; set => SetProperty(ref _shopPhone, value); }
    public string BufferDays { get => _buffer; set => SetProperty(ref _buffer, value); }
    public bool SoundEnabled { get => _soundEnabled; set => SetProperty(ref _soundEnabled, value); }
    public int Volume { get => _volume; set => SetProperty(ref _volume, value); }
    public DataLocations Locations { get; }
    public bool HasSamples { get => _hasSamples; private set => SetProperty(ref _hasSamples, value); }
    public bool IsEmptyDatabase { get => _isEmpty; private set => SetProperty(ref _isEmpty, value); }
    public bool SamplesUnavailable => !HasSamples && !IsEmptyDatabase;

    public IAsyncRelayCommand SaveCommand { get; }
    public IRelayCommand TestSoundCommand { get; }
    public IRelayCommand OpenDataCommand { get; }
    public IAsyncRelayCommand AddSamplesCommand { get; }
    public IAsyncRelayCommand RemoveSamplesCommand { get; }

    protected override async Task FetchAsync()
    {
        var s = await _service.GetAsync();
        ShopName = s.ShopName; ShopPhone = s.ShopPhone; BufferDays = s.CleaningBufferDays.ToString();
        SoundEnabled = s.SoundEnabled; Volume = s.SoundVolume;
        HasSamples = await _service.HasSampleDataAsync();
        IsEmptyDatabase = await _service.IsEmptyAsync();
        OnPropertyChanged(nameof(SamplesUnavailable));
    }

    private async Task SaveAsync()
    {
        await _service.SaveAsync(new ShopSettings
        {
            ShopName = ShopName, ShopPhone = ShopPhone, SoundEnabled = SoundEnabled, SoundVolume = Volume,
            CleaningBufferDays = Input.WholeNumber(BufferDays, "Ø£ÙŠØ§Ù… Ø§Ù„ØªÙ†Ø¸ÙŠÙ")
        });
        Ui.Sounds.Configure(SoundEnabled, Volume);
        _shell.ShopName = ShopName.Trim();
        Ui.Succeeded("ØªÙ… Ø­ÙØ¸ Ø§Ù„Ø¥Ø¹Ø¯Ø§Ø¯Ø§Øª.");
    }
}
