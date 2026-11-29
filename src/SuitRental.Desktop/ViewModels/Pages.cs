using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.ViewModels;

public enum BookingFilter { Active, Today, Upcoming, Late, Out, Returned, Cancelled, All }

public sealed class BookingsViewModel : PageViewModel
{
    private readonly BookingService _service;
    private readonly BookingWorkflow _workflow;
    private List<BookingRow> _all = new();
    private string _search = "", _summary = "";
    private Option<BookingFilter> _filter;

    public BookingsViewModel(Ui ui, BookingService service, BookingWorkflow workflow) : base(ui)
    {
        _service = service; _workflow = workflow;
        Filters = new Option<BookingFilter>[]
        {
            new(BookingFilter.Active, "النشطة"), new(BookingFilter.Today, "اليوم"), new(BookingFilter.Upcoming, "القادمة"),
            new(BookingFilter.Late, "المتأخرة"), new(BookingFilter.Out, "خارج المحل"), new(BookingFilter.Returned, "المنتهية"),
            new(BookingFilter.Cancelled, "الملغاة"), new(BookingFilter.All, "الكل")
        };
        _filter = Filters[0];
        NewCommand = Action(() => _workflow.NewAsync(), () => Authorization.Allows("CreateBooking"));
        OpenCommand = Action<BookingRow>(r => _workflow.DetailsAsync(r.Id));
        NextCommand = Action<BookingRow>(r => _workflow.NextStepAsync(r.Id), r => r.CanRunNextAction);
    }

    public override string Title => "الحجوزات";
    public override string Subtitle => "إنشاء الحجوزات ومتابعة مواعيدها ومدفوعاتها";
    public Option<BookingFilter>[] Filters { get; }
    public Option<BookingFilter> Filter { get => _filter; set { if (value is not null && SetProperty(ref _filter, value)) Apply(); } }
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) Apply(); } }
    public ObservableCollection<BookingRow> Rows { get; } = new();
    public bool IsEmpty => Rows.Count == 0;
    public string EmptyText => _all.Count == 0 ? "لا توجد حجوزات بعد. ابدأ بزر «حجز جديد»." : "لا توجد حجوزات مطابقة لهذا البحث أو التصنيف.";
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    public IAsyncRelayCommand NewCommand { get; }
    public IAsyncRelayCommand<object> OpenCommand { get; }
    public IAsyncRelayCommand<object> NextCommand { get; }

    protected override async Task FetchAsync()
    {
        _all = (await _service.ListAsync()).Select(_workflow.Row).ToList();
        Apply();
    }

    private void Apply()
    {
        var today = _workflow.Today;
        IEnumerable<BookingRow> rows = Filter.Value switch
        {
            BookingFilter.Active => _all.Where(r => r.Booking.IsOpen),
            BookingFilter.Today => _all.Where(r => r.Booking.IsOpen && (r.Booking.PickupDate == today || r.Booking.ReturnDate == today)),
            BookingFilter.Upcoming => _all.Where(r => r.Booking.IsOpen && r.Booking.Status != BookingStatus.Delivered && r.Booking.PickupDate >= today),
            BookingFilter.Late => _all.Where(r => r.IsLate),
            BookingFilter.Out => _all.Where(r => r.Booking.Status == BookingStatus.Delivered),
            BookingFilter.Returned => _all.Where(r => r.Booking.Status == BookingStatus.Returned),
            BookingFilter.Cancelled => _all.Where(r => r.Booking.Status == BookingStatus.Cancelled),
            _ => _all
        };
        rows = rows.Where(r => Input.Matches(Search, r.Number, r.Customer, r.Phone, r.Suits, r.Codes));
        // Open work reads soonest first; history reads newest first.
        rows = Filter.Value is BookingFilter.Returned or BookingFilter.Cancelled or BookingFilter.All
            ? rows.OrderByDescending(r => r.PickupDate) : rows.OrderBy(r => r.PickupDate);
        Rows.Reset(rows);
        Summary = $"{Rows.Count} حجز  ·  القيمة {Ar.Money(Rows.Where(r => r.Booking.Status != BookingStatus.Cancelled).Sum(r => r.TotalValue))}  ·  المتبقي {Ar.Money(Rows.Sum(r => r.RemainingValue))}";
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }
}

