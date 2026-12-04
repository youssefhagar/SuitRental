using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SuitRental.Application;

namespace SuitRental.Desktop.ViewModels;

/// <summary>Branding shown in the shell and updated from the settings page.</summary>
public sealed class ShellInfo : ObservableObject
{
    private string _shopName = "محل البدل";
    public string ShopName { get => _shopName; set => SetProperty(ref _shopName, value); }
}

public sealed class NavItem : ObservableObject
{
    private bool _isActive;
    public NavItem(Section section, string title, string icon, PageViewModel page)
    {
        Section = section; Title = title; IconKey = icon; Page = page;
    }
    public Section Section { get; }
    public string Title { get; }
    public string IconKey { get; }
    public PageViewModel Page { get; }
    public bool IsActive { get => _isActive; set => SetProperty(ref _isActive, value); }
}

public sealed class ShellViewModel : ObservableObject, IDisposable
{
    private readonly BookingWorkflow _workflow;
    private readonly Ui _ui;
    private readonly INavigator _navigator;
    private readonly Action<Section, int?> _navigationHandler;
    private PageViewModel _current;
    private BookingReviewPageViewModel? _review;

    public ShellViewModel(Ui ui, ShellInfo info, INavigator navigator, BookingWorkflow workflow,
        DashboardViewModel home, BookingsViewModel bookings, CustomersViewModel customers, InventoryViewModel inventory,
        PreparationViewModel preparation, SalesViewModel sales, ReportsViewModel reports, AnalyticsViewModel analytics, SettingsViewModel settings, EmployeesViewModel employees, ReadyMadeOutfitsViewModel outfits, DamagedItemsViewModel damagedItems, StocktakeViewModel stocktake)
    {
        _ui = ui; _workflow = workflow; Info = info; _navigator = navigator;
        _workflow.OpenBookingPage = ShowBookingPageAsync;
        Items = new ObservableCollection<NavItem>
        {
            new(Section.Home, "الرئيسية", "Icon.House", home),
            new(Section.Bookings, "الحجوزات", "Icon.CalendarDays", bookings),
            new(Section.Customers, "العملاء والمقاسات", "Icon.Ruler", customers),
            new(Section.Inventory, "المخزون", "Icon.Shirt", inventory),
            new(Section.Outfits, "الأطقم الجاهزة", "Icon.Shirt", outfits),
            new(Section.DamagedItems, "الهوالك", "Icon.TriangleAlert", damagedItems),
            new(Section.Stocktake, "جرد المحل", "Icon.ClipboardCheck", stocktake),
            new(Section.Preparation, "تجهيز وتسليم البدل", "Icon.PackageCheck", preparation),
            new(Section.Sales, "المبيعات", "Icon.ShoppingBag", sales),
            new(Section.Reports, "التقارير", "Icon.ChartColumn", reports),
            new(Section.Analytics, "تحليلات المحل", "Icon.ChartPie", analytics),
            new(Section.Settings, "الإعدادات", "Icon.Settings", settings)
        };
        if (Authorization.Allows("ManageEmployees")) Items.Add(new NavItem(Section.Employees, "الموظفون والصلاحيات", "Icon.Users", employees));
        foreach (var hidden in Items.Where(i => !CanOpen(i.Section)).ToArray()) Items.Remove(hidden);
        _current = home;
        NavigateCommand = new AsyncRelayCommand<object>(o => o is NavItem item ? OpenAsync(item, null) : Task.CompletedTask);
        NewBookingCommand = new AsyncRelayCommand(async () =>
        {
            if (Review is { } review)
            {
                review.BackToEditCommand.Execute(null);
                return;
            }
            if (Current is BookingCreationPageViewModel creation)
            {
                creation.BackCommand.Execute(null);
                return;
            }
            await _ui.RunAsync(() => _workflow.NewAsync());
        }, () => Review is { } openReview
            ? openReview.BackToEditCommand.CanExecute(null)
            : Current is BookingCreationPageViewModel creation
                ? creation.BackCommand.CanExecute(null)
                : Authorization.Allows("CreateBooking"));
        LogoutCommand = new AsyncRelayCommand(async () =>
        {
            var confirmed = await _ui.Dialogs.ShowAsync(new LogoutConfirmationViewModel(_ui));
            if (confirmed && LogoutRequested is not null) await LogoutRequested.Invoke();
        });
        _navigationHandler = (section, id) =>
        {
            var item = Items.FirstOrDefault(i => i.Section == section);
            if (item is not null) _ = OpenAsync(item, id);
        };
        navigator.Requested += _navigationHandler;
    }

