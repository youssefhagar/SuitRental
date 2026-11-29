using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SuitRental.Infrastructure;
using SuitRental.Application;

internal static class MigrationVerification
{
    public static async Task<int> RunAsync()
    {
        var passed = 0;
        async Task Scenario(string name, Func<Task> run)
        {
            await run(); Console.WriteLine($"  PASS migration: {name}"); passed++;
        }
        await Scenario("fresh database and integrity", () => FreshAsync());
        await Scenario("V1 to V2 to V3 and data preservation", () => UpgradeAsync(1));
        await Scenario("V2 to V3 and data preservation", () => UpgradeAsync(2));
        await Scenario("repeat initialization", () => RepeatAsync());
        await Scenario("failed migration rolls back and retries", () => RollbackRetryAsync());
        await Scenario("backup validates, preserves data, and restore retains safety copy", () => BackupRestoreAsync());
        await Scenario("outfit create, pricing, update, activation and persistence", () => OutfitWorkflowAsync());
        Console.WriteLine($"Migration verification: {passed} passed, 0 failed");
        return passed;
    }

    private static string TempRoot() => Path.Combine(Path.GetTempPath(), "SuitRentalMigration-" + Guid.NewGuid().ToString("N"));
    private static async Task<ServiceProvider> Start(string root)
    {
        var p = new ServiceCollection().AddSuitRentalCore(new AppPaths(root)).BuildServiceProvider();
        await p.GetRequiredService<DatabaseInitializer>().InitializeAsync(); return p;
    }
    private static async Task Exec(AppDbContext db, string sql)
    { await db.Database.OpenConnectionAsync(); await using var c = db.Database.GetDbConnection().CreateCommand(); c.CommandText=sql; await c.ExecuteNonQueryAsync(); }
    private static async Task<string> Scalar(AppDbContext db, string sql)
    { await db.Database.OpenConnectionAsync(); await using var c=db.Database.GetDbConnection().CreateCommand(); c.CommandText=sql; return Convert.ToString(await c.ExecuteScalarAsync()) ?? ""; }
    private static async Task CheckIntegrity(AppDbContext db)
    {
        if (await Scalar(db,"PRAGMA integrity_check") != "ok") throw new Exception("integrity_check failed");
        if (await Scalar(db,"SELECT count(*) FROM pragma_foreign_key_check") != "0") throw new Exception("foreign_key_check failed");
        if (await Scalar(db,"PRAGMA user_version") != "3") throw new Exception("schema version is not 3");
        foreach(var table in new[]{"Product","Customer","Booking","BookingItem","Payment","Employees","ReadyMadeOutfit","ReadyMadeOutfitComponent"})
            if(await Scalar(db,$"SELECT count(*) FROM sqlite_master WHERE type='table' AND name='{table}'") != "1") throw new Exception($"missing {table}");
        foreach(var col in new[]{"OutfitIdSnapshot","OutfitNameSnapshot","PricingSnapshot"})
            if(await Scalar(db,$"SELECT count(*) FROM pragma_table_info('BookingItem') WHERE name='{col}'") != "1") throw new Exception($"missing {col}");
    }
    private static async Task FreshAsync()
    {
        var root=TempRoot(); await using var p=await Start(root); await using var db=await p.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(); await CheckIntegrity(db);
    }
    private static async Task PrepareHistorical(string root,int version)
    {
        await using var p=await Start(root); await using var db=await p.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        if(version==1) await Exec(db,"ALTER TABLE Employees RENAME TO Employee;");
        await Exec(db,"ALTER TABLE BookingItem DROP COLUMN OutfitIdSnapshot; ALTER TABLE BookingItem DROP COLUMN OutfitNameSnapshot; ALTER TABLE BookingItem DROP COLUMN PricingSnapshot; DROP TABLE ReadyMadeOutfitComponent; DROP TABLE ReadyMadeOutfit;");
        await Exec(db,$"PRAGMA user_version={version};");
        await Exec(db,"INSERT INTO Product (Kind,Code,Name,Category,Model,Size,Color,RentalPrice,SalePrice,PurchaseCost,Quantity,Condition,Care,Notes,ImageFile,IsArchived,IsSample,CreatedAt) VALUES (0,'MIG-1','Migration Suit','Classic','','M','','123.45','0','0',1,1,0,'',NULL,0,0,'2025-01-01'); INSERT INTO Customer (FullName,Phone,Address,Notes,CreatedAt,IsSample) VALUES ('Migration Customer','01012345678','A','','2025-01-01',0); INSERT INTO Booking (CustomerId,CreatedAt,PickupDate,ReturnDate,Status,Discount,ExtraCharges,ExtraChargesNote,Notes,CancelReason,IsSample) VALUES (1,'2025-01-01','2025-02-01','2025-02-02',0,'0','0','','','','0'); INSERT INTO BookingItem (BookingId,ProductId,Price,Notes) VALUES (1,1,'123.45','snapshot'); INSERT INTO Payment (BookingId,PaidAt,Kind,Method,Amount,Note) VALUES (1,'2025-01-01',0,0,'12.34','deposit');");
    }
    private static async Task UpgradeAsync(int version)
    {
        var root=TempRoot(); await PrepareHistorical(root,version); await using var p=await Start(root); await using var db=await p.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        if(await Scalar(db,"SELECT count(*) FROM Customer WHERE FullName='Migration Customer'")!="1" || await Scalar(db,"SELECT Price FROM BookingItem WHERE Id=1")!="123.45" || await Scalar(db,"SELECT Amount FROM Payment WHERE Id=1")!="12.34") throw new Exception("data changed");
        await CheckIntegrity(db);
    }
    private static async Task RepeatAsync()
    {
        var root=TempRoot(); await using(var p=await Start(root)){} await using(var p=await Start(root)){} await using var p3=await Start(root); await using var db=await p3.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(); await CheckIntegrity(db);
    }
    private static async Task RollbackRetryAsync()
    {
        var root=TempRoot(); await using(var p=await Start(root)){} using(var dbp=new ServiceCollection().AddSuitRentalCore(new AppPaths(root)).BuildServiceProvider())
        {
            await using var db=await dbp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
            await Exec(db,"ALTER TABLE BookingItem DROP COLUMN OutfitIdSnapshot; ALTER TABLE BookingItem DROP COLUMN OutfitNameSnapshot; ALTER TABLE BookingItem DROP COLUMN PricingSnapshot; DROP TABLE ReadyMadeOutfitComponent; DROP TABLE ReadyMadeOutfit; DROP TABLE BookingItem; PRAGMA user_version=2;");
        }
        var failed=false; try { await using var p=await Start(root); } catch { failed=true; }
        if(!failed) throw new Exception("expected forced failure");
        using(var p=new ServiceCollection().AddSuitRentalCore(new AppPaths(root)).BuildServiceProvider())
        {
            await using var db=await p.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
            if(await Scalar(db,"PRAGMA user_version")!="2" || await Scalar(db,"SELECT count(*) FROM sqlite_master WHERE name='ReadyMadeOutfit'")!="0") throw new Exception("transaction did not rollback");
            await Exec(db,"CREATE TABLE BookingItem (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, BookingId INTEGER NOT NULL, ProductId INTEGER NOT NULL, Price TEXT NOT NULL, Notes TEXT NOT NULL, FOREIGN KEY(BookingId) REFERENCES Booking(Id) ON DELETE CASCADE, FOREIGN KEY(ProductId) REFERENCES Product(Id) ON DELETE RESTRICT);");
        }
        await using var retry=await Start(root); await using var final=await retry.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(); await CheckIntegrity(final);
    }

