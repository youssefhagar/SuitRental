using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SuitRental.Infrastructure;

/// <summary>SQLite online backups, validation, retention, and staged restoration.</summary>
public sealed class DatabaseBackupService
{
    private readonly AppPaths _paths;
    private readonly IDbContextFactory<AppDbContext> _factory;
    public DatabaseBackupService(AppPaths paths, IDbContextFactory<AppDbContext> factory) { _paths=paths; _factory=factory; }
    public int RetentionCount { get; set; } = 10;

    public async Task<string> CreateBackupAsync(string? source = null, bool applyRetention = true)
    {
        source ??= _paths.Database;
        if (!File.Exists(source)) throw new FileNotFoundException("Database to back up was not found.", source);
        var target=Path.Combine(_paths.Backups,$"SuitRental_{DateTime.Now:yyyy-MM-dd_HHmmss_fff}_{Guid.NewGuid():N}.db");
        try
        {
            await using(var from=new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=source, Mode=SqliteOpenMode.ReadOnly, Pooling=false }.ToString()))
            await using(var to=new SqliteConnection($"Data Source={target};Pooling=False"))
            { await from.OpenAsync(); await to.OpenAsync(); from.BackupDatabase(to); }
            await ValidateAsync(target);
            if(applyRetention) ApplyRetention();
            return target;
        }
        catch { TryDelete(target); throw; }
    }

    public async Task RestoreAsync(string backupPath)
    {
        if(!File.Exists(backupPath)) throw new FileNotFoundException("Backup file not found.",backupPath);
        await ValidateAsync(backupPath);
        if(!File.Exists(_paths.Database)) throw new InvalidOperationException("Live database does not exist.");
        await CreateBackupAsync(applyRetention:false); // safety copy, independent of staged replacement
        var stage=_paths.Database+".restore-stage"; var old=_paths.Database+".restore-previous";
        TryDelete(stage); TryDelete(old);
        try
        {
            await using(var src=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=backupPath,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString()))
            await using(var dst=new SqliteConnection($"Data Source={stage};Pooling=False")) { await src.OpenAsync(); await dst.OpenAsync(); src.BackupDatabase(dst); }
            await ValidateAsync(stage);
            RemoveSidecars(_paths.Database);
            File.Move(_paths.Database,old);
            try { File.Move(stage,_paths.Database); RemoveSidecars(_paths.Database); File.Delete(old); }
            catch { if(File.Exists(_paths.Database)) File.Delete(_paths.Database); File.Move(old,_paths.Database); throw; }
        }
        finally { TryDelete(stage); }
    }

    public async Task ValidateAsync(string file)
    {
        await using var c=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=file,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString()); await c.OpenAsync();
        await using var cmd=c.CreateCommand(); cmd.CommandText="PRAGMA integrity_check;";
        if(Convert.ToString(await cmd.ExecuteScalarAsync())!="ok") throw new InvalidDataException("SQLite integrity check failed.");
        cmd.CommandText="SELECT count(*) FROM pragma_foreign_key_check;";
        if(Convert.ToInt64(await cmd.ExecuteScalarAsync())!=0) throw new InvalidDataException("SQLite foreign key check failed.");
        cmd.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('Customer','Booking','BookingItem','Payment','Product');";
        if(Convert.ToInt32(await cmd.ExecuteScalarAsync())!=5) throw new InvalidDataException("Database does not contain the expected SuitRental core schema.");
    }
    private void ApplyRetention()
    {
        var files=Directory.GetFiles(_paths.Backups,"SuitRental_*.db").OrderByDescending(File.GetCreationTimeUtc).ToList();
        foreach(var f in files.Skip(Math.Max(1,RetentionCount))) try { File.Delete(f); } catch(IOException) { } catch(UnauthorizedAccessException) { }
    }
    private static void RemoveSidecars(string path) { TryDelete(path+"-wal"); TryDelete(path+"-shm"); }
    private static void TryDelete(string path) { if(File.Exists(path)) File.Delete(path); }
}