public sealed record CustomerListRow(CustomerRow Data)
{
    public int Id => Data.Customer.Id;
    public string Name => Data.Customer.FullName;
    public string Phone => Data.Customer.Phone;
    public string Count => $"{Data.BookingCount} حجز";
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

    public CustomersViewModel(Ui ui, CustomerService service, BookingWorkflow workflow) : base(ui)
    {
        _service = service; _workflow = workflow;
        NewCommand = Action(() => EditAsync(null), () => Authorization.Allows("AddCustomer"));
        EditCommand = Action(() => EditAsync(_profile?.Customer), () => Authorization.Allows("EditCustomer"));
        DeleteCommand = Action(DeleteAsync, () => Authorization.Allows("DeleteCustomer"));
        BookCommand = new AsyncRelayCommand(async () => await Ui.RunAsync(() => _workflow.NewAsync(_profile?.Customer.Id)), () => Authorization.Allows("CreateBooking"));
        OpenCommand = Action<BookingRow>(r => _workflow.DetailsAsync(r.Id));
    }

    public override string Title => "العملاء والمقاسات";
    public override string Subtitle => "ملف لكل عميل: مقاساته وحجوزاته ومستحقاته";
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) Apply(); } }
    public ObservableCollection<CustomerListRow> Rows { get; } = new();
    public bool IsEmpty => Rows.Count == 0;
    public string EmptyText => _all.Count == 0 ? "لا يوجد عملاء بعد." : "لا يوجد عميل بهذا الاسم أو الرقم.";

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
    public string BookingCount => (_profile?.Bookings.Count(b => b.Status != BookingStatus.Cancelled) ?? 0).ToString();
    public List<MeasureValue> MeasureValues => Measurements.Fields(_profile?.Customer.LatestMeasurement)
        .Select(f => new MeasureValue(f.Label, f.Value is { } v ? Ar.Number(v) : "—")).ToList();
    public string MeasureCaption => _profile?.Customer.LatestMeasurement is { } m
        ? $"آخر قياس {Ar.Date(m.TakenAt)} (بالسنتيمتر){(m.Notes.Length > 0 ? " — " + m.Notes : "")}"
        : "لم تُسجل مقاسات بعد. أضفها من «تعديل البيانات».";
    public List<HistoryLine> OlderMeasurements => _profile?.Customer.Measurements
        .OrderByDescending(m => m.TakenAt).ThenByDescending(m => m.Id).Skip(1)
        .Select(m => new HistoryLine(Ar.Date(m.TakenAt), Measurements.Summary(m))).ToList() ?? new();
    public bool HasOlderMeasurements => OlderMeasurements.Count > 0;
    public List<BookingRow> Bookings => _profile?.Bookings.Select(_workflow.Row).ToList() ?? new();
    public bool NoBookings => HasProfile && _profile!.Bookings.Count == 0;
    public List<HistoryLine> Purchases => _profile?.Sales.Select(s => new HistoryLine(Ar.Date(s.SoldAt),
        $"{s.Number}  ·  {string.Join("، ", s.Items.Select(i => i.Product?.Name))}  ·  {Ar.Money(s.Total)}{(s.IsVoided ? " (ملغاة)" : "")}")).ToList() ?? new();
    public bool HasPurchases => Purchases.Count > 0;

    public IAsyncRelayCommand NewCommand { get; }
    public IAsyncRelayCommand EditCommand { get; }
    public IAsyncRelayCommand DeleteCommand { get; }
    public IAsyncRelayCommand BookCommand { get; }
    public IAsyncRelayCommand<object> OpenCommand { get; }

    /// <summary>Zero means "open the new customer form".</summary>
    public override void Select(int id) => _pendingId = id;

    protected override async Task FetchAsync()
    {
        _all = (await _service.ListAsync()).Select(r => new CustomerListRow(r)).ToList();
        var requested = _pendingId;
        _pendingId = null;
        if (requested > 0) { _search = ""; OnPropertyChanged(nameof(Search)); }
        Apply(requested > 0 ? requested : _selected?.Id);
        await LoadProfileAsync();
        if (requested == 0) { await EditAsync(null); await FetchAsync(); }
    }

    private void Apply(int? keepId = null)
    {
        keepId ??= _selected?.Id;
        Rows.Reset(_all.Where(r => Input.Matches(Search, r.Name, r.Phone)));
        var next = Rows.FirstOrDefault(r => r.Id == keepId) ?? Rows.FirstOrDefault();
        var changed = next?.Id != _selected?.Id;
        _selected = next;
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        if (changed && !IsBusy) _ = Ui.RunAsync(LoadProfileAsync);
    }

    private async Task LoadProfileAsync()
    {
        var request = ++_request;
        var profile = _selected is null ? null : await _service.GetProfileAsync(_selected.Id);
        // A slower, older request must not replace the profile the user picked afterwards.
        if (request != _request) return;
        _profile = profile;
        OnPropertyChanged(string.Empty);
    }

    private async Task EditAsync(Customer? customer)
    {
        var editor = new CustomerEditorViewModel(Ui, _service, customer);
        if (!await Ui.Dialogs.ShowAsync(editor)) return;
        _pendingId = editor.SavedId;
        Ui.Succeeded("تم حفظ بيانات العميل.");
    }

    private async Task DeleteAsync()
    {
        if (_profile is null) return;
        var c = _profile.Customer;
        if (!await Ui.Dialogs.ConfirmAsync("حذف العميل", $"سيتم حذف «{c.FullName}» ومقاساته نهائيًا.", "حذف", true)) return;
        await _service.DeleteAsync(c.Id);
        _selected = null;
        Ui.Succeeded("تم حذف العميل.");
    }
}

