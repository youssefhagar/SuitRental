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

public sealed class BookingReviewPageViewModel : PageViewModel
{
    private bool _isSaving;
    private string _error = "";

    public BookingReviewPageViewModel(Ui ui, BookingEditorViewModel editor) : base(ui)
    {
        Editor = editor;
        BackToEditCommand = new RelayCommand(() => BackRequested?.Invoke(), () => !IsSaving);
        CompleteBookingCommand = new AsyncRelayCommand(CompleteBookingAsync, () => !IsSaving);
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

    public IRelayCommand BackToEditCommand { get; }
    public IAsyncRelayCommand CompleteBookingCommand { get; }
    public event Action? BackRequested;
    public event Action? Completed;

    public override string Title => "مراجعة الحجز";
    public override string Subtitle => "راجع بيانات العميل والقطع والمبالغ قبل إتمام الحجز.";
    protected override Task FetchAsync() => Task.CompletedTask;

    private async Task CompleteBookingAsync()
    {
        if (IsSaving) return;
        IsSaving = true;
        Error = "";
        try
        {
            var notification = new BookingCreatedNotification(Editor.DraftCustomerName, Editor.DraftCustomerPhone, Editor.Paid, Editor.Remaining);
            var id = await Editor.SaveReviewedBookingAsync();
            if (id <= 0) throw new InvalidOperationException("BookingService did not return a persisted booking id.");

            // BookingService returns only after its data-store write and commit have succeeded.
            Ui.Sounds.Play(UiSound.Success);
            Ui.Notify.BookingCreated(notification);
            try { await Editor.ResetForNewBookingAsync(); }
            catch (Exception ex)
            {
                Ui.Log.Write(ex);
                Editor.ShowReviewValidationError("تم حفظ الحجز، لكن تعذر تحديث بيانات الاختيار. حدّث الصفحة قبل إنشاء حجز جديد.");
            }
            Completed?.Invoke();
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
