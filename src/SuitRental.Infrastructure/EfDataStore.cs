using Microsoft.EntityFrameworkCore;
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

        public T? Find<T>(int id) where T : Entity => All<T>().FirstOrDefault(x => x.Id == id);

        public void Add<T>(T entity) where T : Entity => _db.Set<T>().Add(entity);

        public void Remove<T>(T entity) where T : Entity => _db.Set<T>().Remove(entity);
    }
}