public sealed class ProductListRow
{
    public ProductListRow(ProductRow data, IImageStore images, DateOnly today)
    {
        Product = data.Product; Status = data.Status;
        ImagePath = images.Resolve(Product.ImageFile);
        BookingText = data.Booking is { } b
            ? $"{b.Number} · {b.Customer?.FullName} · {Ar.Date(b.PickupDate)} ← {Ar.Date(b.ReturnDate)} ({Ar.Status(b, today)})" : "";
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
    public string StatusText => Product.Kind == ProductKind.Retail && Status == ProductStatus.Available ? "متوفر" : Ar.Status(Status);
    public Tone Tone => Tones.Of(Status);
    public string Rent => Product.Kind == ProductKind.Rental ? Ar.Money(Product.RentalPrice) : "—";
    public decimal RentValue => Product.RentalPrice;
    public string Sale => Product.SalePrice > 0 ? Ar.Money(Product.SalePrice) : "—";
    public decimal SaleValue => Product.SalePrice;
    public int Quantity => Product.Quantity;
    public string Cost => Product.PurchaseCost > 0 ? Ar.Money(Product.PurchaseCost) : "—";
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

public enum AvailabilityFilter { Any, AvailableNow, InUse, NeedsCare, SoldOut, ForDates }

public sealed class InventoryViewModel : PageViewModel
{
    private const string All = "الكل";
    private readonly InventoryService _service;
    private readonly BookingService _bookings;
    private readonly SettingsService _settings;
    private readonly BookingWorkflow _workflow;
    private readonly IImageStore _images;
    private List<ProductListRow> _all = new();
    private List<Booking> _allBookings = new();
    private int _buffer;
    private string _search = "", _category = All, _size = All;
    private Option<ProductStatus?> _status;
    private Option<AvailabilityFilter> _availability;
    private DateTime? _from, _to;
    private bool _gallery, _showArchived, _filling;
    private ProductListRow? _selected;
    private int? _pendingId;

    public InventoryViewModel(Ui ui, InventoryService service, BookingService bookings, SettingsService settings,
        BookingWorkflow workflow, IImageStore images) : base(ui)
    {
        _service = service; _bookings = bookings; _settings = settings; _workflow = workflow; _images = images;
        Statuses = new[] { new Option<ProductStatus?>(null, All) }
            .Concat(Enum.GetValues<ProductStatus>().Where(s => s != ProductStatus.Archived)
                .Select(s => new Option<ProductStatus?>(s, Ar.Status(s)))).ToArray();
        Availabilities = new Option<AvailabilityFilter>[]
        {
            new(AvailabilityFilter.Any, All), new(AvailabilityFilter.AvailableNow, "متاحة الآن"), new(AvailabilityFilter.InUse, "محجوزة أو مؤجرة"),
            new(AvailabilityFilter.NeedsCare, "تحتاج عناية"), new(AvailabilityFilter.SoldOut, "نفدت / مباعة"), new(AvailabilityFilter.ForDates, "متاحة في تاريخ محدد")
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
            Ui.Succeeded("تمت استعادة القطعة.");
        }, () => Authorization.Allows("DeleteClothing"));
        SetCareCommand = Action<Option<CareState>>(async care =>
        {
            if (Selected is null) return;
            await _service.SetCareAsync(Selected.Product.Id, care.Value);
            Ui.Succeeded("تم تحديث حالة القطعة.");
        }, _ => Authorization.Allows("ManageItemStatus"));
        BookCommand = Action(() => _workflow.NewAsync(null, Selected?.Product.Id));
        OpenBookingCommand = Action(() => Selected?.BookingId is int id ? _workflow.DetailsAsync(id) : Task.CompletedTask);
        ClearCommand = new RelayCommand(ClearFilters);
    }

    public override string Title => "المخزون";
    public override string Subtitle => "البدل ومنتجات البيع وحالة كل قطعة";

    public ObservableCollection<ProductListRow> Rows { get; } = new();
    public ObservableCollection<string> Categories { get; } = new();
    public ObservableCollection<string> Sizes { get; } = new();
    public Option<ProductStatus?>[] Statuses { get; }
    public Option<AvailabilityFilter>[] Availabilities { get; }
    public Option<CareState>[] CareStates => Options.CareStates;

    public string Search { get => _search; set { if (SetProperty(ref _search, value)) Apply(); } }
    // While the lists are being refilled the combo boxes write null back; that is ignored.
    public string Category { get => _category; set { if (!_filling && value is not null && SetProperty(ref _category, value)) Apply(); } }
    public string Size { get => _size; set { if (!_filling && value is not null && SetProperty(ref _size, value)) Apply(); } }
    public Option<ProductStatus?> Status { get => _status; set { if (value is not null && SetProperty(ref _status, value)) Apply(); } }
    public Option<AvailabilityFilter> AvailabilityChoice
    {
        get => _availability;
        set { if (value is not null && SetProperty(ref _availability, value)) { OnPropertyChanged(nameof(ByDates)); Apply(); } }
    }
    public bool ByDates => AvailabilityChoice.Value == AvailabilityFilter.ForDates;
    public DateTime? From { get => _from; set { if (SetProperty(ref _from, value)) Apply(); } }
    public DateTime? To { get => _to; set { if (SetProperty(ref _to, value)) Apply(); } }
    public bool ShowArchived { get => _showArchived; set { if (SetProperty(ref _showArchived, value)) Apply(); } }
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
    public string EmptyText => _all.Count == 0 ? "المخزون فارغ. أضف أول بدلة بصورتها وسعرها." : "لا توجد قطع تطابق البحث والفلاتر.";
    public string CountText => $"{Rows.Count} من {_all.Count(r => ShowArchived || r.IsActive)}";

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
        var today = _workflow.Today;
        _all = (await _service.ListAsync()).Select(r => new ProductListRow(r, _images, today)).ToList();
        _allBookings = await _bookings.ListAsync();
        _buffer = (await _settings.GetAsync()).CleaningBufferDays;

        _filling = true;
        Refill(Categories, _all.Select(r => r.Category));
        Refill(Sizes, _all.Select(r => r.Size));
        _filling = false;
        if (!Categories.Contains(_category)) _category = All;
        if (!Sizes.Contains(_size)) _size = All;
        OnPropertyChanged(nameof(Category));
        OnPropertyChanged(nameof(Size));

        var requested = _pendingId;
        _pendingId = null;
        if (requested > 0) ClearFilters();
        Apply(requested > 0 ? requested : null);
        if (requested == 0) { await EditAsync(null); await FetchAsync(); }
    }

