using Microsoft.EntityFrameworkCore;

namespace SuitRental.Infrastructure;

/// <summary>Creates the database on first run. An existing database is never deleted or recreated.</summary>
public sealed class DatabaseInitializer
{
    /// <summary>Raise this and add a step in <see cref="Upgrade"/> whenever the tables change.</summary>
    public const int SchemaVersion = 7;

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly AppPaths _paths;
    private readonly DatabaseBackupService _backups;

    public DatabaseInitializer(IDbContextFactory<AppDbContext> factory, AppPaths paths, DatabaseBackupService backups)
    {
        _factory = factory;
        _paths = paths;
        _backups = backups;
    }

    public async Task InitializeAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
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
            await _backups.CreateBackupAsync(applyRetention: false);
            await WriteVersionAsync(db, 1);
            await Upgrade(db, 1);
            return;
        }
        if (version == 0)
            throw new InvalidOperationException($"ملف قاعدة البيانات غير مكتمل أو لا يخص هذا البرنامج:\n{_paths.Database}");
        if (version > SchemaVersion)
            throw new InvalidOperationException("قاعدة البيانات أنشأها إصدار أحدث من البرنامج. حدّث البرنامج أولًا.");
        if (version < SchemaVersion)
        {
            await _backups.CreateBackupAsync(applyRetention: false);
            await Upgrade(db, version);
        }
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
        if (from < 4)
        {
            await AddColumnIfMissing(db, "BookingItem", "ProductNameSnapshot", "TEXT NOT NULL DEFAULT ''");
            await AddColumnIfMissing(db, "BookingItem", "ProductCodeSnapshot", "TEXT NOT NULL DEFAULT ''");
            await AddColumnIfMissing(db, "BookingItem", "ProductCategorySnapshot", "TEXT NOT NULL DEFAULT ''");
            await AddColumnIfMissing(db, "BookingItem", "ProductKindSnapshot", "INTEGER NOT NULL DEFAULT 0");
            await AddColumnIfMissing(db, "BookingItem", "ProductSizeSnapshot", "TEXT NOT NULL DEFAULT ''");
            await AddColumnIfMissing(db, "BookingItem", "ProductColorSnapshot", "TEXT NOT NULL DEFAULT ''");
            await AddColumnIfMissing(db, "BookingItem", "RentalPriceSnapshot", "TEXT NOT NULL DEFAULT '0'");
            await AddColumnIfMissing(db, "BookingItem", "IsAdditionalProductSnapshot", "INTEGER NOT NULL DEFAULT 0");
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS BookingOutfitSnapshot (Id INTEGER NOT NULL CONSTRAINT PK_BookingOutfitSnapshot PRIMARY KEY AUTOINCREMENT, BookingId INTEGER NOT NULL, OutfitIdSnapshot INTEGER NULL, OutfitNameSnapshot TEXT NOT NULL, PricingModeSnapshot INTEGER NOT NULL, OriginalConfiguredPrice TEXT NOT NULL, FinalPrice TEXT NOT NULL, CONSTRAINT FK_BookingOutfitSnapshot_Booking_BookingId FOREIGN KEY (BookingId) REFERENCES Booking (Id) ON DELETE CASCADE);");
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_BookingOutfitSnapshot_BookingId ON BookingOutfitSnapshot (BookingId);");
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS BookingOutfitComponentSnapshot (Id INTEGER NOT NULL CONSTRAINT PK_BookingOutfitComponentSnapshot PRIMARY KEY AUTOINCREMENT, BookingOutfitSnapshotId INTEGER NOT NULL, BookingItemId INTEGER NULL, ComponentIdSnapshot INTEGER NULL, OriginalProductIdSnapshot INTEGER NULL, OriginalProductNameSnapshot TEXT NOT NULL, OriginalProductCodeSnapshot TEXT NOT NULL, OriginalProductCategorySnapshot TEXT NOT NULL, OriginalProductKindSnapshot INTEGER NOT NULL, OriginalProductSizeSnapshot TEXT NOT NULL, OriginalProductColorSnapshot TEXT NOT NULL, OriginalRentalPriceSnapshot TEXT NOT NULL, IsRequiredSnapshot INTEGER NOT NULL, Status INTEGER NOT NULL, ReplacementProductIdSnapshot INTEGER NULL, ReplacementProductNameSnapshot TEXT NOT NULL, ReplacementProductCodeSnapshot TEXT NOT NULL, ReplacementProductCategorySnapshot TEXT NOT NULL, ReplacementProductKindSnapshot INTEGER NULL, ReplacementProductSizeSnapshot TEXT NOT NULL, ReplacementProductColorSnapshot TEXT NOT NULL, ReplacementRentalPriceSnapshot TEXT NULL, CONSTRAINT FK_BookingOutfitComponentSnapshot_BookingOutfitSnapshot_BookingOutfitSnapshotId FOREIGN KEY (BookingOutfitSnapshotId) REFERENCES BookingOutfitSnapshot (Id) ON DELETE CASCADE, CONSTRAINT FK_BookingOutfitComponentSnapshot_BookingItem_BookingItemId FOREIGN KEY (BookingItemId) REFERENCES BookingItem (Id) ON DELETE SET NULL);");
            await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS IX_BookingOutfitComponentSnapshot_BookingOutfitSnapshotId_ComponentIdSnapshot ON BookingOutfitComponentSnapshot (BookingOutfitSnapshotId, ComponentIdSnapshot);");
            await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS IX_BookingOutfitComponentSnapshot_BookingItemId ON BookingOutfitComponentSnapshot (BookingItemId);");
        }
        if (from < 5)
        {
            await AddColumnIfMissing(db, "BookingItem", "Quantity", "INTEGER NOT NULL DEFAULT 1");
            await AddColumnIfMissing(db, "BookingOutfitSnapshot", "Units", "INTEGER NOT NULL DEFAULT 1");
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS DamagedItem (Id INTEGER NOT NULL CONSTRAINT PK_DamagedItem PRIMARY KEY AUTOINCREMENT, ProductId INTEGER NOT NULL, DamagedAt TEXT NOT NULL, Reason TEXT NOT NULL, Notes TEXT NOT NULL, Status INTEGER NOT NULL, ReturnedAt TEXT NULL, CONSTRAINT FK_DamagedItem_Product_ProductId FOREIGN KEY (ProductId) REFERENCES Product (Id) ON DELETE RESTRICT);");
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_DamagedItem_ProductId_Status ON DamagedItem (ProductId, Status);");
        }
        if (from < 6)
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS Stocktake (Id INTEGER NOT NULL CONSTRAINT PK_Stocktake PRIMARY KEY AUTOINCREMENT, StartedAt TEXT NOT NULL, StartedByName TEXT NOT NULL, Status INTEGER NOT NULL, CompletedAt TEXT NULL, CompletedByName TEXT NOT NULL, CancelledAt TEXT NULL, CancelReason TEXT NOT NULL, Notes TEXT NOT NULL, IsSample INTEGER NOT NULL);");
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_Stocktake_Status ON Stocktake (Status);");
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS StocktakeItem (Id INTEGER NOT NULL CONSTRAINT PK_StocktakeItem PRIMARY KEY AUTOINCREMENT, StocktakeId INTEGER NOT NULL, ProductId INTEGER NOT NULL, ProductNameSnapshot TEXT NOT NULL, ProductCodeSnapshot TEXT NOT NULL, ProductCategorySnapshot TEXT NOT NULL, ProductKindSnapshot INTEGER NOT NULL, SystemQuantity INTEGER NOT NULL, OutQuantity INTEGER NOT NULL, CountedQuantity INTEGER NULL, Note TEXT NOT NULL, CONSTRAINT FK_StocktakeItem_Stocktake_StocktakeId FOREIGN KEY (StocktakeId) REFERENCES Stocktake (Id) ON DELETE CASCADE, CONSTRAINT FK_StocktakeItem_Product_ProductId FOREIGN KEY (ProductId) REFERENCES Product (Id) ON DELETE RESTRICT);");
            await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS IX_StocktakeItem_StocktakeId_ProductId ON StocktakeItem (StocktakeId, ProductId);");
        }
        if (from < 7)
        {
            await AddColumnIfMissing(db, "Booking", "StockDeducted", "INTEGER NOT NULL DEFAULT 0");
            await AddColumnIfMissing(db, "BookingItem", "ReturnedQuantity", "INTEGER NOT NULL DEFAULT 0");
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
        if (!(table == "BookingItem" && column is (
            "OutfitIdSnapshot" or "OutfitNameSnapshot" or "PricingSnapshot" or
            "ProductNameSnapshot" or "ProductCodeSnapshot" or "ProductCategorySnapshot" or
            "ProductKindSnapshot" or "ProductSizeSnapshot" or "ProductColorSnapshot" or
            "RentalPriceSnapshot" or "IsAdditionalProductSnapshot" or "Quantity")) &&
            !(table == "BookingOutfitSnapshot" && column == "Units") &&
            !(table == "Booking" && column == "StockDeducted") &&
            !(table == "BookingItem" && column == "ReturnedQuantity"))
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
        return db.Model.GetEntityTypes().Where(t => t.ClrType != typeof(SuitRental.Domain.Employee) && t.ClrType != typeof(SuitRental.Domain.DamagedItem)
                && t.ClrType != typeof(SuitRental.Domain.Stocktake) && t.ClrType != typeof(SuitRental.Domain.StocktakeItem))
            .All(t => t.GetTableName() is { } name && existing.Contains(name));
    }

    private static async Task WriteVersionAsync(AppDbContext db, int version)
    {
        // PRAGMA does not accept parameters; the value is a compile-time constant.
        var sql = "PRAGMA user_version = " + version + ";";
        await db.Database.ExecuteSqlRawAsync(sql);
    }
}


