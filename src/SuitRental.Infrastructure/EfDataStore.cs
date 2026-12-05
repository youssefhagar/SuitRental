using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Infrastructure;

/// <summary>SQLite implementation: a fresh context per operation, one operation at a time.</summary>
public sealed class EfDataStore : IDataStore
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public EfDataStore(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public Task<TResult> ReadAsync<TResult>(Func<IDataSession, TResult> query) => RunAsync(query, save: false);

    public async Task<int> CountAsync<TResult>(Func<IDataSession, IQueryable<TResult>> query)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await using var db = await _factory.CreateDbContextAsync().ConfigureAwait(false);
            RegisterSqlFunctions(db);
            return await query(new Session(db)).CountAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task<PagedResult<TResult>> ReadPageAsync<TResult>(Func<IDataSession, IQueryable<TResult>> query, int page, int pageSize = 25)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (pageSize < 1) throw new ArgumentOutOfRangeException(nameof(pageSize));
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await using var db = await _factory.CreateDbContextAsync().ConfigureAwait(false);
            RegisterSqlFunctions(db);
            var filtered = query(new Session(db));
            var total = await filtered.Select(_ => 1).CountAsync().ConfigureAwait(false);
            var totalPages = total == 0 ? 0 : (int)Math.Ceiling(total / (double)pageSize);
            var validPage = totalPages == 0 ? 1 : Math.Clamp(page, 1, totalPages);
            var items = await filtered.Skip((validPage - 1) * pageSize).Take(pageSize).ToListAsync().ConfigureAwait(false);
            return new PagedResult<TResult>(items, validPage, pageSize, total);
        }
        finally { _gate.Release(); }
    }

    public Task<TResult> WriteAsync<TResult>(Func<IDataSession, TResult> change) => RunAsync(change, save: true);

    private async Task<TResult> RunAsync<TResult>(Func<IDataSession, TResult> work, bool save)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // SQLite has no real async I/O, so the work runs off the UI thread.
            return await Task.Run(async () =>
            {
                await using var db = await _factory.CreateDbContextAsync().ConfigureAwait(false);
                RegisterSqlFunctions(db);
                if (!save) db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTrackingWithIdentityResolution;
                var result = work(new Session(db));
                // SaveChanges wraps all pending changes in a single transaction.
                if (save) await db.SaveChangesAsync().ConfigureAwait(false);
                return result;
            }).ConfigureAwait(false);
        }
        catch (DbUpdateException ex)
        {
            throw new InvalidOperationException("تعذر حفظ البيانات في قاعدة البيانات.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void RegisterSqlFunctions(AppDbContext db)
    {
        if (db.Database.GetDbConnection() is SqliteConnection sqlite)
            sqlite.CreateFunction<string, string>("SuitRentalSearchable", Input.Searchable, isDeterministic: true);
    }

    private sealed class Session : IDataSession
    {
        private readonly AppDbContext _db;
        private readonly Dictionary<Type, object> _loaded = new();

        public Session(AppDbContext db) => _db = db;

        // Each table is loaded once per operation. A single shop's data fits comfortably in memory.
        public List<T> All<T>() where T : Entity
        {
            if (!_loaded.TryGetValue(typeof(T), out var list))
                _loaded[typeof(T)] = list = _db.Set<T>().AsSplitQuery().ToList();
            return new List<T>((List<T>)list);
        }

        public IQueryable<T> Query<T>() where T : Entity => _db.Set<T>().AsNoTracking().AsSplitQuery();
        public IQueryable<T> QueryWithoutIncludes<T>() where T : Entity => _db.Set<T>().IgnoreAutoIncludes().AsNoTracking();

        public T? Find<T>(int id) where T : Entity => All<T>().FirstOrDefault(x => x.Id == id);

        public void Add<T>(T entity) where T : Entity => _db.Set<T>().Add(entity);

        public void Remove<T>(T entity) where T : Entity => _db.Set<T>().Remove(entity);
    }
}
