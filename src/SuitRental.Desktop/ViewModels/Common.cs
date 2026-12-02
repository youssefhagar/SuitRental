using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.ViewModels;

// ---- Services the view models need from the Windows layer ----

public enum ToastKind { Success, Warning, Error, Info }

public sealed record BookingCreatedNotification(string CustomerName, string CustomerPhone, string Paid, string Remaining);

public interface INotifier
{
    void Show(ToastKind kind, string message);
    void BookingCreated(BookingCreatedNotification notification) =>
        Show(ToastKind.Success, $"تم إنشاء الحجز بنجاح · {notification.CustomerName} · {notification.CustomerPhone} · المدفوع {notification.Paid} · المتبقي {notification.Remaining}");
}

public interface IDialogService
{
    Task<bool> ShowAsync(DialogViewModel dialog);
    Task<bool> ShowOutfitComponentPickerAsync(OutfitComponentPickerViewModel picker);
    Task<Product?> ShowDamagedProductPickerAsync(IEnumerable<Product> products, int? selectedProductId);
    Task<bool> ConfirmAsync(string title, string message, string confirmText, bool destructive = false);
    string? PickImage();
    bool CanDecodeImage(string path);
    string? PickSaveFile(string suggestedName, string filter);
    void OpenFolder(string path);
}

public interface IUiSounds
{
    void Play(UiSound sound);
    void Configure(bool enabled, int volume);
}

public interface IReportPrinter
{
    /// <returns>False when the user cancels the print dialog.</returns>
    bool Print(ReportDocument report, string shopName);
}

public interface IErrorLog
{
    void Write(Exception exception);
}

public enum Section { Home, Bookings, Customers, Inventory, Outfits, DamagedItems, Stocktake, Preparation, Sales, Reports, Analytics, Settings, Employees }

public interface INavigator
{
    event Action<Section, int?>? Requested;
    void GoTo(Section section, int? selectId = null);
}

public sealed class Navigator : INavigator
{
    public event Action<Section, int?>? Requested;
    public void GoTo(Section section, int? selectId = null) => Requested?.Invoke(section, selectId);
}

/// <summary>One consistent way to run an action and report how it went.</summary>
public sealed class Ui
{
    public Ui(INotifier notify, IDialogService dialogs, IUiSounds sounds, IErrorLog log)
    {
        Notify = notify; Dialogs = dialogs; Sounds = sounds; Log = log;
    }

    public INotifier Notify { get; }
    public IDialogService Dialogs { get; }
    public IUiSounds Sounds { get; }
    public IErrorLog Log { get; }

    public async Task<bool> RunAsync(Func<Task> action, string? success = null)
    {
        try
        {
            await action();
            if (success is not null) Succeeded(success);
            return true;
        }
        catch (RuleException ex)
        {
            Sounds.Play(UiSound.Warning);
            Notify.Show(ToastKind.Warning, ex.Message);
        }
        catch (Exception ex)
        {
            Log.Write(ex);
            Sounds.Play(UiSound.Warning);
            Notify.Show(ToastKind.Error, "حدث خطأ غير متوقع. لم يتم تنفيذ العملية، وتم تسجيل التفاصيل للمراجعة.");
        }
        return false;
    }

    public void Succeeded(string message)
    {
        Sounds.Play(UiSound.Success);
        Notify.Show(ToastKind.Success, message);
    }
}

// ---- Base classes ----

public abstract class PageViewModel : ObservableObject
{
    private bool _isBusy;
    private int _loads;

    protected PageViewModel(Ui ui)
    {
        Ui = ui;
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
    }

