using Microsoft.EntityFrameworkCore;

namespace SuitRental.Infrastructure;

/// <summary>Creates the database on first run. An existing database is never deleted or recreated.</summary>
public sealed class DatabaseInitializer
{
    /// <summary>Raise this and add a step in <see cref="Upgrade"/> whenever the tables change.</summary>
    public const int SchemaVersion = 3;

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

        if (!await HasAnyTablesAsync(db))
        {
            await db.Database.EnsureCreatedAsync();
            await EnsureEmployeeTableAsync(db);
            await WriteVersionAsync(db, SchemaVersion);
            return;
        }
        var version = await ReadVersionAsync(db);
        if (version == 0 && await HasLegacyTablesAsync(db))
        {
            // The first run stopped after creating the tables but before recording the version.
            await WriteVersionAsync(db, 1);
            await Upgrade(db, 1);
            return;
        }
        if (version == 0)
            throw new InvalidOperationException($"ملف قاعدة البيانات غير مكتمل أو لا يخص هذا البرنامج:\n{_paths.Database}");
        if (version > SchemaVersion)
            throw new InvalidOperationException("قاعدة البيانات أنشأها إصدار أحدث من البرنامج. حدّث البرنامج أولًا.");
        if (version < SchemaVersion)
            await Upgrade(db, version);
        // Repair databases produced by the earlier v2 build too: EnsureCreated can
        // have used Employee while the v1->v2 SQL created Employees.
        await EnsureEmployeeTableAsync(db);
    }

    private static async Task Upgrade(AppDbContext db, int from)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        if (from < 2) await EnsureEmployeeTableAsync(db);
        if (from < 3)
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS ReadyMadeOutfit (Id INTEGER NOT NULL CONSTRAINT PK_ReadyMadeOutfit PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Description TEXT NOT NULL, ImageFile TEXT NULL, PricingMode INTEGER NOT NULL, FixedPrice TEXT NULL, IsActive INTEGER NOT NULL);");
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS ReadyMadeOutfitComponent (Id INTEGER NOT NULL CONSTRAINT PK_ReadyMadeOutfitComponent PRIMARY KEY AUTOINCREMENT, OutfitId INTEGER NOT NULL, ProductId INTEGER NOT NULL, IsRequired INTEGER NOT NULL, DisplayOrder INTEGER NOT NULL, CONSTRAINT FK_ReadyMadeOutfitComponent_ReadyMadeOutfit_OutfitId FOREIGN KEY (OutfitId) REFERENCES ReadyMadeOutfit (Id) ON DELETE CASCADE, CONSTRAINT FK_ReadyMadeOutfitComponent_Product_ProductId FOREIGN KEY (ProductId) REFERENCES Product (Id) ON DELETE RESTRICT);");
            await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS IX_ReadyMadeOutfitComponent_OutfitId_ProductId ON ReadyMadeOutfitComponent (OutfitId, ProductId);");
            await AddColumnIfMissing(db, "BookingItem", "OutfitIdSnapshot", "INTEGER NULL");
            await AddColumnIfMissing(db, "BookingItem", "OutfitNameSnapshot", "TEXT NOT NULL DEFAULT ''");
            await AddColumnIfMissing(db, "BookingItem", "PricingSnapshot", "TEXT NOT NULL DEFAULT ''");
        }
        await WriteVersionAsync(db, SchemaVersion);
        await tx.CommitAsync();
    }

    private static async Task AddColumnIfMissing(AppDbContext db, string table, string column, string declaration)
    {
        await db.Database.OpenConnectionAsync();
        using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{table}\");";
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return;
        await reader.DisposeAsync();
        if (table != "BookingItem" || column is not ("OutfitIdSnapshot" or "OutfitNameSnapshot" or "PricingSnapshot"))
            throw new InvalidOperationException("Unexpected migration column.");
        await using var alter = db.Database.GetDbConnection().CreateCommand();
        alter.CommandText = $"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {declaration};";
        await alter.ExecuteNonQueryAsync();
    }

    /// <summary>Idempotently establishes the canonical EF table name without discarding legacy employee rows.</summary>
    private static async Task EnsureEmployeeTableAsync(AppDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name IN ('Employee','Employees');";
            using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        }

        if (!names.Contains("Employees") && names.Contains("Employee"))
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE Employee RENAME TO Employees;");
        }
        else if (!names.Contains("Employees"))
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE Employees (Id INTEGER NOT NULL CONSTRAINT PK_Employees PRIMARY KEY AUTOINCREMENT, FullName TEXT NOT NULL, Username TEXT NOT NULL COLLATE NOCASE, PasswordHash TEXT NOT NULL, IsOwner INTEGER NOT NULL, IsActive INTEGER NOT NULL, PermissionsJson TEXT NOT NULL, CreatedAt TEXT NOT NULL);");
        }
        else if (names.Contains("Employee"))
        {
            // Both variants indicate a partially/manual-upgraded database. Do not guess which
            // account table is authoritative or silently discard either one's contents.
            throw new InvalidOperationException($"توجد نسختان من جدول الموظفين في قاعدة البيانات: {_pathsFor(db)}. أوقف البرنامج واحتفظ بنسخة من الملف للمراجعة.");
        }

        await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS IX_Employees_Username ON Employees (Username COLLATE NOCASE);");
    }

    private static string _pathsFor(AppDbContext db) => db.Database.GetDbConnection().DataSource;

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

    private static async Task<bool> HasAnyTablesAsync(AppDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%');";
        return Convert.ToInt32(await command.ExecuteScalarAsync()) != 0;
    }

    private static async Task<bool> HasLegacyTablesAsync(AppDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = await command.ExecuteReaderAsync()) while (await reader.ReadAsync()) existing.Add(reader.GetString(0));
        return db.Model.GetEntityTypes().Where(t => t.ClrType != typeof(SuitRental.Domain.Employee))
            .All(t => t.GetTableName() is { } name && existing.Contains(name));
    }

    private static async Task WriteVersionAsync(AppDbContext db, int version)
    {
        // PRAGMA does not accept parameters; the value is a compile-time constant.
        var sql = "PRAGMA user_version = " + version + ";";
        await db.Database.ExecuteSqlRawAsync(sql);
    }
}