    private static void Refill(ObservableCollection<string> list, IEnumerable<string> values) =>
        list.Reset(new[] { All }.Concat(values.Where(v => v.Length > 0).Distinct().OrderBy(v => v)));

    private void ClearFilters()
    {
        Search = ""; Category = All; Size = All; Status = Statuses[0]; AvailabilityChoice = Availabilities[0];
    }

    private void Apply(int? selectId = null)
    {
        selectId ??= Selected?.Product.Id;
        var today = _workflow.Today;
        Rows.Reset(_all.Where(r =>
            (ShowArchived || r.IsActive) &&
            (Category == All || r.Category == Category) &&
            (Size == All || r.Size == Size) &&
            (Status.Value is null || r.Status == Status.Value) &&
            Input.Matches(Search, r.Name, r.Code, r.Model, r.Color, r.Category, r.Size) &&
            AvailabilityChoice.Value switch
            {
                AvailabilityFilter.AvailableNow => r.Status == ProductStatus.Available,
                AvailabilityFilter.InUse => r.Status is ProductStatus.Reserved or ProductStatus.Preparing or ProductStatus.Ready or ProductStatus.Rented or ProductStatus.Late,
                AvailabilityFilter.NeedsCare => r.Product.Care != CareState.None,
                AvailabilityFilter.SoldOut => r.Status == ProductStatus.OutOfStock,
                AvailabilityFilter.ForDates => From is { } f && To is { } t &&
                    Availability.Check(r.Product, _allBookings, DateOnly.FromDateTime(f), DateOnly.FromDateTime(t), today, _buffer).IsAvailable,
                _ => true
            }));
        Selected = Rows.FirstOrDefault(r => r.Product.Id == selectId) ?? Rows.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CountText));
    }

    private async Task EditAsync(Product? product)
    {
        var code = product is null ? await _service.SuggestCodeAsync(ProductKind.Rental) : "";
        var editor = new ProductEditorViewModel(Ui, _service, _images, product, _all.Select(r => r.Category), code);
        if (!await Ui.Dialogs.ShowAsync(editor)) return;
        _pendingId = editor.SavedId;
        Ui.Succeeded("تم حفظ القطعة.");
    }

    private async Task RemoveAsync()
    {
        if (Selected is null) return;
        var p = Selected.Product;
        if (!await Ui.Dialogs.ConfirmAsync("حذف القطعة",
                $"حذف «{p.Name}» ({p.Code})؟\nإذا كان لها سجل حجوزات أو مبيعات فستُنقل إلى الأرشيف بدلًا من حذفها.", "حذف", true)) return;
        var outcome = await _service.RemoveAsync(p.Id);
        Ui.Succeeded(outcome == RemoveOutcome.Deleted ? "تم حذف القطعة." : "تمت أرشفة القطعة للحفاظ على سجلها.");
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
    public string Details => $"{Product.Code}  ·  مقاس {Product.Size}";
    public string Care => Ar.Care(Product.Care);
}