    protected Ui Ui { get; }
    public abstract string Title { get; }
    public abstract string Subtitle { get; }
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }
    public IAsyncRelayCommand RefreshCommand { get; }

    public async Task LoadAsync()
    {
        _loads++;
        IsBusy = true;
        try { await Ui.RunAsync(FetchAsync); }
        finally { IsBusy = --_loads > 0; }
    }

    protected abstract Task FetchAsync();

    /// <summary>Called when navigation asks the page to focus one record.</summary>
    public virtual void Select(int id) { }

    /// <summary>A command that does some work and then reloads the page.</summary>
    // The parameter is typed as object because WPF can pass a placeholder while a list row is being
    // removed, and a strongly typed toolkit command would throw on it.
    protected IAsyncRelayCommand<object> Action<T>(Func<T, Task> work) => new AsyncRelayCommand<object>(async parameter =>
    {
        if (parameter is not T item) return;
        await Ui.RunAsync(() => work(item));
        await LoadAsync();
    });

    protected IAsyncRelayCommand<object> Action<T>(Func<T, Task> work, Func<T, bool> allowed) => new AsyncRelayCommand<object>(async parameter =>
    {
        if (parameter is not T item) return;
        await Ui.RunAsync(() => work(item));
        await LoadAsync();
    }, parameter => parameter is T item && allowed(item));

    protected IAsyncRelayCommand Action(Func<Task> work) => new AsyncRelayCommand(async () =>
    {
        await Ui.RunAsync(work);
        await LoadAsync();
    });

    protected IAsyncRelayCommand Action(Func<Task> work, Func<bool> allowed) => new AsyncRelayCommand(async () =>
    {
        await Ui.RunAsync(work);
        await LoadAsync();
    }, allowed);
}

public abstract class DialogViewModel : ObservableObject
{
    private string _error = "";
    private bool _isBusy;

    protected DialogViewModel(Ui ui)
    {
        Ui = ui;
        ConfirmCommand = new AsyncRelayCommand(ConfirmAsync);
        CancelCommand = new RelayCommand(() => { if (!IsBusy) Close(false); });
    }

    protected Ui Ui { get; }
    public abstract string Title { get; }
    public virtual string Subtitle => "";
    public virtual string ConfirmText => "حفظ";
    public virtual string CancelText => "إلغاء";
    public virtual bool ShowConfirm => true;
    public virtual bool IsDestructive => false;
    public virtual double Width => 560;
    public virtual bool CanResize => false;
    public virtual double PreferredHeight => 700;
    /// <summary>Large forms need an explicit click, so Enter in a search box cannot save them.</summary>
    public bool EnterConfirms => Width < 700 && !IsDestructive;

    public string Error
    {
        get => _error;
        protected set { SetProperty(ref _error, value); OnPropertyChanged(nameof(HasError)); }
    }
    public bool HasError => Error.Length > 0;
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }

    public IAsyncRelayCommand ConfirmCommand { get; }
    public IRelayCommand CancelCommand { get; }
    public event Action<bool>? CloseRequested;
    protected void Close(bool result) => CloseRequested?.Invoke(result);

    /// <summary>Do the work. Throw <see cref="RuleException"/> to keep the dialog open with a message.</summary>
    protected virtual Task SubmitAsync() => Task.CompletedTask;

    private async Task ConfirmAsync()
    {
        Error = "";
        IsBusy = true;
        try
        {
            await SubmitAsync();
            Close(true);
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
            Error = "تعذر إتمام العملية: " + ex.Message;
        }
        finally { IsBusy = false; }
    }
}

public sealed class ConfirmViewModel : DialogViewModel
{
    private readonly string _title, _confirm;
    private readonly bool _destructive;

    public ConfirmViewModel(Ui ui, string title, string message, string confirm, bool destructive) : base(ui)
    {
        _title = title; Message = message; _confirm = confirm; _destructive = destructive;
    }

    public string Message { get; }
    public override string Title => _title;
    public override string ConfirmText => _confirm;
    public override string CancelText => "تراجع";
    public override bool IsDestructive => _destructive;
    public override double Width => 440;
}

/// <summary>Confirmation shown before ending the current authenticated session.</summary>
public sealed class LogoutConfirmationViewModel(Ui ui) : DialogViewModel(ui)
{
    public override string Title => "تسجيل خروج";
    public override string Subtitle => "تأكيد تسجيل الخروج";
    public override string ConfirmText => "تسجيل الخروج";
    public override string CancelText => "إلغاء";
    public override bool IsDestructive => true;
    public override double Width => 440;
    public string Message => "هل أنت متأكد أنك تريد تسجيل الخروج؟";
}

// ---- Small display types shared by screens ----

public sealed record Option<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public static class Options
{
    public static Option<T>[] Of<T>(Func<T, string> label) where T : struct, Enum =>
        Enum.GetValues<T>().Select(v => new Option<T>(v, label(v))).ToArray();

