using System.Threading;
using SuitRental.Application;
using SuitRental.Domain;
using CommunityToolkit.Mvvm.Input;

namespace SuitRental.Desktop.ViewModels;

public sealed class BookingCreationPageViewModel : PageViewModel
{
    public BookingCreationPageViewModel(Ui ui, BookingEditorViewModel editor) : base(ui)
    {
        Editor = editor;
        BackCommand = new RelayCommand(() => Editor.CancelCommand.Execute(null), () => !Editor.IsBusy);
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Editor.IsBusy)) BackCommand.NotifyCanExecuteChanged();
        };
        ReviewCommand = new RelayCommand(OpenReview, () => !Editor.IsBusy);
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Editor.IsBusy)) ReviewCommand.NotifyCanExecuteChanged();
        };
        Editor.CloseRequested += result => Finished?.Invoke(result);
    }

    public BookingEditorViewModel Editor { get; }
    public IRelayCommand BackCommand { get; }
    public IRelayCommand ReviewCommand { get; }
    public event Action<bool>? Finished;
    public event Action<BookingReviewPageViewModel>? ReviewRequested;
    public override string Title => "إنشاء حجز جديد";
    public override string Subtitle => "اختر العميل والمواعيد والقطع، ثم راجع تفاصيل الحجز قبل التأكيد.";
    protected override Task FetchAsync() => Task.CompletedTask;

    private void OpenReview()
    {
        try
        {
            _ = Editor.CreateDraftForReview();
            Editor.ShowReviewValidationError("");
            ReviewRequested?.Invoke(new BookingReviewPageViewModel(Ui, Editor));
        }
        catch (RuleException ex)
        {
            Ui.Sounds.Play(UiSound.Warning);
            Editor.ShowReviewValidationError(ex.Message);
        }
        catch (Exception ex)
        {
            Ui.Log.Write(ex);
            Editor.ShowReviewValidationError("تعذر مراجعة الحجز: " + ex.Message);
        }
    }
}

/// <summary>One outfit or rented item of a saved booking, as its confirmation lists it.</summary>
public sealed record BookingItemSummary(string Name, string Detail, string Amount);

/// <summary>A saved booking as its confirmation shows it: the number it was stored with and what it contains.</summary>
public sealed record BookingConfirmation
{
    public required string Code { get; init; }
    public required string CustomerName { get; init; }
    public required string CustomerPhone { get; init; }
    public required string PickupText { get; init; }
    public required string ReturnText { get; init; }
    public required string Total { get; init; }
    public required string Paid { get; init; }
    public required string Remaining { get; init; }
    public required IReadOnlyList<BookingItemSummary> Items { get; init; }

    /// <summary>Amounts always come from <see cref="Ar.Money"/>, so nothing owed always reads like this.</summary>
    public bool HasRemaining => Remaining != Ar.Money(0m);

    /// <summary>Reads the confirmation off the booking exactly as it is stored.</summary>
    public static BookingConfirmation FromSaved(Booking b)
    {
        // The rule Booking.Subtotal applies too: an item belongs to an outfit only when that outfit is among the snapshots.
        var outfits = b.OutfitSnapshots.Where(x => x.OutfitIdSnapshot is int).Select(x => x.OutfitIdSnapshot!.Value).ToHashSet();
        var items = b.OutfitSnapshots
            .Select(s => new BookingItemSummary(s.OutfitNameSnapshot, Count(s.Units), Ar.Money(s.FinalPrice)))
            .Concat(b.Items.Where(i => i.OutfitIdSnapshot is not int outfitId || !outfits.Contains(outfitId)).Select(i =>
            {
                var size = i.ProductSizeSnapshot.Length > 0 ? i.ProductSizeSnapshot : i.Product?.Size ?? "";
                return new BookingItemSummary(
                    i.ProductNameSnapshot.Length > 0 ? i.ProductNameSnapshot : i.Product?.Name ?? "",
                    string.Join(" · ", new[] { size.Length > 0 ? $"مقاس {size}" : "", Count(i.Quantity) }.Where(x => x.Length > 0)),
                    Ar.Money(i.Price * i.Quantity));
            }))
            .ToList();
        return new BookingConfirmation
        {
            Code = b.Number,
            CustomerName = b.Customer?.FullName ?? "",
            CustomerPhone = b.Customer?.Phone ?? "",
            PickupText = Ar.Date(b.PickupDate),
            ReturnText = Ar.Date(b.ReturnDate),
            Total = Ar.Money(b.Total),
            Paid = Ar.Money(b.Collected),
            Remaining = Ar.Money(b.Remaining),
            Items = items
        };
    }

