using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.ViewModels;

public enum StocktakeLineFilter { All, Uncounted, Shortage, Surplus, Matching }

public sealed class StocktakeLineRow
{
    public StocktakeLineRow(StocktakeLineData data)
    {
        Data = data;
        var item = data.Item;
        Product = item.ProductNameSnapshot;
        Code = item.ProductCodeSnapshot;
        Category = item.ProductCategorySnapshot;
        KindText = Ar.Kind(item.ProductKindSnapshot);
        SystemQuantity = item.SystemQuantity;
        OutQuantity = item.OutQuantity;
        Expected = item.ExpectedQuantity;
        Counted = item.CountedQuantity;
        Difference = item.Difference;
        Note = item.Note;
        CountedText = Counted?.ToString() ?? "—";
        StatusText = Difference is null ? "لم يُعدّ"
            : Difference == 0 ? "مطابق"
            : Difference < 0 ? $"نقص {Ar.Number(-Difference.Value)}"
            : $"زيادة {Ar.Number(Difference.Value)}";
        Tone = Difference is null ? Tone.Neutral
            : Difference == 0 ? Tone.Success
            : Difference < 0 ? Tone.Danger : Tone.Info;
        AvailabilityText = data.Booking is { } booking
            ? $"{booking.Number} · {booking.Customer?.FullName}"
            : Ar.Status(data.Status);
    }

    public StocktakeLineData Data { get; }
    public int ProductId => Data.Item.ProductId;
    public string Product { get; }
    public string Code { get; }
    public string Category { get; }
    public string KindText { get; }
    public int SystemQuantity { get; }
    public int OutQuantity { get; }
    public int Expected { get; }
    public int? Counted { get; }
    public int? Difference { get; }
    public string Note { get; }
    public string CountedText { get; }
    public string StatusText { get; }
    public Tone Tone { get; }
    public string AvailabilityText { get; }
    public bool IsCounted => Counted is not null;
    public bool IsUncounted => Counted is null;
}

public sealed class StocktakeHistoryRow
{
    public StocktakeHistoryRow(StocktakeHistoryData stocktake)
    {
        StocktakeId = stocktake.Id;
        Number = $"J-{stocktake.Id:00000}";
        Started = Ar.DateTimeText(stocktake.StartedAt);
        StartedBy = stocktake.StartedByName.Length > 0 ? stocktake.StartedByName : "—";
        StatusText = Ar.Status(stocktake.Status);
        Tone = stocktake.Status switch
        {
            StocktakeStatus.Completed => Tone.Success,
            StocktakeStatus.InProgress => Tone.Warning,
            _ => Tone.Neutral
        };
        LineCount = stocktake.LineCount;
        Finished = stocktake.CompletedAt is { } completed ? Ar.DateTimeText(completed)
            : stocktake.CancelledAt is { } cancelled ? Ar.DateTimeText(cancelled) : "—";
        Result = stocktake.Status == StocktakeStatus.Completed
            ? (stocktake.DifferenceCount == 0
                ? "مطابق تمامًا"
                : $"نقص {Ar.Number(stocktake.ShortageCount)} · زيادة {Ar.Number(stocktake.SurplusCount)}")
            : stocktake.CancelReason.Length > 0 ? stocktake.CancelReason : "—";
        Notes = stocktake.Notes;
    }

    public int StocktakeId { get; }
    public string Number { get; }
    public string Started { get; }
    public string StartedBy { get; }
    public string StatusText { get; }
    public Tone Tone { get; }
    public int LineCount { get; }
    public string Finished { get; }
    public string Result { get; }
    public string Notes { get; }
}

public sealed class StocktakeViewModel : PageViewModel
{
    private readonly StocktakeService _service;
    private readonly SettingsService _settings;
    private readonly IReportPrinter _printer;
    private readonly IClock _clock;
    private readonly List<StocktakeLineRow> _allLines = new();
    private Stocktake? _running;
    private int? _selectedProductId;
    private StocktakeLineRow? _selectedLine;
    private StocktakeHistoryRow? _selectedHistory;
    private Option<StocktakeLineFilter> _filter;
    private string _search = "", _historySearch = "", _startNotes = "", _countedEntry = "", _noteEntry = "";
    private int _rentalProducts, _retailProducts, _completedCount, _addedSince;
    private int _totalCount, _countedCount, _shortageCount, _surplusCount, _uncountedCount;
    private string _lastCompletedText = "";
    private bool _hasLastCompleted;

