using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Tests;

/// <summary>In-memory stand-in for the database, used only by these tests.</summary>
public sealed class MemoryStore : IDataStore, IDataSession
{
    private readonly Dictionary<Type, List<Entity>> _sets = new();
    private int _nextId = 1;

    private List<Entity> Set(Type t) => _sets.TryGetValue(t, out var l) ? l : _sets[t] = new();

    public List<T> All<T>() where T : Entity => Set(typeof(T)).Cast<T>().ToList();
    public T? Find<T>(int id) where T : Entity => All<T>().FirstOrDefault(e => e.Id == id);

    public void Add<T>(T entity) where T : Entity
    {
        entity.Id = _nextId++;
        Set(typeof(T)).Add(entity);
    }

    public void Remove<T>(T entity) where T : Entity => Set(typeof(T)).Remove(entity);

    public Task<TResult> ReadAsync<TResult>(Func<IDataSession, TResult> query) => Run(query);
    public Task<TResult> WriteAsync<TResult>(Func<IDataSession, TResult> change) => Run(change);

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

public sealed class World
{
    public MemoryStore Store { get; } = new();
    public TestClock Clock { get; } = new();
    public FakeImages Images { get; } = new();
    public BookingService Bookings { get; }
    public InventoryService Inventory { get; }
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
        Customers = new(Store, Clock);
        Sales = new(Store, Clock);
        Reports = new(Store, Clock);
        Dashboard = new(Store, Clock);
        Settings = new(Store, Clock);
        Samples = new(Store, Clock, Bookings);
    }

    public DateOnly Day(int offset) => DateOnly.FromDateTime(Clock.Now).AddDays(offset);

    public Task<int> Suit(string code = "S1", decimal rent = 500, decimal sale = 3000) =>
        Inventory.SaveAsync(new Product { Code = code, Name = "بدلة " + code, Category = "كلاسيك", Size = "50", RentalPrice = rent, SalePrice = sale });

    public Task<int> Customer(string phone = "01012345678", string name = "أحمد علي") =>
        Customers.SaveAsync(new Customer { FullName = name, Phone = phone });

    public Task<int> Book(int customer, int suit, int from, int to, decimal price = 500, decimal deposit = 0) =>
        Bookings.SaveAsync(new BookingDraft
        {
            CustomerId = customer, PickupDate = Day(from), ReturnDate = Day(to),
            Lines = { new BookingLine(suit, price) }, Deposit = deposit
        });
}