    /// <summary>For when the stored booking cannot be read back: shows what was just reviewed instead.</summary>
    public static BookingConfirmation FromDraft(int id, BookingEditorViewModel editor)
    {
        var items = editor.OutfitCompositions
            .Select(c => new BookingItemSummary(c.OutfitName, Count(c.ToComposition().Units), Ar.Money(c.Total)))
            .Concat(editor.Lines.Select(l =>
            {
                var size = l.Suit.Product.Size;
                return new BookingItemSummary(l.Suit.Product.Name,
                    string.Join(" · ", new[] { size.Length > 0 ? $"مقاس {size}" : "", Count(l.Quantity) }.Where(x => x.Length > 0)),
                    Ar.Money(l.Suit.Product.RentalPrice * l.Quantity));
            }))
            .ToList();
        return new BookingConfirmation
        {
            // A booking's number follows from its stored id, so this is the number the stored booking carries.
            Code = new Booking { Id = id }.Number,
            CustomerName = editor.DraftCustomerName,
            CustomerPhone = editor.DraftCustomerPhone,
            PickupText = editor.Pickup is { } from ? Ar.Date(DateOnly.FromDateTime(from)) : "",
            ReturnText = editor.Return is { } to ? Ar.Date(DateOnly.FromDateTime(to)) : "",
            Total = editor.Total,
            Paid = editor.Paid,
            Remaining = editor.Remaining,
            Items = items
        };
    }

    private static string Count(int count) => count > 1 ? $"العدد: {count}" : "";
}

public sealed class BookingReviewPageViewModel : PageViewModel
{
    private bool _isSaving;
    private string _error = "";
    private BookingConfirmation? _confirmation;
    private string _copyMessage = "";
    private bool _copyFailed;
    private CancellationTokenSource? _copyFeedback;

    public BookingReviewPageViewModel(Ui ui, BookingEditorViewModel editor) : base(ui)
    {
        Editor = editor;
        BackToEditCommand = new RelayCommand(() => BackRequested?.Invoke(), () => !IsSaving);
        CompleteBookingCommand = new AsyncRelayCommand(CompleteBookingAsync, () => !IsSaving && !IsConfirmed);
        CloseCommand = new RelayCommand(() => CloseRequested?.Invoke());
        CopyCodeCommand = new RelayCommand(CopyCode, () => IsConfirmed);
        // Escape is the usual way out of a dialog: back to the form first, and close once the booking is saved.
        EscapeCommand = new RelayCommand(() => (IsConfirmed ? CloseRequested : BackRequested)?.Invoke(), () => !IsSaving);
    }

