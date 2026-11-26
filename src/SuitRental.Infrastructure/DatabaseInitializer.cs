using Microsoft.EntityFrameworkCore;

namespace SuitRental.Infrastructure;

/// <summary>Creates the database on first run. An existing database is never deleted or recreated.</summary>
public sealed class DatabaseInitializer
{
    /// <summary>Raise this and add a step in <see cref="Upgrade"/> whenever the tables change.</summary>
    public const int SchemaVersion = 1;

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly AppPaths _paths;

    public DatabaseInitializer(IDbContextFactory<AppDbContext> factory, AppPaths paths)
    {
        _factory = factory;
        _paths = paths;
    }

    public async Task InitializeAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        var existed = File.Exists(_paths.Database) && new FileInfo(_paths.Database).Length > 0;
        if (existed) BackupDaily();

        var created = await db.Database.EnsureCreatedAsync();
        var version = await ReadVersionAsync(db);
        if (created)
        {
            await WriteVersionAsync(db, SchemaVersion);
            return;
        }
        if (version == 0 && await HasAllTablesAsync(db))
        {
            // The first run stopped after creating the tables but before recording the version.
            await WriteVersionAsync(db, SchemaVersion);
            return;
        }
        if (version == 0)
            throw new InvalidOperationException($"ملف قاعدة البيانات غير مكتمل أو لا يخص هذا البرنامج:\n{_paths.Database}");
        if (version > SchemaVersion)
            throw new InvalidOperationException("قاعدة البيانات أنشأها إصدار أحدث من البرنامج. حدّث البرنامج أولًا.");
        if (version < SchemaVersion)
            await Upgrade(db, version);
    }

    private static Task Upgrade(AppDbContext db, int from) =>
        throw new InvalidOperationException($"لا توجد خطوة ترقية من الإصدار {from}.");

    /// <summary>One copy per day, taken before the app opens the database; the last 14 are kept.</summary>
    private void BackupDaily()
    {
        var target = Path.Combine(_paths.Backups, $"suitrental-{DateTime.Now:yyyy-MM-dd}.db");
        if (File.Exists(target)) return;
        File.Copy(_paths.Database, target);
        foreach (var old in Directory.GetFiles(_paths.Backups, "suitrental-*.db").OrderByDescending(f => f).Skip(14))
            File.Delete(old);
    }

    private static async Task<int> ReadVersionAsync(AppDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task<bool> HasAllTablesAsync(AppDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) existing.Add(reader.GetString(0));
        return db.Model.GetEntityTypes().All(t => t.GetTableName() is { } name && existing.Contains(name));
    }

    private static async Task WriteVersionAsync(AppDbContext db, int version)
    {
        // PRAGMA does not accept parameters; the value is a compile-time constant.
        var sql = "PRAGMA user_version = " + version + ";";
        await db.Database.ExecuteSqlRawAsync(sql);
    }
}
