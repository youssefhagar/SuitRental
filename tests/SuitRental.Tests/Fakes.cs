using SuitRental.Application;
using SuitRental.Domain;
using SuitRental.Desktop.ViewModels;

namespace SuitRental.Tests;

/// <summary>In-memory stand-in for the database, used only by these tests.</summary>
public sealed class MemoryStore : IDataStore, IDataSession
{
    private readonly Dictionary<Type, List<Entity>> _sets = new();
    private int _nextId = 1;

    private List<Entity> Set(Type t) => _sets.TryGetValue(t, out var l) ? l : _sets[t] = new();

    public List<T> All<T>() where T : Entity => Set(typeof(T)).Cast<T>().ToList();
    public IQueryable<T> Query<T>() where T : Entity => All<T>().AsQueryable();
    public IQueryable<T> QueryWithoutIncludes<T>() where T : Entity => All<T>().AsQueryable();
    public T? Find<T>(int id) where T : Entity => All<T>().FirstOrDefault(e => e.Id == id);

    public void Add<T>(T entity) where T : Entity
    {
        entity.Id = _nextId++;
        Set(typeof(T)).Add(entity);
    }

    public void Remove<T>(T entity) where T : Entity => Set(typeof(T)).Remove(entity);

    public Task<TResult> ReadAsync<TResult>(Func<IDataSession, TResult> query) => Run(query);
    public Task<int> CountAsync<TResult>(Func<IDataSession, IQueryable<TResult>> query) => Task.FromResult(query(this).Count());
    public Task<PagedResult<TResult>> ReadPageAsync<TResult>(Func<IDataSession, IQueryable<TResult>> query, int page, int pageSize = 25)
    {
        if (pageSize < 1) throw new ArgumentOutOfRangeException(nameof(pageSize));
        var results = query(this).ToList();
        var totalPages = results.Count == 0 ? 0 : (int)Math.Ceiling(results.Count / (double)pageSize);
        var validPage = totalPages == 0 ? 1 : Math.Clamp(page, 1, totalPages);
        return Task.FromResult(new PagedResult<TResult>(results.Skip((validPage - 1) * pageSize).Take(pageSize).ToArray(), validPage, pageSize, results.Count));
    }
    public async Task<TResult> WriteAsync<TResult>(Func<IDataSession, TResult> change)
    {
        var originalKeys = _sets.Keys.ToHashSet();
        var originalCounts = _sets.ToDictionary(pair => pair.Key, pair => pair.Value.Count);
        var originalNextId = _nextId;
        try { return await Run(change); }
        catch
        {
            foreach (var key in _sets.Keys.ToArray())
            {
                if (!originalKeys.Contains(key)) _sets.Remove(key);
                else if (_sets[key].Count > originalCounts[key]) _sets[key].RemoveRange(originalCounts[key], _sets[key].Count - originalCounts[key]);
            }
            _nextId = originalNextId;
            throw;
        }
    }

    private Task<TResult> Run<TResult>(Func<IDataSession, TResult> work)
    {
        try
        {
            var result = work(this);
            // Child rows get ids the way the database would assign them.
            foreach (var m in All<Customer>().SelectMany(c => c.Measurements).Where(m => m.Id == 0)) m.Id = _nextId++;
            return Task.FromResult(result);
        }
        catch (Exception ex) { return Task.FromException<TResult>(ex); }
    }
}

public sealed class TestClock : IClock
{
    public DateTime Now { get; set; } = new(2026, 11, 25, 12, 0, 0); // a Wednesday
}

public sealed class FakeImages : IImageStore
{
    public List<string> Deleted { get; } = new();
    private int _n;
    public string Import(string sourcePath) => $"img{++_n}.png";
    public void Delete(string? fileName) { if (fileName is not null) Deleted.Add(fileName); }
    public string? Resolve(string? fileName) => fileName;
}

