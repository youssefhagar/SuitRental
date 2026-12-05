using SuitRental.Domain;

namespace SuitRental.Application;

/// <summary>One unit of work against the local database.</summary>
public interface IDataSession
{
    /// <summary>All rows of a type, with their child collections and references loaded.</summary>
    List<T> All<T>() where T : Entity;
    IQueryable<T> Query<T>() where T : Entity;
    IQueryable<T> QueryWithoutIncludes<T>() where T : Entity;
    T? Find<T>(int id) where T : Entity;
    void Add<T>(T entity) where T : Entity;
    void Remove<T>(T entity) where T : Entity;
}

public interface IDataStore
{
    Task<TResult> ReadAsync<TResult>(Func<IDataSession, TResult> query);
    Task<int> CountAsync<TResult>(Func<IDataSession, IQueryable<TResult>> query);

    /// <summary>Applies a composable read query, counts its matches, then asynchronously reads one page.</summary>
    Task<PagedResult<TResult>> ReadPageAsync<TResult>(Func<IDataSession, IQueryable<TResult>> query, int page, int pageSize = 25);

    /// <summary>Runs the change and saves it atomically. Nothing is saved if it throws.
    /// Ids of new entities are filled in once the returned task completes.</summary>
    Task<TResult> WriteAsync<TResult>(Func<IDataSession, TResult> change);
}

public interface IClock
{
    DateTime Now { get; }
    DateOnly Today => DateOnly.FromDateTime(Now);
}

public sealed class SystemClock : IClock
{
    public DateTime Now => DateTime.Now;
}

public interface IImageStore
{
    /// <summary>Copies a picked image into the application folder and returns its new file name.</summary>
    string Import(string sourcePath);
    void Delete(string? fileName);
    /// <summary>Full path of a stored image, or null when it is missing.</summary>
    string? Resolve(string? fileName);
}

public static class SessionExtensions
{
    public static ShopSettings Settings(this IDataSession s) =>
        s.All<ShopSettings>().FirstOrDefault() ?? new ShopSettings();

    public static void Log(this IDataSession s, IClock clock, ActivityKind kind, string text, bool sample = false) =>
        s.Add(new ActivityEntry { At = clock.Now, Kind = kind, Text = text, IsSample = sample });

    public static T Require<T>(this IDataSession s, int id, string message) where T : Entity =>
        s.Find<T>(id) ?? throw new RuleException(message);
}