    public BookingEditorViewModel Editor { get; }
    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (!SetProperty(ref _isSaving, value)) return;
            BackToEditCommand.NotifyCanExecuteChanged();
            CompleteBookingCommand.NotifyCanExecuteChanged();
            EscapeCommand.NotifyCanExecuteChanged();
        }
    }
    public string Error { get => _error; private set => SetProperty(ref _error, value); }
    public string CustomerName => Editor.DraftCustomerName;
    public string CustomerPhone => Editor.DraftCustomerPhone;
    public string CustomerAddress => Editor.DraftCustomerAddress;
    public string PickupText => Editor.Pickup is { } from ? Ar.Date(DateOnly.FromDateTime(from)) : "";
    public string ReturnText => Editor.Return is { } to ? Ar.Date(DateOnly.FromDateTime(to)) : "";
    public string Duration => Editor.Duration;
    public string Subtotal => Editor.Subtotal;
    public string Discount => Ar.Money(Input.TryAmount(Editor.Discount, out var discount) ? discount : 0m);
    public string ExtraCharges => Ar.Money(Input.TryAmount(Editor.Extra, out var extra) ? extra : 0m);
    public string Total => Editor.Total;
    public string Paid => Editor.Paid;
    public string Remaining => Editor.Remaining;

    /// <summary>The saved booking. It is set only once the save has succeeded; until then there is no code to show.</summary>
    public BookingConfirmation? Confirmation
    {
        get => _confirmation;
        private set
        {
            if (!SetProperty(ref _confirmation, value)) return;
            OnPropertyChanged(nameof(IsConfirmed));
            OnPropertyChanged(nameof(IsReview));
            CompleteBookingCommand.NotifyCanExecuteChanged();
            CopyCodeCommand.NotifyCanExecuteChanged();
        }
    }
    public bool IsConfirmed => Confirmation is not null;
    public bool IsReview => Confirmation is null;
    /// <summary>What the code card says after a copy: thanks, or why the clipboard was unavailable.</summary>
    public string CopyMessage { get => _copyMessage; private set => SetProperty(ref _copyMessage, value); }
    public bool CopyFailed { get => _copyFailed; private set => SetProperty(ref _copyFailed, value); }

    public IRelayCommand BackToEditCommand { get; }
    public IAsyncRelayCommand CompleteBookingCommand { get; }
    public IRelayCommand CloseCommand { get; }
    public IRelayCommand CopyCodeCommand { get; }
    public IRelayCommand EscapeCommand { get; }
    public event Action? BackRequested;
    public event Action? CloseRequested;

    public override string Title => "مراجعة الحجز";
    public override string Subtitle => "راجع بيانات العميل والقطع والمبالغ قبل إتمام الحجز.";
    protected override Task FetchAsync() => Task.CompletedTask;

    private async Task CompleteBookingAsync()
    {
        if (IsSaving || IsConfirmed) return;
        IsSaving = true;
        Error = "";
        try
        {
            var notification = new BookingCreatedNotification(Editor.DraftCustomerName, Editor.DraftCustomerPhone, Editor.Paid, Editor.Remaining);
            var id = await Editor.SaveReviewedBookingAsync();
            if (id <= 0) throw new InvalidOperationException("BookingService did not return a persisted booking id.");

            // BookingService returns only after its data-store write and commit have succeeded. The booking exists from
            // here on, so everything below only presents it and nothing leads back to the save button.
            Booking? stored = null;
            try { stored = await Editor.GetSavedBookingAsync(id); }
            catch (Exception ex) { Ui.Log.Write(ex); }
            Confirmation = stored is null ? BookingConfirmation.FromDraft(id, Editor) : BookingConfirmation.FromSaved(stored);

            Ui.Sounds.Play(UiSound.Success);
            Ui.Notify.BookingCreated(notification);
            try { await Editor.ResetForNewBookingAsync(); }
            catch (Exception ex)
            {
                Ui.Log.Write(ex);
                Editor.ShowReviewValidationError("تم حفظ الحجز، لكن تعذر تحديث بيانات الاختيار. حدّث الصفحة قبل إنشاء حجز جديد.");
            }
        }
        catch (RuleException ex)
        {
            Ui.Sounds.Play(UiSound.Warning);
            Error = ex.Message;
        }
        catch (Exception ex)
        {
            Ui.Log.Write(ex);
            Ui.Sounds.Play(UiSound.Warning);
            Error = "تعذر إتمام الحجز. " + ex.Message;
        }
        finally { IsSaving = false; }
    }

    private void CopyCode()
    {
        if (Confirmation is not { } confirmation) return;
        // A new message replaces the previous one and starts its own countdown.
        _copyFeedback?.Cancel();
        var feedback = _copyFeedback = new CancellationTokenSource();
        var failed = false;
        try { System.Windows.Clipboard.SetText(confirmation.Code); }
        catch (Exception ex) { failed = true; Ui.Log.Write(ex); }
        CopyFailed = failed;
        CopyMessage = failed ? "تعذر النسخ إلى الحافظة. انسخ الكود يدويًا." : "تم نسخ كود الحجز بنجاح";
        _ = HideCopyMessageAsync(feedback);
    }

    private async Task HideCopyMessageAsync(CancellationTokenSource feedback)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(3), feedback.Token); }
        catch (OperationCanceledException) { return; }
        CopyMessage = "";
    }
}