    public static Option<PaymentMethod>[] Methods { get; } = Of<PaymentMethod>(Ar.Method);
    public static Option<CareState>[] CareStates { get; } = Of<CareState>(Ar.Care);
}

/// <summary>Meaning of a colour; the theme decides the actual colour.</summary>
public enum Tone { Neutral, Info, Warning, Danger, Success, Brand }

public static class Tones
{
    public static Tone Of(ProductStatus s) => s switch
    {
        ProductStatus.Available => Tone.Success,
        ProductStatus.Reserved or ProductStatus.Ready => Tone.Info,
        ProductStatus.Preparing or ProductStatus.Cleaning or ProductStatus.Maintenance or ProductStatus.Alteration => Tone.Warning,
        ProductStatus.Late => Tone.Danger,
        ProductStatus.Rented => Tone.Brand,
        _ => Tone.Neutral
    };

    public static Tone Of(Booking b, DateOnly today) => b.IsLate(today) ? Tone.Danger : b.Status switch
    {
        BookingStatus.Reserved => Tone.Info,
        BookingStatus.Preparing => Tone.Warning,
        BookingStatus.Ready => Tone.Success,
        BookingStatus.Delivered => Tone.Brand,
        _ => Tone.Neutral
    };
}

public sealed class BookingRow
{
    public BookingRow(Booking b, DateOnly today, IImageStore images)
    {
        Booking = b;
        StatusText = Ar.Status(b, today);
        Tone = Tones.Of(b, today);
        PickupRelative = Ar.Date(b.PickupDate);
        ReturnRelative = Ar.Date(b.ReturnDate);
        IsLate = b.IsLate(today);
        ImagePath = images.Resolve(b.Items.FirstOrDefault()?.Product?.ImageFile);
        NextActionText = b.Status switch
        {
            BookingStatus.Reserved => "بدء التجهيز",
            BookingStatus.Preparing => "جاهزة للاستلام",
            BookingStatus.Ready => "تسليم",
            BookingStatus.Delivered => "استرجاع",
            _ => ""
        };
        CanRunNextAction = b.Status switch
        {
            BookingStatus.Reserved or BookingStatus.Preparing => Authorization.Allows("ManageDelivery"),
            BookingStatus.Ready => Authorization.Allows("ConfirmDelivery"),
            BookingStatus.Delivered => Authorization.Allows("ConfirmReturn"),
            _ => false
        };
    }

    public Booking Booking { get; }
    public int Id => Booking.Id;
    public string Number => Booking.Number;
    public string Customer => Booking.Customer?.FullName ?? "";
    public string Phone => Booking.Customer?.Phone ?? "";
    public string Suits => string.Join("، ", Booking.Items.Select(i => $"{i.Product?.Name} · {i.Product?.Size}"));
    public string Codes => string.Join("  ", Booking.Items.Select(i => i.Product?.Code));
    public string Pickup => Ar.Date(Booking.PickupDate);
    public string Return => Ar.Date(Booking.ReturnDate);
    public string Period => $"{Pickup} ← {Return}";
    public DateOnly PickupDate => Booking.PickupDate;
    public string PickupRelative { get; }
    public string ReturnRelative { get; }
    public string Total => Ar.Money(Booking.Total);
    public decimal TotalValue => Booking.Total;
    public string Remaining => Booking.Remaining > 0 ? Ar.Money(Booking.Remaining) : "—";
    public decimal RemainingValue => Booking.Remaining;
    public bool HasBalance => Booking.Remaining > 0;
    public string StatusText { get; }
    public Tone Tone { get; }
    public bool IsLate { get; }
    public string? ImagePath { get; }
    public string NextActionText { get; }
    public bool HasNextAction => NextActionText.Length > 0;
    public bool CanRunNextAction { get; }
}

public static class Commands
{
    /// <summary>A list-row command that ignores any parameter of the wrong type.</summary>
    public static IRelayCommand<object> For<T>(Action<T> work) =>
        new RelayCommand<object>(parameter => { if (parameter is T item) work(item); });
}

public static class ListExtensions
{
    public static void Reset<T>(this System.Collections.ObjectModel.ObservableCollection<T> list, IEnumerable<T> items)
    {
        var snapshot = items.ToList();
        list.Clear();
        foreach (var item in snapshot) list.Add(item);
    }
}
