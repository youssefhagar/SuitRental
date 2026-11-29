using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.ViewModels;

public sealed record SuitTile(int Id, string Code, string Size, string Tooltip, Tone Tone);
public sealed record RackRow(string Category, string Summary, List<SuitTile> Tiles);
public sealed record LegendItem(string Label, int Count, Tone Tone);
public sealed record DebtorRow(int CustomerId, string Name, string Phone, string Amount);
public sealed record ActivityRow(string Text, string When);

public sealed class DashboardViewModel : PageViewModel
{
    private readonly DashboardService _service;
    private readonly BookingWorkflow _workflow;
    private string _today = "", _available = "0", _deliveries = "0", _returns = "0", _outstanding = "0", _collected = "";

    public DashboardViewModel(Ui ui, DashboardService service, BookingWorkflow workflow, INavigator navigator) : base(ui)
    {
        _service = service; _workflow = workflow;
        NewBookingCommand = Action(() => _workflow.NewAsync(), () => Authorization.Allows("CreateBooking"));
        OpenCommand = Action<BookingRow>(r => _workflow.DetailsAsync(r.Id));
        NextCommand = Action<BookingRow>(r => _workflow.NextStepAsync(r.Id), r => r.CanRunNextAction);
        OpenSuitCommand = Commands.For<SuitTile>(t => navigator.GoTo(Section.Inventory, t.Id));
        OpenCustomerCommand = Commands.For<DebtorRow>(d => navigator.GoTo(Section.Customers, d.CustomerId));
        AddCustomerCommand = new RelayCommand(() => navigator.GoTo(Section.Customers, 0), () => Authorization.Allows("AddCustomer"));
        AddProductCommand = new RelayCommand(() => navigator.GoTo(Section.Inventory, 0), () => Authorization.Allows("AddClothing"));
        NewSaleCommand = new RelayCommand(() => navigator.GoTo(Section.Sales, 0), () => Authorization.Allows("CreateSalesInvoice"));
        ReportsCommand = new RelayCommand(() => navigator.GoTo(Section.Reports), () => Authorization.Allows("ViewReports"));
    }

    public override string Title => "الرئيسية";
    public override string Subtitle => TodayText;

    public string TodayText { get => _today; private set { SetProperty(ref _today, value); OnPropertyChanged(nameof(Subtitle)); } }
    public string AvailableCount { get => _available; private set => SetProperty(ref _available, value); }
    public string DeliveryCount { get => _deliveries; private set => SetProperty(ref _deliveries, value); }
    public string ReturnCount { get => _returns; private set => SetProperty(ref _returns, value); }
    public string Outstanding { get => _outstanding; private set => SetProperty(ref _outstanding, value); }
    public string CollectedToday { get => _collected; private set => SetProperty(ref _collected, value); }

    public ObservableCollection<BookingRow> Deliveries { get; } = new();
    public ObservableCollection<BookingRow> Returns { get; } = new();
    public ObservableCollection<BookingRow> Late { get; } = new();
    public ObservableCollection<BookingRow> Upcoming { get; } = new();
    public ObservableCollection<RackRow> Rack { get; } = new();
    public ObservableCollection<LegendItem> Legend { get; } = new();
    public ObservableCollection<DebtorRow> Debtors { get; } = new();
    public ObservableCollection<ActivityRow> Activity { get; } = new();

    public bool NoDeliveries => Deliveries.Count == 0;
    public bool NoReturns => Returns.Count == 0;
    public bool HasLate => Late.Count > 0;
    public bool NoUpcoming => Upcoming.Count == 0;
    public bool NoSuits => Rack.Count == 0;
    public bool NoDebtors => Debtors.Count == 0;
    public bool NoActivity => Activity.Count == 0;

    public IAsyncRelayCommand NewBookingCommand { get; }
    public IAsyncRelayCommand<object> OpenCommand { get; }
    public IAsyncRelayCommand<object> NextCommand { get; }
    public IRelayCommand<object> OpenSuitCommand { get; }
    public IRelayCommand<object> OpenCustomerCommand { get; }
    public IRelayCommand AddCustomerCommand { get; }
    public IRelayCommand AddProductCommand { get; }
    public IRelayCommand NewSaleCommand { get; }
    public IRelayCommand ReportsCommand { get; }

    protected override async Task FetchAsync()
    {
        var d = await _service.LoadAsync();
        TodayText = Ar.LongDate(d.Today);
        Deliveries.Reset(d.DeliveriesToday.Select(_workflow.Row));
        Returns.Reset(d.ReturnsToday.Select(_workflow.Row));
        Late.Reset(d.Late.Select(_workflow.Row));
        Upcoming.Reset(d.Upcoming.Take(8).Select(_workflow.Row));
        Debtors.Reset(d.Debtors.Take(6).Select(x => new DebtorRow(x.Customer.Id, x.Customer.FullName, x.Customer.Phone, Ar.Money(x.Amount))));
        Activity.Reset(d.Activity.Select(a => new ActivityRow(a.Text, Ar.DateTimeText(a.At))));

        Rack.Reset(d.Suits.GroupBy(r => r.Product.Category).Select(g => new RackRow(g.Key,
            $"{g.Count(r => r.Status == ProductStatus.Available)} متاحة من {g.Count()}",
            g.Select(r => new SuitTile(r.Product.Id, r.Product.Code, r.Product.Size,
                $"{r.Product.Name} — {Ar.Status(r.Status)}" +
                (r.Status != ProductStatus.Available && r.Booking is { } b ? $"\n{b.Customer?.FullName} · {Ar.Date(b.PickupDate)} ← {Ar.Date(b.ReturnDate)}" : ""),
                Tones.Of(r.Status))).ToList())));

        int Count(params ProductStatus[] s) => d.Suits.Count(r => s.Contains(r.Status));
        Legend.Reset(new[]
        {
            new LegendItem("متاحة", Count(ProductStatus.Available), Tone.Success),
            new LegendItem("محجوزة / جاهزة", Count(ProductStatus.Reserved, ProductStatus.Ready), Tone.Info),
            new LegendItem("خارج المحل", Count(ProductStatus.Rented), Tone.Brand),
            new LegendItem("تجهيز وعناية", Count(ProductStatus.Preparing, ProductStatus.Cleaning, ProductStatus.Maintenance, ProductStatus.Alteration), Tone.Warning),
            new LegendItem("متأخرة", Count(ProductStatus.Late), Tone.Danger)
        });

        AvailableCount = $"{Count(ProductStatus.Available)} / {d.Suits.Count}";
        DeliveryCount = Deliveries.Count.ToString();
        ReturnCount = Returns.Count.ToString();
        Outstanding = Ar.Money(d.Outstanding);
        CollectedToday = $"المحصل اليوم: {Ar.Money(d.CollectedToday)}";
        OnPropertyChanged(string.Empty);
    }
}