    public StocktakeViewModel(Ui ui, StocktakeService service, SettingsService settings, IReportPrinter printer, IClock clock) : base(ui)
    {
        _service = service; _settings = settings; _printer = printer; _clock = clock;
        HistoryPagination.PageChanged += (_, _) => _ = LoadAsync();
        Filters = [new(StocktakeLineFilter.All, "الكل"), new(StocktakeLineFilter.Uncounted, "لم يُعدّ"),
            new(StocktakeLineFilter.Shortage, "نقص"), new(StocktakeLineFilter.Surplus, "زيادة"), new(StocktakeLineFilter.Matching, "مطابق")];
        _filter = Filters[0];
        StartCommand = Action(StartAsync, () => CanPerform && Running is null);
        SaveCountCommand = Action(SaveCountAsync, () => CanPerform && Running is not null && SelectedLine is not null);
        MatchCommand = Action(MatchAsync, () => CanPerform && Running is not null && SelectedLine is not null);
        MarkRemainingCommand = Action(MarkRemainingAsync, () => CanPerform && Running is not null);
        CompleteCommand = Action(CompleteAsync, () => CanPerform && Running is not null);
        CancelCommand = Action(CancelAsync, () => CanPerform && Running is not null);
        ExportCommand = new AsyncRelayCommand(ExportAsync, () => HasReportTarget);
        PrintCommand = new AsyncRelayCommand(PrintAsync, () => HasReportTarget);
    }

    public override string Title => "جرد المحل";
    public override string Subtitle => Running is not null ? ProgressText : "عدّ قطع المحل واعتمد الفروق على المخزون";
    public string ProgressText => $"جرد جارٍ — عدّدت {Ar.Number(_countedCount)} من {Ar.Number(_totalCount)} قطعة";

