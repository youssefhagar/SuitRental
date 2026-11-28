using System.Collections.ObjectModel;
using System.Threading;
using CommunityToolkit.Mvvm.Input;
using SuitRental.Application;

namespace SuitRental.Desktop.ViewModels;

public sealed class AnalyticsViewModel : PageViewModel
{
    private readonly AnalyticsService _service;
    private readonly IClock _clock;
    private DateTime? _from, _to;
    private AnalyticsSnapshot? _data;
    private string _error = "";
    private long _request;

    public AnalyticsViewModel(Ui ui, AnalyticsService service, IClock clock) : base(ui)
    {
        _service = service; _clock = clock;
        var today = clock.Today;
        _from = today.AddDays(-29).ToDateTime(TimeOnly.MinValue); _to = today.ToDateTime(TimeOnly.MinValue);
        Last7Command = new AsyncRelayCommand(() => PresetAsync(7));
        Last30Command = new AsyncRelayCommand(() => PresetAsync(30));
        ThisMonthCommand = new AsyncRelayCommand(ThisMonthAsync);
        ThisYearCommand = new AsyncRelayCommand(ThisYearAsync);
        ApplyCommand = new AsyncRelayCommand(LoadDataAsync);
    }

    public override string Title => "تحليلات المحل";
    public override string Subtitle => "صورة سريعة لحركة المحل وفلوسه";
    public DateTime? From { get => _from; set => SetProperty(ref _from, value); }
    public DateTime? To { get => _to; set => SetProperty(ref _to, value); }
    public AnalyticsSnapshot? Data { get => _data; private set { if (SetProperty(ref _data, value)) OnPropertyChanged(nameof(HasData)); } }
    public bool HasData => Data is not null;
    public string Error { get => _error; private set => SetProperty(ref _error, value); }
    public ObservableCollection<AnalyticsPoint> Collection => new(Data is null ? Enumerable.Empty<AnalyticsPoint>() : Data.Collection);
    public ObservableCollection<AnalyticsStatus> Statuses => new(Data is null ? Enumerable.Empty<AnalyticsStatus>() : Data.Statuses);
    public ObservableCollection<AnalyticsSuit> TopSuits => new(Data is null ? Enumerable.Empty<AnalyticsSuit>() : Data.TopSuits);
    public ObservableCollection<AnalyticsCategory> Categories => new(Data is null ? Enumerable.Empty<AnalyticsCategory>() : Data.Categories);
    public string CollectionTotal => Ar.Money(Data?.Collected ?? 0);
    public string BestPeriod => Data?.Collection.OrderByDescending(x => x.Value).FirstOrDefault() is { } p ? $"الأعلى: {p.Label} · {Ar.Money(p.Value)}" : "لا توجد حركة خلال الفترة";
    public string BestSuit => Data?.TopSuits.FirstOrDefault() is { } s ? $"الأكثر طلبًا: {s.Name} · {s.Count} حجز" : "لا توجد حجوزات خلال الفترة";

    public IAsyncRelayCommand Last7Command { get; }
    public IAsyncRelayCommand Last30Command { get; }
    public IAsyncRelayCommand ThisMonthCommand { get; }
    public IAsyncRelayCommand ThisYearCommand { get; }
    public IAsyncRelayCommand ApplyCommand { get; }

    protected override Task FetchAsync() => LoadDataAsync();

    private async Task PresetAsync(int days)
    {
        var end = _clock.Today;
        From = end.AddDays(1 - days).ToDateTime(TimeOnly.MinValue); To = end.ToDateTime(TimeOnly.MinValue);
        await LoadDataAsync();
    }
    private async Task ThisMonthAsync()
    {
        var d = _clock.Today; From = new DateOnly(d.Year, d.Month, 1).ToDateTime(TimeOnly.MinValue); To = d.ToDateTime(TimeOnly.MinValue);
        await LoadDataAsync();
    }
    private async Task ThisYearAsync()
    {
        var d = _clock.Today; From = new DateOnly(d.Year, 1, 1).ToDateTime(TimeOnly.MinValue); To = d.ToDateTime(TimeOnly.MinValue);
        await LoadDataAsync();
    }
    private async Task LoadDataAsync()
    {
        var request = Interlocked.Increment(ref _request);
        if (From is null || To is null) { Error = "اختر تاريخ البداية والنهاية."; return; }
        var from = DateOnly.FromDateTime(From.Value); var to = DateOnly.FromDateTime(To.Value);
        if (to < from) { Error = "تاريخ النهاية يجب أن يكون في نفس تاريخ البداية أو بعده."; return; }
        Error = "";
        try
        {
            var data = await _service.LoadAsync(from, to);
            if (request != Volatile.Read(ref _request)) return;
            Data = data;
            OnPropertyChanged(nameof(Collection)); OnPropertyChanged(nameof(Statuses)); OnPropertyChanged(nameof(TopSuits));
            OnPropertyChanged(nameof(Categories)); OnPropertyChanged(nameof(CollectionTotal)); OnPropertyChanged(nameof(BestPeriod)); OnPropertyChanged(nameof(BestSuit));
        }
        catch (Exception ex) { if (request == Volatile.Read(ref _request)) { Ui.Log.Write(ex); Error = "تعذر تحميل التحليلات. حاول التحديث مرة أخرى."; } }
    }
}