public sealed class RecordingNotifier : INotifier
{
    public List<(ToastKind Kind, string Message)> Messages { get; } = new();
    public List<BookingCreatedNotification> BookingNotifications { get; } = new();
    public Action? BookingCreatedCallback { get; set; }
    public void Show(ToastKind kind, string message) => Messages.Add((kind, message));
    public void BookingCreated(BookingCreatedNotification notification)
    {
        BookingNotifications.Add(notification);
        BookingCreatedCallback?.Invoke();
    }
}

public sealed class QuietUiSounds : IUiSounds
{
    public void Play(UiSound sound) { }
    public void Configure(bool enabled, int volume) { }
}

public sealed class TestErrorLog : IErrorLog
{
    public List<Exception> Errors { get; } = new();
    public void Write(Exception exception) => Errors.Add(exception);
}

public sealed class NoopDialogService : IDialogService
{
    public bool ConfirmResult { get; set; }
    public string? SaveFilePath { get; set; }
    public Task<bool> ShowAsync(DialogViewModel dialog) => Task.FromResult(false);
    public Task<bool> ShowOutfitComponentPickerAsync(OutfitComponentPickerViewModel picker) => Task.FromResult(false);
    public Task<Product?> ShowDamagedProductPickerAsync(IEnumerable<Product> products, int? selectedProductId) => Task.FromResult<Product?>(null);
    public Task<bool> ConfirmAsync(string title, string message, string confirmText, bool destructive = false) => Task.FromResult(ConfirmResult);
    public string? PickImage() => null;
    public bool CanDecodeImage(string path) => false;
    public string? PickSaveFile(string suggestedName, string filter) => SaveFilePath;
    public void OpenFolder(string path) { }
}

public sealed class RecordingReportPrinter : IReportPrinter
{
    public int Calls { get; private set; }
    public Exception? Failure { get; set; }

    public bool Print(ReportDocument report, string shopName)
    {
        Calls++;
        if (Failure is not null) throw Failure;
        return true;
    }
}

public sealed class World
{
    public MemoryStore Store { get; } = new();
    public TestClock Clock { get; } = new();
    public FakeImages Images { get; } = new();
    public BookingService Bookings { get; }
    public InventoryService Inventory { get; }
    public DamagedItemsService DamagedItems { get; }
    public StocktakeService Stocktake { get; }
    public CustomerService Customers { get; }
    public SalesService Sales { get; }
    public ReportService Reports { get; }
    public DashboardService Dashboard { get; }
    public SettingsService Settings { get; }
    public SampleDataService Samples { get; }

    public World()
    {
        Authorization.SignIn(new Employee { Id = -1, IsOwner = true, IsActive = true, PermissionsJson = Authorization.WritePermissions(PermissionCatalog.All) });
        Bookings = new(Store, Clock);
        Inventory = new(Store, Clock, Images);
        DamagedItems = new(Store, Clock);
        Stocktake = new(Store, Clock);
        Customers = new(Store, Clock);
        Sales = new(Store, Clock);
        Reports = new(Store, Clock);
        Dashboard = new(Store, Clock);
        Settings = new(Store, Clock);
        Samples = new(Store, Clock, Bookings);
    }

    public DateOnly Day(int offset) => DateOnly.FromDateTime(Clock.Now).AddDays(offset);

    public Task<int> Suit(string code = "S1", decimal rent = 500, decimal sale = 3000, int quantity = 1) =>
        Inventory.SaveAsync(new Product { Code = code, Name = "بدلة " + code, Category = "كلاسيك", Size = "50", RentalPrice = rent, SalePrice = sale, Quantity = quantity });

    public Task<int> Customer(string phone = "01012345678", string name = "أحمد علي") =>
        Customers.SaveAsync(new Customer { FullName = name, Phone = phone });

    public Task<int> Book(int customer, int suit, int from, int to, decimal price = 500, decimal deposit = 0) =>
        Bookings.SaveAsync(new BookingDraft
        {
            CustomerId = customer, PickupDate = Day(from), ReturnDate = Day(to),
            Lines = { new BookingLine(suit, price) }, Deposit = deposit
        });
}