/// <summary>Booking actions offered on several screens, so each behaves the same everywhere.</summary>
public sealed class BookingWorkflow
{
    private readonly Ui _ui;
    private readonly BookingService _bookings;
    private readonly CustomerService _customers;
    private readonly InventoryService _inventory;
    private readonly SettingsService _settings;
    private readonly ReadyMadeOutfitService _outfits;
    private readonly IImageStore _images;
    private readonly IClock _clock;

    public BookingWorkflow(Ui ui, BookingService bookings, CustomerService customers, InventoryService inventory,
        SettingsService settings, ReadyMadeOutfitService outfits, IImageStore images, IClock clock)
    {
        _ui = ui; _bookings = bookings; _customers = customers; _inventory = inventory;
        _settings = settings; _outfits = outfits; _images = images; _clock = clock;
    }

    public DateOnly Today => _clock.Today;
    public BookingRow Row(Booking b) => new(b, Today, _images);
    public Func<BookingCreationPageViewModel, Task>? OpenBookingPage { get; set; }

    public async Task NewAsync(int? customerId = null, int? productId = null)
    {
        var editor = new BookingEditorViewModel(_ui, _bookings, _customers, _inventory, _settings, _outfits, _images, _clock);
        await editor.InitializeAsync(null, customerId, productId);
        if (OpenBookingPage is null) throw new InvalidOperationException("The main booking page navigator is not available.");
        await OpenBookingPage(new BookingCreationPageViewModel(_ui, editor));
    }

    public async Task EditAsync(int bookingId)
    {
        var editor = new BookingEditorViewModel(_ui, _bookings, _customers, _inventory, _settings, _outfits, _images, _clock);
        await editor.InitializeAsync(await _bookings.GetAsync(bookingId), null, null);
        if (await _ui.Dialogs.ShowAsync(editor)) _ui.Succeeded("تم حفظ تعديلات الحجز.");
    }

    public async Task DetailsAsync(int bookingId)
    {
        var details = new BookingDetailsViewModel(_ui, this, _bookings, _images, _clock);
        await details.LoadAsync(bookingId);
        await _ui.Dialogs.ShowAsync(details);
    }

    /// <summary>Moves a booking one step along: prepare, ready, deliver, return.</summary>
    public async Task NextStepAsync(int bookingId)
    {
        var b = await _bookings.GetAsync(bookingId);
        switch (b.Status)
        {
            case BookingStatus.Reserved:
                await _bookings.StartPreparingAsync(b.Id);
                _ui.Succeeded($"{b.Number} أصبح تحت التجهيز.");
                break;
            case BookingStatus.Preparing:
                var pending = b.Items.Where(i => i.Product is { Care: not CareState.None })
                    .Select(i => $"• {i.Product!.Name} ({i.Product.Code}): {Ar.Care(i.Product.Care)}").ToList();
                if (pending.Count > 0 && !await _ui.Dialogs.ConfirmAsync("تأكيد التجهيز",
                        "هل انتهى العمل على القطع التالية؟\n" + string.Join("\n", pending), "نعم، جاهزة"))
                    return;
                await _bookings.MarkReadyAsync(b.Id);
                _ui.Succeeded($"{b.Number} جاهز للاستلام.");
                break;
            case BookingStatus.Ready:
                if (await _ui.Dialogs.ShowAsync(new DeliveryViewModel(_ui, _bookings, b, Today)))
                    _ui.Succeeded($"تم تسليم {b.Number}.");
                break;
            case BookingStatus.Delivered:
                if (await _ui.Dialogs.ShowAsync(new ReturnViewModel(_ui, _bookings, b, Today)))
                    _ui.Succeeded($"تم استرجاع {b.Number}.");
                break;
        }
    }

    public async Task PaymentAsync(int bookingId, PaymentKind kind)
    {
        var b = await _bookings.GetAsync(bookingId);
        if (await _ui.Dialogs.ShowAsync(new PaymentViewModel(_ui, _bookings, b, kind)))
            _ui.Succeeded(kind == PaymentKind.Refund ? "تم تسجيل رد المبلغ." : "تم تسجيل الدفعة.");
    }

    public async Task CancelAsync(int bookingId)
    {
        var b = await _bookings.GetAsync(bookingId);
        if (await _ui.Dialogs.ShowAsync(new CancelBookingViewModel(_ui, _bookings, b)))
            _ui.Succeeded($"تم إلغاء {b.Number}.");
    }
}