    public Option<StocktakeLineFilter>[] Filters { get; }
    public Option<StocktakeLineFilter> Filter { get => _filter; set { if (value is not null && SetProperty(ref _filter, value)) Apply(); } }
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) Apply(); } }
    public string HistorySearch { get => _historySearch; set { if (SetProperty(ref _historySearch, value)) ApplyHistoryFilter(); } }
    public string StartNotes { get => _startNotes; set => SetProperty(ref _startNotes, value); }

    public Stocktake? Running => _running;
    public bool HasRunning => _running is not null;
    public bool NoRunning => _running is null;
    public bool CanPerform => Authorization.Allows("PerformStocktake");
    public bool NoPerform => !CanPerform;

    public int RentalProducts { get => _rentalProducts; private set => SetProperty(ref _rentalProducts, value); }
    public int RetailProducts { get => _retailProducts; private set => SetProperty(ref _retailProducts, value); }
    public int CompletedCount { get => _completedCount; private set => SetProperty(ref _completedCount, value); }
    public string LastCompletedText { get => _lastCompletedText; private set => SetProperty(ref _lastCompletedText, value); }
    public bool HasLastCompleted { get => _hasLastCompleted; private set => SetProperty(ref _hasLastCompleted, value); }
    public bool NoLastCompleted => !_hasLastCompleted;

    public int TotalCount { get => _totalCount; private set => SetProperty(ref _totalCount, value); }
    public int CountedCount { get => _countedCount; private set => SetProperty(ref _countedCount, value); }
    public int ShortageCount { get => _shortageCount; private set => SetProperty(ref _shortageCount, value); }
    public int SurplusCount { get => _surplusCount; private set => SetProperty(ref _surplusCount, value); }
    public int UncountedCount { get => _uncountedCount; private set => SetProperty(ref _uncountedCount, value); }
    public int AddedSince { get => _addedSince; private set => SetProperty(ref _addedSince, value); }
    public bool HasAdded => _addedSince > 0;
    public string AddedWarning =>
        $"أُضيفت {Ar.Number(_addedSince)} قطعة إلى المخزون بعد بدء هذا الجرد ولن تُحسب فيه. أكمل هذا الجرد ثم ابدأ جردًا جديدًا لتغطيتها.";

    public ObservableCollection<StocktakeLineRow> Lines { get; } = new();
    public ObservableCollection<StocktakeHistoryRow> HistoryRows { get; } = new();
    public PaginationViewModel HistoryPagination { get; } = new();
    public bool LinesEmpty => Lines.Count == 0;
    public bool HistoryEmpty => HistoryRows.Count == 0;

    public StocktakeLineRow? SelectedLine
    {
        get => _selectedLine;
        set
        {
            if (SetProperty(ref _selectedLine, value))
            {
                _selectedProductId = value?.ProductId;
                CountedEntry = value?.Counted?.ToString() ?? "";
                NoteEntry = value?.Note ?? "";
                OnPropertyChanged(nameof(HasSelectedLine));
                OnPropertyChanged(nameof(SelectedLineSummary));
                SaveCountCommand.NotifyCanExecuteChanged();
                MatchCommand.NotifyCanExecuteChanged();
            }
        }
    }
    public bool HasSelectedLine => SelectedLine is not null;
    public string SelectedLineSummary => SelectedLine is not { } line ? "" :
        $"المسجل {Ar.Number(line.SystemQuantity)} · خارج المحل {Ar.Number(line.OutQuantity)} · المتوقع بالرف {Ar.Number(line.Expected)}";
    public string CountedEntry { get => _countedEntry; set => SetProperty(ref _countedEntry, value); }
    public string NoteEntry { get => _noteEntry; set => SetProperty(ref _noteEntry, value); }

    public StocktakeHistoryRow? SelectedHistory
    {
        get => _selectedHistory;
        set { if (SetProperty(ref _selectedHistory, value)) NotifyReportCommands(); }
    }
    public bool HasReportTarget => Running is not null || SelectedHistory is not null;
    private int? ReportTargetId => _running?.Id ?? SelectedHistory?.StocktakeId;
    private void NotifyReportCommands()
    {
        OnPropertyChanged(nameof(HasReportTarget));
        ExportCommand.NotifyCanExecuteChanged();
        PrintCommand.NotifyCanExecuteChanged();
    }

    public IAsyncRelayCommand StartCommand { get; }
    public IAsyncRelayCommand SaveCountCommand { get; }
    public IAsyncRelayCommand MatchCommand { get; }
    public IAsyncRelayCommand MarkRemainingCommand { get; }
    public IAsyncRelayCommand CompleteCommand { get; }
    public IAsyncRelayCommand CancelCommand { get; }
    public IAsyncRelayCommand ExportCommand { get; }
    public IAsyncRelayCommand PrintCommand { get; }

    protected override async Task FetchAsync()
    {
        var overview = await _service.OverviewAsync();
        RentalProducts = overview.RentalProducts;
        RetailProducts = overview.RetailProducts;
        CompletedCount = overview.CompletedCount;
        _hasLastCompleted = overview.LastCompleted is not null;
        LastCompletedText = overview.LastCompleted is { } last && last.CompletedAt is { } completedAt
            ? $"{last.Number} · اعتُمد {Ar.Date(completedAt)}"
            : "لا يوجد بعد";
        OnPropertyChanged(nameof(HasLastCompleted));
        OnPropertyChanged(nameof(NoLastCompleted));

        var keepHistoryId = _selectedHistory?.StocktakeId;
        var historyPage = await _service.ListHistoryPageAsync(HistorySearch, HistoryPagination.CurrentPage, HistoryPagination.PageSize);
        HistoryPagination.SetTotalItems(historyPage.TotalItems);
        HistoryRows.Reset(historyPage.Items.Select(t => new StocktakeHistoryRow(t)));
        SelectedHistory = HistoryRows.FirstOrDefault(x => x.StocktakeId == keepHistoryId) ?? HistoryRows.FirstOrDefault();

        if (overview.Running is { } running)
        {
            var detail = await _service.GetAsync(running.Id);
            _running = detail.Stocktake;
            _allLines.Clear();
            _allLines.AddRange(detail.Lines.Select(x => new StocktakeLineRow(x)));
            AddedSince = detail.AddedSince;
        }
        else
        {
            _running = null;
            _allLines.Clear();
            AddedSince = 0;
        }
        OnPropertyChanged(nameof(Running)); OnPropertyChanged(nameof(HasRunning)); OnPropertyChanged(nameof(NoRunning));
        NotifyStocktakeCommands();
        Apply();
        NotifyReportCommands();
    }

    private void Apply()
    {
        IEnumerable<StocktakeLineRow> rows = _allLines;
        rows = Filter.Value switch
        {
            StocktakeLineFilter.Uncounted => rows.Where(x => x.IsUncounted),
            StocktakeLineFilter.Shortage => rows.Where(x => x.Difference < 0),
            StocktakeLineFilter.Surplus => rows.Where(x => x.Difference > 0),
            StocktakeLineFilter.Matching => rows.Where(x => x.Difference == 0),
            _ => rows
        };
        if (!string.IsNullOrWhiteSpace(Search))
            rows = rows.Where(x => Input.Matches(Search, x.Product, x.Code, x.Category, x.Note));
        Lines.Reset(rows.ToList());
        SelectedLine = Lines.FirstOrDefault(x => x.ProductId == _selectedProductId) ?? Lines.FirstOrDefault();

        TotalCount = _allLines.Count;
        CountedCount = _allLines.Count(x => x.IsCounted);
        UncountedCount = _allLines.Count(x => x.IsUncounted);
        ShortageCount = _allLines.Count(x => x.Difference < 0);
        SurplusCount = _allLines.Count(x => x.Difference > 0);
        OnPropertyChanged(nameof(LinesEmpty));
        OnPropertyChanged(nameof(HasAdded));
        OnPropertyChanged(nameof(AddedWarning));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(Subtitle));

        OnPropertyChanged(nameof(HistoryEmpty));
    }

    private void ApplyHistoryFilter()
    {
        var wasFirst = HistoryPagination.CurrentPage == 1;
        HistoryPagination.ResetToFirstPage();
        if (wasFirst) _ = LoadAsync();
    }

    private async Task StartAsync()
    {
        if (!await Ui.Dialogs.ConfirmAsync("بدء جرد جديد",
                $"سيتم تثبيت الكميات المسجلة الآن لـ {Ar.Number(RentalProducts + RetailProducts)} قطعة كنقطة مرجعية للجرد. لن تتغير أي كمية حتى اعتماد الجرد. هل تريد المتابعة؟", "بدء الجرد")) return;
        await _service.StartAsync(StartNotes);
        StartNotes = "";
        Ui.Succeeded("بدأ الجرد. عدّد القطع الموجودة على الرف ثم اعتمد النتيجة.");
    }

    private async Task SaveCountAsync()
    {
        if (_running is not { } stocktake || SelectedLine is not { } line) return;
        int? counted = string.IsNullOrWhiteSpace(CountedEntry) ? null : Input.WholeNumber(CountedEntry, "العدد المعدود");
        await _service.SetCountedAsync(stocktake.Id, line.ProductId, counted, NoteEntry);
        if (counted is null) Ui.Succeeded($"أُزيل العدد المسجل لـ «{line.Product}».");
        else
        {
            var diff = counted.Value - line.Expected;
            Ui.Succeeded(diff == 0 ? $"«{line.Product}»: سُجل مطابقًا للمتوقع." : $"«{line.Product}»: سُجل فرق {Ar.Number(diff)}.");
        }
    }

    private async Task MatchAsync()
    {
        if (_running is not { } stocktake || SelectedLine is not { } line) return;
        await _service.SetCountedAsync(stocktake.Id, line.ProductId, line.Expected, NoteEntry);
        Ui.Succeeded($"«{line.Product}»: سُجلت مطابقة للمسجل.");
    }

    private async Task MarkRemainingAsync()
    {
        if (_running is not { } stocktake) return;
        if (!await Ui.Dialogs.ConfirmAsync("تسجيل الباقي كمطابق",
                $"سيُسجل كل ما لم يُعدّ بعد ({Ar.Number(UncountedCount)} قطعة) كمطابق للكمية المتوقعة في الرف. تأكد أن العد انتهى فعلًا. هل تريد المتابعة؟", "تسجيل المطابق")) return;
        var marked = await _service.MarkRemainingMatchingAsync(stocktake.Id);
        Ui.Succeeded($"سُجلت {Ar.Number(marked)} قطعة كمطابقة للمسجل.");
    }

    private async Task CompleteAsync()
    {
        if (_running is not { } stocktake) return;
        bool allowUncounted;
        string message, confirm;
        if (UncountedCount > 0)
        {
            allowUncounted = true;
            confirm = "اعتماد المعدود فقط";
            message = $"بقي {Ar.Number(UncountedCount)} قطعة لم تُعدّ. سيُعتمد الجرد بالقطع المعدودة فقط ويُترك الباقي كما هو. هل تريد المتابعة؟";
        }
        else
        {
            allowUncounted = false;
            confirm = "اعتماد الجرد";
            message = ShortageCount + SurplusCount == 0
                ? "كل القطع المعدودة مطابقة. الاعتماد يغلق الجرد دون تغيير أي كمية."
                : $"الاعتماد يضبط الكميات على المعدود: نقص {Ar.Number(ShortageCount)} · زيادة {Ar.Number(SurplusCount)}. لا يمكن التراجع بعد الاعتماد.";
        }
        if (!await Ui.Dialogs.ConfirmAsync("اعتماد الجرد", message, confirm, ShortageCount > 0 && !allowUncounted)) return;
        var result = await _service.CompleteAsync(stocktake.Id, allowUncounted);
        Ui.Succeeded(result.Shortage + result.Surplus == 0
            ? "اعتُمد الجرد — كل الكميات مطابقة."
            : $"اعتُمد الجرد ونُفذت الفروق على المخزون: نقص {Ar.Number(result.Shortage)} · زيادة {Ar.Number(result.Surplus)}.");
    }

    private async Task CancelAsync()
    {
        if (_running is null) return;
        if (!await Ui.Dialogs.ConfirmAsync("إلغاء الجرد",
                "سيُغلق الجرد دون تغيير أي كمية في المخزون، ولا يمكن استئنافه. هل تريد المتابعة؟", "إلغاء الجرد", true)) return;
        await _service.CancelAsync(_running.Id, "");
        Ui.Succeeded("أُلغي الجرد ولم تتغير أي كمية.");
    }

    private Task ExportAsync() => Ui.RunAsync(ExportCoreAsync);

    private async Task ExportCoreAsync()
    {
        if (ReportTargetId is not { } targetId) return;
        var doc = await _service.BuildReportAsync(targetId);
        var path = Ui.Dialogs.PickSaveFile($"{doc.Title} {_clock.Today:yyyy-MM-dd}.xlsx", "ملف Excel (*.xlsx)|*.xlsx");
        if (path is null) return;
        await Ui.RunAsync(() => Task.Run(() => XlsxExporter.Save(doc, path)), "تم حفظ محضر الجرد.");
    }

    private Task PrintAsync() => Ui.RunAsync(PrintCoreAsync);

    private async Task PrintCoreAsync()
    {
        if (ReportTargetId is not { } targetId) return;
        var doc = await _service.BuildReportAsync(targetId);
        var shop = (await _settings.GetAsync()).ShopName;
        if (_printer.Print(doc, shop)) Ui.Succeeded("أُرسل محضر الجرد إلى الطباعة.");
    }
    private void NotifyStocktakeCommands()
    {
        StartCommand.NotifyCanExecuteChanged();
        MarkRemainingCommand.NotifyCanExecuteChanged();
        CompleteCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }
}