public sealed class BoardColumn
{
    public BoardColumn(string title, string hint, string emptyText, Tone tone, List<BookingRow> rows)
    {
        Title = title; Hint = hint; EmptyText = emptyText; Tone = tone; Rows = rows;
    }
    public string Title { get; }
    public string Hint { get; }
    public string EmptyText { get; }
    public Tone Tone { get; }
    public List<BookingRow> Rows { get; }
    public int Count => Rows.Count;
    public bool IsEmpty => Rows.Count == 0;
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
        OpenCommand = Action<BookingRow>(r => _workflow.DetailsAsync(r.Id));
        NextCommand = Action<BookingRow>(r => _workflow.NextStepAsync(r.Id), r => r.CanRunNextAction);
        CareDoneCommand = Action<CareRow>(async r =>
        {
            await _inventory.SetCareAsync(r.Product.Id, CareState.None);
            Ui.Succeeded($"«{r.Name}» جاهزة على الرف.");
        });
    }

    public override string Title => "تجهيز وتسليم البدل";
    public override string Subtitle => Attention;
    public string Attention { get => _attention; private set { SetProperty(ref _attention, value); OnPropertyChanged(nameof(Subtitle)); } }
    public ObservableCollection<BoardColumn> Columns { get; } = new();
    public ObservableCollection<CareRow> CareQueue { get; } = new();
    public bool NoCare => CareQueue.Count == 0;

    public IAsyncRelayCommand<object> OpenCommand { get; }
    public IAsyncRelayCommand<object> NextCommand { get; }
    public IAsyncRelayCommand<object> CareDoneCommand { get; }

    protected override async Task FetchAsync()
    {
        var today = _workflow.Today;
        var open = (await _bookings.ListAsync()).Where(b => b.IsOpen).ToList();
        List<BookingRow> Pick(Func<Booking, bool> where, bool byReturn = false) =>
            open.Where(where).OrderBy(b => byReturn ? b.ReturnDate : b.PickupDate).Select(_workflow.Row).ToList();

        Columns.Reset(new[]
        {
            new BoardColumn("محجوزة", "استلامها خلال 7 أيام", "لا توجد حجوزات قريبة تنتظر التجهيز.", Tone.Info,
                Pick(b => b.Status == BookingStatus.Reserved && b.PickupDate <= today.AddDays(7))),
            new BoardColumn("تحت التجهيز", "كي وتعديل وتغليف", "لا يوجد شيء تحت التجهيز.", Tone.Warning, Pick(b => b.Status == BookingStatus.Preparing)),
            new BoardColumn("جاهزة للاستلام", "بانتظار العميل", "لا توجد طلبات جاهزة.", Tone.Success, Pick(b => b.Status == BookingStatus.Ready)),
            new BoardColumn("مع العملاء", "حسب موعد الإرجاع", "كل البدل داخل المحل.", Tone.Brand, Pick(b => b.Status == BookingStatus.Delivered, true))
        });
        CareQueue.Reset((await _inventory.ListAsync())
            .Where(r => r.Product is { IsArchived: false, Quantity: > 0 } && r.Product.Care != CareState.None && r.Status is not (ProductStatus.Rented or ProductStatus.Late))
            .Select(r => new CareRow(r, _images)));

        var due = open.Count(b => b.Status != BookingStatus.Delivered && b.PickupDate == today);
        var back = open.Count(b => b.Status == BookingStatus.Delivered && b.ReturnDate == today);
        var late = open.Count(b => b.IsLate(today));
        Attention = $"اليوم: {due} للتسليم  ·  {back} للاسترجاع  ·  {late} متأخرة";
        OnPropertyChanged(nameof(NoCare));
    }
}

