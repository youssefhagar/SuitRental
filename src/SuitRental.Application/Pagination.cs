namespace SuitRental.Application;

/// <summary>A page of an already filtered and ordered result set.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int CurrentPage, int PageSize, int TotalItems)
{
    public int TotalPages => TotalItems == 0 ? 0 : (int)Math.Ceiling(TotalItems / (double)PageSize);

    public static PagedResult<T> From(IEnumerable<T> orderedItems, int page, int pageSize = 25)
    {
        ArgumentNullException.ThrowIfNull(orderedItems);
        if (pageSize < 1) throw new ArgumentOutOfRangeException(nameof(pageSize));
        var all = orderedItems as IReadOnlyCollection<T> ?? orderedItems.ToArray();
        var totalPages = all.Count == 0 ? 0 : (int)Math.Ceiling(all.Count / (double)pageSize);
        var validPage = totalPages == 0 ? 1 : Math.Clamp(page, 1, totalPages);
        return new PagedResult<T>(all.Skip((validPage - 1) * pageSize).Take(pageSize).ToArray(), validPage, pageSize, all.Count);
    }
}