    public ShellInfo Info { get; }
    public ObservableCollection<NavItem> Items { get; }
    public PageViewModel Current
    {
        get => _current;
        private set
        {
            if (!SetProperty(ref _current, value)) return;
            // The review belongs to the booking page and cannot stay open over another page.
            Review = null;
            OnPropertyChanged(nameof(BookingHeaderActionText));
            OnPropertyChanged(nameof(BookingHeaderIconKey));
            NewBookingCommand.NotifyCanExecuteChanged();
        }
    }
    /// <summary>The booking review while it is open, shown as a modal over the booking page.</summary>
    public BookingReviewPageViewModel? Review
    {
        get => _review;
        private set
        {
            if (!SetProperty(ref _review, value)) return;
            OnPropertyChanged(nameof(BookingHeaderActionText));
            OnPropertyChanged(nameof(BookingHeaderIconKey));
            NewBookingCommand.NotifyCanExecuteChanged();
        }
    }
    public string BookingHeaderActionText => Review is not null
        ? "العودة للتعديل" : Current is BookingCreationPageViewModel ? "العودة إلى الحجوزات" : "إنشاء حجز";
    public string BookingHeaderIconKey => Review is not null || Current is BookingCreationPageViewModel
        ? "Icon.ChevronRight" : "Icon.Plus";
    public IAsyncRelayCommand<object> NavigateCommand { get; }
    public IAsyncRelayCommand NewBookingCommand { get; }
    public IAsyncRelayCommand LogoutCommand { get; }
    public Func<Task>? LogoutRequested { get; set; }
    public void Dispose()
    {
        _navigator.Requested -= _navigationHandler;
        _workflow.OpenBookingPage = null;
    }

    public Task StartAsync() => OpenAsync(Items[0], null);

    private Task ShowBookingPageAsync(BookingCreationPageViewModel page)
    {
        foreach (var item in Items) item.IsActive = item.Section == Section.Bookings;
        page.Finished += saved => _ = ReturnFromBookingAsync(saved);
        // The review opens over the booking page, which stays in place underneath it.
        page.ReviewRequested += review =>
        {
            review.BackRequested += () => Review = null;
            review.CloseRequested += () => Review = null;
            Review = review;
        };
        Current = page;
        return Task.CompletedTask;
    }

    private async Task ReturnFromBookingAsync(bool saved)
    {
        var bookings = Items.FirstOrDefault(i => i.Section == Section.Bookings);
        if (bookings is not null) await OpenAsync(bookings, null);
    }

    private Task OpenAsync(NavItem item, int? selectId)
    {
        if (!CanOpen(item.Section))
        {
            _ui.Notify.Show(ToastKind.Warning, "ليس لديك صلاحية لعرض هذه الصفحة.");
            return Task.CompletedTask;
        }
        foreach (var other in Items) other.IsActive = other == item;
        Current = item.Page;
        if (selectId is int id) item.Page.Select(id);
        return item.Page.LoadAsync();
    }

    private static bool CanOpen(Section section) => section switch
    {
        Section.Home => Authorization.Allows("ViewDashboard"),
        Section.Bookings or Section.Preparation => Authorization.Allows("ViewBookings"),
        Section.Customers => Authorization.Allows("ViewCustomers"),
        Section.Inventory => Authorization.Allows("ViewInventory"),
        Section.Outfits => Authorization.Allows("ViewOutfits"),
        Section.DamagedItems => Authorization.Allows("ViewInventory"),
        Section.Stocktake => Authorization.Allows("ViewStocktake"),
        Section.Sales => Authorization.Allows("ViewSalesHistory"),
        Section.Reports => Authorization.Allows("ViewReports"),
        Section.Analytics => Authorization.Allows("ViewAnalytics"),
        Section.Settings => Authorization.Allows("ManageSettings"),
        Section.Employees => Authorization.Allows("ManageEmployees"),
        _ => false
    };
}