public sealed record SaleRow(Sale Sale)
{
    public string Number => Sale.Number;
    public DateTime SoldAt => Sale.SoldAt;
    public string Date => Ar.DateTimeText(Sale.SoldAt);
    public string Customer => Sale.CustomerName.Length > 0 ? Sale.CustomerName : "عميل نقدي";
    public string Items => string.Join("، ", Sale.Items.Select(i => $"{i.Product?.Name} × {i.Quantity}"));
    public string Method => Ar.Method(Sale.Method);
    public string Total => Ar.Money(Sale.Total);
    public decimal TotalValue => Sale.Total;
    public string State => Sale.IsVoided ? "ملغاة" : "مدفوعة";
    public Tone Tone => Sale.IsVoided ? Tone.Neutral : Tone.Success;
    public bool CanVoid => !Sale.IsVoided;
}

public sealed class SalesViewModel : PageViewModel
{
    private readonly SalesService _service;
    private readonly CustomerService _customers;
    private readonly IImageStore _images;
    private readonly IClock _clock;
    private List<SaleRow> _all = new();
    private string _search = "", _summary = "";
    private bool _openNew;

    public SalesViewModel(Ui ui, SalesService service, CustomerService customers, IImageStore images, IClock clock) : base(ui)
    {
        _service = service; _customers = customers; _images = images; _clock = clock;
        NewCommand = Action(NewAsync, () => Authorization.Allows("CreateSalesInvoice"));
        VoidCommand = Action<SaleRow>(async r =>
        {
            if (!await Ui.Dialogs.ConfirmAsync("إلغاء الفاتورة",
                    $"إلغاء {r.Number} بقيمة {r.Total}؟\nستعود الكمية إلى المخزون ويُخصم المبلغ من مبيعات يومها.", "إلغاء الفاتورة", true)) return;
            await _service.VoidAsync(r.Sale.Id);
            Ui.Succeeded("تم إلغاء الفاتورة.");
        }, _ => Authorization.Allows("VoidSale"));
    }

