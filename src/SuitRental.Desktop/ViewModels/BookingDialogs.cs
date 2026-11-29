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
    private string _message = "";
    private Tone _tone;

    public SuitChoice(Product product, string? imagePath) { Product = product; ImagePath = imagePath; }

    public Product Product { get; }
    public string? ImagePath { get; }
    public string Name => Product.Name;
    public string Details => $"{Product.Code}  ·  مقاس {Product.Size}  ·  {Product.Color}";
    public string Price => Ar.Money(Product.RentalPrice);
    public bool IsSelected { get => _isSelected; set { SetProperty(ref _isSelected, value); OnPropertyChanged(nameof(CanToggle)); OnPropertyChanged(nameof(ToggleText)); } }
    public bool IsAvailable { get => _isAvailable; set { SetProperty(ref _isAvailable, value); OnPropertyChanged(nameof(CanToggle)); } }
    public string Message { get => _message; set => SetProperty(ref _message, value); }
    public Tone Tone { get => _tone; set => SetProperty(ref _tone, value); }
    public bool CanToggle => IsSelected || IsAvailable;
    public string ToggleText => IsSelected ? "إزالة" : "إضافة";
}

public sealed class LineEdit : ObservableObject
{
    private string _price;
    private readonly Action _changed;

    public LineEdit(SuitChoice suit, decimal price, string notes, Action changed)
    {
        Suit = suit; _price = Ar.Number(price); Notes = notes; _changed = changed;
    }

    public SuitChoice Suit { get; }
    public string Notes { get; set; }
    public string Price { get => _price; set { if (SetProperty(ref _price, value)) _changed(); } }
}

public sealed class BookingEditorViewModel : DialogViewModel
{
    private readonly BookingService _bookings;
    private readonly CustomerService _customers;
    private readonly InventoryService _inventory;
    private readonly SettingsService _settings;
    private readonly IImageStore _images;
    private readonly IClock _clock;

    private Booking? _original;
    private List<Booking> _allBookings = new();
    private List<CustomerRow> _allCustomers = new();
    private readonly List<SuitChoice> _allSuits = new();
    private int _buffer = 1;

    private DateTime? _pickup, _return;
    private Customer? _customer;
    private string _customerSearch = "", _suitSearch = "";
    private bool _availableOnly = true;
    private string _discount = "", _extra = "", _extraNote = "", _notes = "", _deposit = "";
    private Option<PaymentMethod> _depositMethod = Options.Methods[0];