    private static async Task BackupRestoreAsync()
    {
        var root=TempRoot(); await using var provider=await Start(root);
        var backups=provider.GetRequiredService<DatabaseBackupService>();
        var backup=await backups.CreateBackupAsync();
        await using(var db=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            await Exec(db,"INSERT INTO Customer (FullName,Phone,Address,Notes,CreatedAt,IsSample) VALUES ('Backup Customer','01111111111','A','','2025-01-01',0);");
        }
        await backups.ValidateAsync(backup);
        await backups.RestoreAsync(backup);
        await using var restored=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        if(await Scalar(restored,"SELECT count(*) FROM Customer WHERE FullName='Backup Customer'")!="0") throw new Exception("restore did not restore prior content");
        if(Directory.GetFiles(Path.Combine(root,"Backups"),"SuitRental_*.db").Length<2) throw new Exception("restore safety backup missing");
        await CheckIntegrity(restored);
        var invalid=Path.Combine(root,"invalid.db"); await File.WriteAllTextAsync(invalid,"not sqlite");
        var rejected=false; try { await backups.RestoreAsync(invalid); } catch { rejected=true; }
        if(!rejected) throw new Exception("invalid backup accepted");
    }
    private static async Task OutfitWorkflowAsync()
    {
        var root=TempRoot(); await using var provider=await Start(root); Authorization.SignIn(new SuitRental.Domain.Employee{IsOwner=true});
        await using(var db=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
            await Exec(db,"INSERT INTO Product (Kind,Code,Name,Category,Model,Size,Color,RentalPrice,SalePrice,PurchaseCost,Quantity,Condition,Care,Notes,ImageFile,IsArchived,IsSample,CreatedAt) VALUES (0,'OUT-1','Jacket','Suit','','M','','150','0','0',1,1,0,'',NULL,0,0,'2025-01-01'),(0,'OUT-2','Shirt','Shirt','','M','','50','0','0',1,1,0,'',NULL,0,0,'2025-01-01');");
        var service=provider.GetRequiredService<SuitRental.Application.ReadyMadeOutfitService>(); var products=await service.SearchProductsAsync();
        var id=await service.SaveAsync(new SuitRental.Application.OutfitDraft{Name="Starter",PricingMode=SuitRental.Domain.OutfitPricingMode.SumOfComponents,Components=[new(products[0].Id,true,0),new(products[1].Id,false,1)]},null);
        if(id<=0 || (await service.ListAsync()).Single().Price!=200m)throw new Exception("sum pricing/create failed");
        await service.SaveAsync(new SuitRental.Application.OutfitDraft{Id=id,Name="Starter",PricingMode=SuitRental.Domain.OutfitPricingMode.SumOfComponents,Components=[new(products[1].Id,false,0),new(products[0].Id,true,1)]},null);
        await using(var order=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync()) if(await Scalar(order,"SELECT ProductId FROM ReadyMadeOutfitComponent ORDER BY DisplayOrder LIMIT 1")!="2")throw new Exception("component order was not persisted");
        await service.SaveAsync(new SuitRental.Application.OutfitDraft{Id=id,Name="Fixed",PricingMode=SuitRental.Domain.OutfitPricingMode.Fixed,FixedPrice=175m,IsActive=true,Components=[new(products[0].Id,true,0)]},null);
        if((await service.ListAsync()).Single().Price!=175m)throw new Exception("fixed price/edit failed");
        await service.SetActiveAsync(id,false); if((await service.ListAsync(active:true)).Count!=0 || (await service.ListAsync(active:false)).Count!=1)throw new Exception("activation filter failed");
        var rejected=0;
        foreach(var draft in new[]{new SuitRental.Application.OutfitDraft{Name=" ",Components=[new(products[0].Id,true,0)]},new SuitRental.Application.OutfitDraft{Name="No components"},new SuitRental.Application.OutfitDraft{Name="Duplicate",Components=[new(products[0].Id,true,0),new(products[0].Id,false,1)]},new SuitRental.Application.OutfitDraft{Name="Bad product",Components=[new(99999,true,0)]},new SuitRental.Application.OutfitDraft{Name="Bad fixed",PricingMode=SuitRental.Domain.OutfitPricingMode.Fixed,FixedPrice=0,Components=[new(products[0].Id,true,0)]}})
            try{await service.SaveAsync(draft,null);}catch(SuitRental.Domain.RuleException){rejected++;}
        if(rejected!=5)throw new Exception("configuration validation failed");
        await using(var db=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync()) await Exec(db,"INSERT INTO Customer (FullName,Phone,Address,Notes,CreatedAt,IsSample) VALUES ('Outfit History','01999999999','','','2025-01-01',0); INSERT INTO Booking (CustomerId,CreatedAt,PickupDate,ReturnDate,Status,Discount,ExtraCharges,ExtraChargesNote,Notes,CancelReason,IsSample) VALUES (1,'2025-01-01','2025-02-01','2025-02-02',0,'0','0','','','','0'); INSERT INTO BookingItem (BookingId,ProductId,Price,Notes,OutfitIdSnapshot,OutfitNameSnapshot,PricingSnapshot) VALUES (1,1,'175','',1,'Fixed','fixed:175');");
        var blockedDelete=false;try{await service.DeleteAsync(id);}catch(SuitRental.Domain.RuleException){blockedDelete=true;}if(!blockedDelete)throw new Exception("historical outfit deletion was not blocked");
        await service.SaveAsync(new SuitRental.Application.OutfitDraft{Id=id,Name="Changed after booking",PricingMode=SuitRental.Domain.OutfitPricingMode.Fixed,FixedPrice=250m,Components=[new(products[1].Id,true,0)]},null);
        Authorization.SignOut(); var blockedAuth=false;try{await service.SetActiveAsync(id,true);}catch(SuitRental.Domain.RuleException){blockedAuth=true;}if(!blockedAuth)throw new Exception("unauthorized outfit write allowed");Authorization.SignIn(new SuitRental.Domain.Employee{IsOwner=true});
        await using var check=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        if(await Scalar(check,"SELECT count(*) FROM ReadyMadeOutfitComponent WHERE OutfitId=1")!="1" || await Scalar(check,"SELECT RentalPrice FROM Product WHERE Code='OUT-1'")!="150" || await Scalar(check,"SELECT Price FROM BookingItem WHERE Id=1")!="175" || await Scalar(check,"SELECT OutfitNameSnapshot FROM BookingItem WHERE Id=1")!="Fixed")throw new Exception("component, product, or historical booking data changed");
        await CheckIntegrity(check);
    }
}