    public override string Title => "المبيعات";
    public override string Subtitle => "بيع مباشر مدفوع بالكامل";
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) Apply(); } }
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
        _all = (await _service.ListAsync()).Select(s => new SaleRow(s)).ToList();
        Apply();
        var today = _clock.Today;
        var live = _all.Where(r => !r.Sale.IsVoided).ToList();
        Summary = $"مبيعات اليوم {Ar.Money(live.Where(r => DateOnly.FromDateTime(r.SoldAt) == today).Sum(r => r.TotalValue))}  ·  " +
                  $"هذا الشهر {Ar.Money(live.Where(r => r.SoldAt.Year == today.Year && r.SoldAt.Month == today.Month).Sum(r => r.TotalValue))}";
        if (_openNew) { _openNew = false; await NewAsync(); await FetchAsync(); }
    }

    private void Apply()
    {
        Rows.Reset(_all.Where(r => Input.Matches(Search, r.Number, r.Customer, r.Items)));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private async Task NewAsync()
    {
        var products = (await _service.SellableAsync()).Select(p => new SellChoice(p, _images.Resolve(p.ImageFile)));
        var editor = new SaleEditorViewModel(Ui, _service, products, await _customers.ListAsync());
        if (await Ui.Dialogs.ShowAsync(editor)) Ui.Succeeded("تم تسجيل البيع.");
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
        Reports = new Option<ReportType>[]
        {
            new(ReportType.Bookings, "الحجوزات"), new(ReportType.Revenue, "الإيرادات والتحصيل"), new(ReportType.Demand, "البدل الأكثر طلبًا"),
            new(ReportType.Customers, "العملاء وسجلهم"), new(ReportType.Inventory, "حالة البدل والمخزون")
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
    public override string Title => "التقارير";
    public override string Subtitle => "كل الأرقام محسوبة من بيانات المحل المسجلة";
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
        set { SetProperty(ref _table, value); OnPropertyChanged(nameof(TableIsEmpty)); }
    }
    public bool TableIsEmpty => SelectedTable is { Rows.Count: 0 };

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
        var path = Ui.Dialogs.PickSaveFile($"{doc.Title} {_clock.Today:yyyy-MM-dd}.xlsx", "ملف Excel (*.xlsx)|*.xlsx");
        if (path is null) return;
        await Ui.RunAsync(() => Task.Run(() => XlsxExporter.Save(doc, path)), "تم حفظ ملف Excel.");
    }

    private Task PrintAsync() => Ui.RunAsync(async () =>
    {
        if (Document is not { } doc) return;
        var shop = (await _settings.GetAsync()).ShopName;
        if (_printer.Print(doc, shop)) Ui.Succeeded("أُرسل التقرير إلى الطباعة.");
    });
}

public sealed record DataLocations(string Database, string Images, string Backups, string Root);