    public BookingEditorViewModel(Ui ui, BookingService bookings, CustomerService customers, InventoryService inventory,
        SettingsService settings, IImageStore images, IClock clock) : base(ui)
    {
        _bookings = bookings; _customers = customers; _inventory = inventory; _settings = settings; _images = images; _clock = clock;
        PickCustomerCommand = Commands.For<CustomerRow>(r => Customer = r.Customer);
        ChangeCustomerCommand = new RelayCommand(() => Customer = null);
        NewCustomerCommand = new AsyncRelayCommand(NewCustomerAsync);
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
    public ObservableCollection<SuitChoice> Suits { get; } = new();
    public ObservableCollection<LineEdit> Lines { get; } = new();
    public Option<PaymentMethod>[] Methods => Options.Methods;

    public IRelayCommand<object> PickCustomerCommand { get; }
    public IRelayCommand ChangeCustomerCommand { get; }
    public IAsyncRelayCommand NewCustomerCommand { get; }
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
        }
    }
    public bool HasCustomer => Customer is not null;
    public string CustomerName => Customer?.FullName ?? "";
    public string CustomerPhone => Customer?.Phone ?? "";
    public string MeasurementSummary => Measurements.Summary(Customer?.LatestMeasurement);

    public string CustomerSearch { get => _customerSearch; set { if (SetProperty(ref _customerSearch, value)) FilterCustomers(); } }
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
    private decimal SubtotalValue => Lines.Sum(l => Loose(l.Price));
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
        _allBookings = await _bookings.ListAsync();
        _allCustomers = await _customers.ListAsync();
        _buffer = (await _settings.GetAsync()).CleaningBufferDays;

        var ownIds = original?.Items.Select(i => i.ProductId).ToHashSet() ?? new HashSet<int>();
        foreach (var row in await _inventory.ListAsync())
        {
            var p = row.Product;
            if (ownIds.Contains(p.Id) || p is { Kind: ProductKind.Rental, IsArchived: false, Quantity: > 0 })
                _allSuits.Add(new SuitChoice(p, _images.Resolve(p.ImageFile)));
        }

        var today = _clock.Today;
        _pickup = (original?.PickupDate ?? today).ToDateTime(TimeOnly.MinValue);
        _return = (original?.ReturnDate ?? today.AddDays(1)).ToDateTime(TimeOnly.MinValue);

        if (original is not null)
        {
            Customer = _allCustomers.FirstOrDefault(c => c.Customer.Id == original.CustomerId)?.Customer ?? original.Customer;
            foreach (var item in original.Items)
            {
                var suit = _allSuits.FirstOrDefault(s => s.Product.Id == item.ProductId);
                if (suit is null) continue;
                suit.IsSelected = true;
                Lines.Add(new LineEdit(suit, item.Price, item.Notes, Recalculate));
            }
            _discount = original.Discount > 0 ? Ar.Number(original.Discount) : "";
            _extra = original.ExtraCharges > 0 ? Ar.Number(original.ExtraCharges) : "";
            _extraNote = original.ExtraChargesNote;
            _notes = original.Notes;
        }
        else if (customerId is not null)
        {
            Customer = _allCustomers.FirstOrDefault(c => c.Customer.Id == customerId)?.Customer;
        }

        FilterCustomers();
        RefreshAvailability();
        if (productId is not null && _allSuits.FirstOrDefault(s => s.Product.Id == productId) is { IsAvailable: true } chosen)
            Toggle(chosen);
        Recalculate();
    }

    private void FilterCustomers() => CustomerResults.Reset(_allCustomers
        .Where(c => Input.Matches(CustomerSearch, c.Customer.FullName, c.Customer.Phone)).Take(30));

    private void FilterSuits()
    {
        Suits.Reset(_allSuits
            .Where(s => !AvailableOnly || s.IsAvailable || s.IsSelected)
            .Where(s => Input.Matches(SuitSearch, s.Product.Name, s.Product.Code, s.Product.Size, s.Product.Color, s.Product.Category, s.Product.Model))
            .OrderByDescending(s => s.IsAvailable).ThenBy(s => s.Product.Code));
        OnPropertyChanged(nameof(NoSuits));
    }

    private void RefreshAvailability()
    {
        var today = _clock.Today;
        foreach (var suit in _allSuits)
        {
            if (Pickup is not { } from || Return is not { } to)
            {
                suit.IsAvailable = false; suit.Message = "حدد تاريخ الاستلام والإرجاع"; suit.Tone = Tone.Neutral;
                continue;
            }
            var result = Availability.Check(suit.Product, _allBookings, DateOnly.FromDateTime(from), DateOnly.FromDateTime(to),
                today, _buffer, _original?.Id);
            if (!SuitsEditable && suit.IsSelected)
            {
                // Already with the customer: only the extension can clash, and the service verifies it on save.
                suit.IsAvailable = true; suit.Message = "مع العميل حاليًا"; suit.Tone = Tone.Brand;
                continue;
            }
            suit.IsAvailable = result.IsAvailable;
            suit.Message = result.Warning ?? result.Message;
            suit.Tone = !result.IsAvailable ? Tone.Danger : result.Warning is null ? Tone.Success : Tone.Warning;
        }
        FilterSuits();
        OnPropertyChanged(nameof(Duration));
        OnPropertyChanged(nameof(HasConflict));
    }

    public bool HasConflict => Lines.Any(l => !l.Suit.IsAvailable);

    private void Toggle(SuitChoice? suit)
    {
        if (suit is null || !SuitsEditable || !suit.CanToggle) return;
        var line = Lines.FirstOrDefault(l => l.Suit == suit);
        if (line is not null) { Lines.Remove(line); suit.IsSelected = false; }
        else { suit.IsSelected = true; Lines.Add(new LineEdit(suit, suit.Product.RentalPrice, "", Recalculate)); }
        FilterSuits();
        Recalculate();
        OnPropertyChanged(nameof(HasConflict));
    }

    private void Recalculate()
    {
        foreach (var name in new[] { nameof(Subtotal), nameof(Total), nameof(Paid), nameof(Remaining), nameof(NoLines) })
            OnPropertyChanged(name);
    }

    private async Task NewCustomerAsync()
    {
        var editor = new CustomerEditorViewModel(Ui, _customers, null);
        if (!await Ui.Dialogs.ShowAsync(editor)) return;
        await Ui.RunAsync(async () =>
        {
            _allCustomers = await _customers.ListAsync();
            Customer = _allCustomers.First(c => c.Customer.Id == editor.SavedId).Customer;
            FilterCustomers();
        });
    }

    protected override async Task SubmitAsync()
    {
        if (Customer is null) throw new RuleException("اختر العميل أولًا.");
        if (Pickup is not { } from || Return is not { } to) throw new RuleException("حدد تاريخ الاستلام والإرجاع.");
        await _bookings.SaveAsync(new BookingDraft
        {
            Id = _original?.Id,
            CustomerId = Customer.Id,
            PickupDate = DateOnly.FromDateTime(from),
            ReturnDate = DateOnly.FromDateTime(to),
            Lines = Lines.Select(l => new BookingLine(l.Suit.Product.Id, Input.Amount(l.Price, "سعر الإيجار"), l.Notes)).ToList(),
            Discount = Input.Amount(Discount, "الخصم"),
            ExtraCharges = Input.Amount(Extra, "رسوم إضافية"),
            ExtraChargesNote = ExtraNote,
            Notes = Notes,
            Deposit = IsNew ? Input.Amount(Deposit, "العربون") : 0,
            DepositMethod = DepositMethod.Value
        });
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
    public bool HasNotes => B.Notes.Length > 0;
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
    public string ReturnDate => $"موعد الإرجاع: {Ar.LongDate(_booking.ReturnDate)}";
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