public sealed class PermissionChoice : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    private bool _selected;
    public PermissionChoice(string section, string key, string label, bool selected) { Section=section; Key=key; Label=label; _selected=selected; CanGrant=Authorization.IsOwner || Authorization.Allows(key); }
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
        ToggleCommand=new AsyncRelayCommand<Employee>(ToggleAsync);
        SelectAllCommand=new RelayCommand<object>(o=> { if(o is PermissionGroup group) SelectAll(group.Section,true); });
    }
    public override string Title => "الموظفون والصلاحيات";
    public override string Subtitle => "إدارة حسابات الموظفين وصلاحيات كل عملية";
    public ObservableCollection<Employee> Rows { get; }=[];
    public ObservableCollection<PermissionChoice> Permissions { get; }=[];
    public ObservableCollection<PermissionGroup> PermissionGroups { get; }=[];
    public IRelayCommand NewCommand { get; }
    public IAsyncRelayCommand SaveCommand { get; }
    public IAsyncRelayCommand<Employee> ToggleCommand { get; }
    public IRelayCommand<object> SelectAllCommand { get; }
    public string Search { get=>_search; set { if(SetProperty(ref _search,value)) Filter(); } }
    public Employee? Selected { get=>_selected; set { if(SetProperty(ref _selected,value)) LoadSelected(); } }
    public string FullName { get=>_name; set=>SetProperty(ref _name,value); }
    public string Username { get=>_username; set=>SetProperty(ref _username,value); }
    public string Password { get=>_password; set=>SetProperty(ref _password,value); }
    public bool IsActive { get=>_active; set=>SetProperty(ref _active,value); }
    public bool IsOwner => Authorization.IsOwner;
    public bool CanManageEmployees => Authorization.IsOwner || Authorization.Allows("ManageEmployees");
    public bool IsEditingOwner => Selected?.IsOwner == true;
    public string EmptyText => Rows.Count==0 ? "لا توجد حسابات موظفين." : "لا توجد نتائج مطابقة.";
    protected override async Task FetchAsync()
    {
        _all=await _service.ListAsync(); Filter(); OnPropertyChanged(nameof(EmptyText));
        if(Selected is not null) Selected=_all.FirstOrDefault(x=>x.Id==Selected.Id);
    }
    private void Filter()
    {
        var q=Input.Searchable(Search);
        Rows.Reset(_all.Where(e=>Input.Matches(q,e.FullName,e.Username)));
        OnPropertyChanged(nameof(EmptyText));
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
            if(Selected?.IsOwner==true) throw new RuleException("لا يمكن تعديل حساب المالك هنا.");
            await _service.SaveAsync(Selected?.Id??0,FullName,Username,Password,IsActive,Permissions.Where(p=>p.Selected).Select(p=>p.Key));
            Password=""; Ui.Succeeded("تم حفظ بيانات الموظف وصلاحياته."); await FetchAsync();
        });
    }
    private async Task ToggleAsync(Employee? employee)
    {
        if(employee is null) return;
        var active=!employee.IsActive;
        if(!active && !await Ui.Dialogs.ConfirmAsync("إيقاف حساب الموظف",$"سيُمنع {employee.FullName} من تسجيل الدخول. هل تريد المتابعة؟","إيقاف الحساب",true)) return;
        await Ui.RunAsync(()=>_service.SetActiveAsync(employee.Id,active),active?"تم تفعيل الحساب.":"تم إيقاف الحساب.");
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
            Ui.Succeeded("أضيفت بيانات تجريبية. تظهر أكوادها بالبادئة DEMO.");
        });
        RemoveSamplesCommand = Action(async () =>
        {
            if (!await Ui.Dialogs.ConfirmAsync("حذف البيانات التجريبية",
                    "ستُحذف السجلات التجريبية فقط. أي قطعة أو عميل تجريبي استخدمته في حجز حقيقي سيبقى.", "حذف التجريبي", true)) return;
            await _samples.RemoveAsync();
            Ui.Succeeded("حُذفت البيانات التجريبية.");
        });
    }

    public override string Title => "الإعدادات";
    public override string Subtitle => "بيانات المحل والأصوات والبيانات المحفوظة";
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
            CleaningBufferDays = Input.WholeNumber(BufferDays, "أيام التنظيف")
        });
        Ui.Sounds.Configure(SoundEnabled, Volume);
        _shell.ShopName = ShopName.Trim();
        Ui.Succeeded("تم حفظ الإعدادات.");
    }
}
