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
        await Scenario("V1 through V5 upgrade and data preservation", () => UpgradeAsync(1));
        await Scenario("V2 through V5 upgrade and data preservation", () => UpgradeAsync(2));
        await Scenario("V3 to V5 booking snapshot upgrade and data preservation", () => UpgradeV3Async());
        await Scenario("V4 to V5 quantity and damage upgrade preserves booking values", () => UpgradeV4Async());
        await Scenario("version 0 legacy database upgrades with the new damage table", () => UpgradeVersionZeroAsync());
        await Scenario("repeat initialization", () => RepeatAsync());
        await Scenario("failed migration rolls back and retries", () => RollbackRetryAsync());
        await Scenario("backup validates, preserves data, and restore retains safety copy", () => BackupRestoreAsync());
        await Scenario("booking outfit and product snapshots survive reload and restore", () => BookingSnapshotPersistenceAsync());
        await Scenario("booking save integrates compositions atomically and preserves history on edit", () => BookingCompositionSaveAsync());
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
        if (await Scalar(db,"PRAGMA user_version") != DatabaseInitializer.SchemaVersion.ToString()) throw new Exception("schema version is not current");
        foreach(var table in new[]{"Product","Customer","Booking","BookingItem","Payment","Employees","ReadyMadeOutfit","ReadyMadeOutfitComponent","BookingOutfitSnapshot","BookingOutfitComponentSnapshot","DamagedItem","Stocktake","StocktakeItem"})
            if(await Scalar(db,$"SELECT count(*) FROM sqlite_master WHERE type='table' AND name='{table}'") != "1") throw new Exception($"missing {table}");
        foreach(var col in new[]{"OutfitIdSnapshot","OutfitNameSnapshot","PricingSnapshot"})
            if(await Scalar(db,$"SELECT count(*) FROM pragma_table_info('BookingItem') WHERE name='{col}'") != "1") throw new Exception($"missing {col}");
        foreach(var col in new[]{"ProductNameSnapshot","ProductCodeSnapshot","ProductCategorySnapshot","ProductKindSnapshot","ProductSizeSnapshot","ProductColorSnapshot","RentalPriceSnapshot","IsAdditionalProductSnapshot"})
            if(await Scalar(db,$"SELECT count(*) FROM pragma_table_info('BookingItem') WHERE name='{col}'") != "1") throw new Exception($"missing {col}");
        if(await Scalar(db,"SELECT count(*) FROM pragma_table_info('BookingItem') WHERE name='Quantity'")!="1") throw new Exception("missing BookingItem.Quantity");
        if(await Scalar(db,"SELECT count(*) FROM pragma_table_info('BookingOutfitSnapshot') WHERE name='Units'")!="1") throw new Exception("missing outfit units");
    }
    private static async Task FreshAsync()
    {
        var root=TempRoot(); await using var p=await Start(root); await using var db=await p.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(); await CheckIntegrity(db);
    }
    private static async Task PrepareHistorical(string root,int version)
    {
        await using var p=await Start(root); await using var db=await p.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        if(version==1) await Exec(db,"ALTER TABLE Employees RENAME TO Employee;");
        await Exec(db,"DROP TABLE BookingOutfitComponentSnapshot; DROP TABLE BookingOutfitSnapshot; ALTER TABLE BookingItem DROP COLUMN ProductNameSnapshot; ALTER TABLE BookingItem DROP COLUMN ProductCodeSnapshot; ALTER TABLE BookingItem DROP COLUMN ProductCategorySnapshot; ALTER TABLE BookingItem DROP COLUMN ProductKindSnapshot; ALTER TABLE BookingItem DROP COLUMN ProductSizeSnapshot; ALTER TABLE BookingItem DROP COLUMN ProductColorSnapshot; ALTER TABLE BookingItem DROP COLUMN RentalPriceSnapshot; ALTER TABLE BookingItem DROP COLUMN IsAdditionalProductSnapshot; ALTER TABLE BookingItem DROP COLUMN OutfitIdSnapshot; ALTER TABLE BookingItem DROP COLUMN OutfitNameSnapshot; ALTER TABLE BookingItem DROP COLUMN PricingSnapshot; DROP TABLE ReadyMadeOutfitComponent; DROP TABLE ReadyMadeOutfit;");
        await Exec(db,$"PRAGMA user_version={version};");
        await Exec(db,"INSERT INTO Product (Kind,Code,Name,Category,Model,Size,Color,RentalPrice,SalePrice,PurchaseCost,Quantity,Condition,Care,Notes,ImageFile,IsArchived,IsSample,CreatedAt) VALUES (0,'MIG-1','Migration Suit','Classic','','M','','123.45','0','0',1,1,0,'',NULL,0,0,'2025-01-01'); INSERT INTO Customer (FullName,Phone,Address,Notes,CreatedAt,IsSample) VALUES ('Migration Customer','01012345678','A','','2025-01-01',0); INSERT INTO Booking (CustomerId,CreatedAt,PickupDate,ReturnDate,Status,Discount,ExtraCharges,ExtraChargesNote,Notes,CancelReason,IsSample) VALUES (1,'2025-01-01','2025-02-01','2025-02-02',0,'0','0','','','','0'); INSERT INTO BookingItem (BookingId,ProductId,Price,Notes) VALUES (1,1,'123.45','snapshot'); INSERT INTO Payment (BookingId,PaidAt,Kind,Method,Amount,Note) VALUES (1,'2025-01-01',0,0,'12.34','deposit');");
    }
    private static async Task UpgradeAsync(int version)
    {
        var root=TempRoot(); await PrepareHistorical(root,version); await using var p=await Start(root); await using var db=await p.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        if(await Scalar(db,"SELECT count(*) FROM Customer WHERE FullName='Migration Customer'")!="1" || await Scalar(db,"SELECT Price FROM BookingItem WHERE Id=1")!="123.45" || await Scalar(db,"SELECT Amount FROM Payment WHERE Id=1")!="12.34") throw new Exception("data changed");
        if(await Scalar(db,"SELECT StockDeducted FROM Booking WHERE Id=1")!="0" || await Scalar(db,"SELECT Quantity FROM Product WHERE Id=1")!="1") throw new Exception("historical booking was retroactively deducted");
        if(await Scalar(db,"SELECT ProductNameSnapshot FROM BookingItem WHERE Id=1")!="" || await Scalar(db,"SELECT RentalPriceSnapshot FROM BookingItem WHERE Id=1")!="0") throw new Exception("legacy snapshot defaults were not applied");
        await CheckIntegrity(db);
    }
    private static async Task UpgradeV3Async()
    {
        var root=TempRoot(); await using(var p=await Start(root)){}
        using(var provider=new ServiceCollection().AddSuitRentalCore(new AppPaths(root)).BuildServiceProvider())
        await using(var db=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            await Exec(db,"DROP TABLE BookingOutfitComponentSnapshot; DROP TABLE BookingOutfitSnapshot;");
            foreach(var col in new[]{"ProductNameSnapshot","ProductCodeSnapshot","ProductCategorySnapshot","ProductKindSnapshot","ProductSizeSnapshot","ProductColorSnapshot","RentalPriceSnapshot","IsAdditionalProductSnapshot"})
                await Exec(db,$"ALTER TABLE BookingItem DROP COLUMN {col};");
            await Exec(db,"INSERT INTO Product (Kind,Code,Name,Category,Model,Size,Color,RentalPrice,SalePrice,PurchaseCost,Quantity,Condition,Care,Notes,ImageFile,IsArchived,IsSample,CreatedAt) VALUES (0,'V3-1','V3 Suit','Classic','','M','Blue','123.45','0','0',1,1,0,'',NULL,0,0,'2025-01-01'); INSERT INTO Customer (FullName,Phone,Address,Notes,CreatedAt,IsSample) VALUES ('V3 Customer','01234567890','A','','2025-01-01',0); INSERT INTO Booking (CustomerId,CreatedAt,PickupDate,ReturnDate,Status,Discount,ExtraCharges,ExtraChargesNote,Notes,CancelReason,IsSample) VALUES (1,'2025-01-01','2025-02-01','2025-02-02',0,'0','0','','','','0'); INSERT INTO BookingItem (BookingId,ProductId,Price,Notes,OutfitIdSnapshot,OutfitNameSnapshot,PricingSnapshot) VALUES (1,1,'123.45','V3 history',NULL,'',''); INSERT INTO Payment (BookingId,PaidAt,Kind,Method,Amount,Note) VALUES (1,'2025-01-01',0,0,'12.34','deposit');");
            await Exec(db,"PRAGMA user_version=3;");
        }
        await using var upgraded=await Start(root);
        await using var check=await upgraded.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        if(await Scalar(check,"SELECT Price FROM BookingItem WHERE Id=1")!="123.45" || await Scalar(check,"SELECT Amount FROM Payment WHERE Id=1")!="12.34") throw new Exception("V3 booking/payment data changed");
        if(await Scalar(check,"SELECT ProductNameSnapshot FROM BookingItem WHERE Id=1")!="" || await Scalar(check,"SELECT IsAdditionalProductSnapshot FROM BookingItem WHERE Id=1")!="0") throw new Exception("V3 safe defaults missing");
        await CheckIntegrity(check);
    }
    private static async Task UpgradeVersionZeroAsync()
    {
        var root=TempRoot(); await using(var p=await Start(root)){}
        using(var provider=new ServiceCollection().AddSuitRentalCore(new AppPaths(root)).BuildServiceProvider())
        await using(var db=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            await Exec(db,"DROP TABLE DamagedItem; ALTER TABLE BookingItem DROP COLUMN Quantity; ALTER TABLE BookingOutfitSnapshot DROP COLUMN Units; PRAGMA user_version=0;");
        }
        await using var upgraded=await Start(root);
        await using var check=await upgraded.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        await CheckIntegrity(check);
    }
    private static async Task UpgradeV4Async()
    {
        var root=TempRoot(); await using(var p=await Start(root)){}
        using(var provider=new ServiceCollection().AddSuitRentalCore(new AppPaths(root)).BuildServiceProvider())
        await using(var db=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            await Exec(db,"INSERT INTO Product (Kind,Code,Name,Category,Model,Size,Color,RentalPrice,SalePrice,PurchaseCost,Quantity,Condition,Care,Notes,ImageFile,IsArchived,IsSample,CreatedAt) VALUES (0,'V4-1','V4 Suit','Classic','','M','Black','123.45','0','0',4,1,0,'',NULL,0,0,'2025-01-01'); INSERT INTO Customer (FullName,Phone,Address,Notes,CreatedAt,IsSample) VALUES ('V4 Customer','01234567891','A','','2025-01-01',0); INSERT INTO Booking (CustomerId,CreatedAt,PickupDate,ReturnDate,Status,Discount,ExtraCharges,ExtraChargesNote,Notes,CancelReason,IsSample) VALUES (1,'2025-01-01','2025-02-01','2025-02-02',0,'0','0','','','','0'); INSERT INTO BookingItem (BookingId,ProductId,Price,Notes,OutfitIdSnapshot,OutfitNameSnapshot,PricingSnapshot,ProductNameSnapshot,ProductCodeSnapshot,ProductCategorySnapshot,ProductKindSnapshot,ProductSizeSnapshot,ProductColorSnapshot,RentalPriceSnapshot,IsAdditionalProductSnapshot) VALUES (1,1,'123.45','V4 history',NULL,'','', 'V4 Suit','V4-1','Classic',0,'M','Black','123.45',0); DROP TABLE DamagedItem; ALTER TABLE BookingItem DROP COLUMN Quantity; ALTER TABLE BookingOutfitSnapshot DROP COLUMN Units; PRAGMA user_version=4;");
        }
        await using var upgraded=await Start(root);
        await using var check=await upgraded.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        if(await Scalar(check,"SELECT Quantity FROM BookingItem WHERE Id=1")!="1" || await Scalar(check,"SELECT Price FROM BookingItem WHERE Id=1")!="123.45" || await Scalar(check,"SELECT ProductNameSnapshot FROM BookingItem WHERE Id=1")!="V4 Suit") throw new Exception("V4 booking history or safe quantity default changed");
        await CheckIntegrity(check);
    }
    private static async Task RepeatAsync()
    {
        var root=TempRoot(); await using(var p=await Start(root)){} await using(var p=await Start(root)){} await using var p3=await Start(root); await using var db=await p3.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(); await CheckIntegrity(db);
    }
    private static async Task RollbackRetryAsync()
    {
        var root=TempRoot(); await using(var p=await Start(root)){}
        using(var dbp=new ServiceCollection().AddSuitRentalCore(new AppPaths(root)).BuildServiceProvider())
        {
            await using var db=await dbp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
            await Exec(db,"DROP TABLE BookingOutfitComponentSnapshot; DROP TABLE BookingOutfitSnapshot; ALTER TABLE BookingItem DROP COLUMN ProductNameSnapshot; ALTER TABLE BookingItem DROP COLUMN ProductCodeSnapshot; ALTER TABLE BookingItem DROP COLUMN ProductCategorySnapshot; ALTER TABLE BookingItem DROP COLUMN ProductKindSnapshot; ALTER TABLE BookingItem DROP COLUMN ProductSizeSnapshot; ALTER TABLE BookingItem DROP COLUMN ProductColorSnapshot; ALTER TABLE BookingItem DROP COLUMN RentalPriceSnapshot; ALTER TABLE BookingItem DROP COLUMN IsAdditionalProductSnapshot; INSERT INTO Product (Kind,Code,Name,Category,Model,Size,Color,RentalPrice,SalePrice,PurchaseCost,Quantity,Condition,Care,Notes,ImageFile,IsArchived,IsSample,CreatedAt) VALUES (0,'ROLL-1','Rollback Suit','Classic','','M','','99','0','0',1,1,0,'',NULL,0,0,'2025-01-01'); INSERT INTO Customer (FullName,Phone,Address,Notes,CreatedAt,IsSample) VALUES ('Rollback Customer','01444445555','A','','2025-01-01',0); INSERT INTO Booking (CustomerId,CreatedAt,PickupDate,ReturnDate,Status,Discount,ExtraCharges,ExtraChargesNote,Notes,CancelReason,IsSample) VALUES (1,'2025-01-01','2025-02-01','2025-02-02',0,'0','0','','','','0'); INSERT INTO BookingItem (BookingId,ProductId,Price,Notes,OutfitIdSnapshot,OutfitNameSnapshot,PricingSnapshot) VALUES (1,1,'99','rollback history',NULL,'',''); INSERT INTO Payment (BookingId,PaidAt,Kind,Method,Amount,Note) VALUES (1,'2025-01-01',0,0,'10','deposit'); CREATE TABLE BookingOutfitSnapshot (Id INTEGER PRIMARY KEY);");
            await Exec(db,"PRAGMA user_version=3;");
        }
        var failed=false; try { await using var p=await Start(root); } catch { failed=true; }
        if(!failed) throw new Exception("expected forced failure");
        using(var p=new ServiceCollection().AddSuitRentalCore(new AppPaths(root)).BuildServiceProvider())
        {
            await using var db=await p.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
            if(await Scalar(db,"PRAGMA user_version")!="3" || await Scalar(db,"SELECT Price FROM BookingItem WHERE Id=1")!="99" || await Scalar(db,"SELECT Amount FROM Payment WHERE Id=1")!="10" || await Scalar(db,"SELECT count(*) FROM pragma_table_info('BookingItem') WHERE name='ProductNameSnapshot'")!="0") throw new Exception("failed migration changed existing data/schema");
            await Exec(db,"DROP TABLE BookingOutfitSnapshot;");
        }
        await using var retry=await Start(root); await using var final=await retry.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        if(await Scalar(final,"SELECT Price FROM BookingItem WHERE Id=1")!="99" || await Scalar(final,"SELECT Amount FROM Payment WHERE Id=1")!="10") throw new Exception("retry did not preserve existing booking/payment data");
        await CheckIntegrity(final);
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
    private static async Task BookingSnapshotPersistenceAsync()
    {
        var root=TempRoot();
        await using var provider=await Start(root);
        Authorization.SignIn(new SuitRental.Domain.Employee { IsOwner=true, IsActive=true });
        var factory=provider.GetRequiredService<IDbContextFactory<AppDbContext>>();
        int customerId, outfitId, originalId, replacementId, additionalId, replacementItemId;
        int requiredComponentId, optionalComponentId;
        await using(var db=await factory.CreateDbContextAsync())
        {
            var original=new SuitRental.Domain.Product { Code="SNAP-O",Name="Original Shirt",Category="Shirt",Size="M",Color="White",RentalPrice=100m };
            var optional=new SuitRental.Domain.Product { Code="SNAP-T",Name="Original Tie",Category="Tie",Size="One",Color="Red",RentalPrice=80m };
            var replacement=new SuitRental.Domain.Product { Code="SNAP-R",Name="Replacement Shirt",Category="Shirt",Size="L",Color="Blue",RentalPrice=150m };
            var additional=new SuitRental.Domain.Product { Code="SNAP-A",Name="Extra Vest",Category="Vest",Size="M",Color="Black",RentalPrice=120m };
            var customer=new SuitRental.Domain.Customer { FullName="Snapshot Customer",Phone="01033334444" };
            db.AddRange(original,optional,replacement,additional,customer);
            await db.SaveChangesAsync();
            customerId=customer.Id; originalId=original.Id; replacementId=replacement.Id; additionalId=additional.Id;
            var outfit=new SuitRental.Domain.ReadyMadeOutfit { Name="Snapshot Outfit",PricingMode=SuitRental.Domain.OutfitPricingMode.Fixed,FixedPrice=1500m };
            db.Add(outfit); await db.SaveChangesAsync(); outfitId=outfit.Id;
            var required=new SuitRental.Domain.ReadyMadeOutfitComponent { OutfitId=outfitId,ProductId=originalId,IsRequired=true,DisplayOrder=0 };
            var optionalComponent=new SuitRental.Domain.ReadyMadeOutfitComponent { OutfitId=outfitId,ProductId=optional.Id,IsRequired=false,DisplayOrder=1 };
            db.AddRange(required,optionalComponent); await db.SaveChangesAsync();
            requiredComponentId=required.Id; optionalComponentId=optionalComponent.Id;
            var booking=new SuitRental.Domain.Booking { CustomerId=customerId,CreatedAt=DateTime.Now,PickupDate=DateOnly.FromDateTime(DateTime.Today),ReturnDate=DateOnly.FromDateTime(DateTime.Today.AddDays(2)) };
            db.Add(booking); await db.SaveChangesAsync();
            var replacementItem=new SuitRental.Domain.BookingItem { BookingId=booking.Id,Price=150m };
            BookingSnapshotFactory.ApplyProductSnapshot(replacementItem,new(replacementId,replacement.Code,replacement.Name,replacement.RentalPrice,replacement.Category,replacement.Kind,replacement.Size,replacement.Color),false);
            replacementItem.OutfitIdSnapshot=outfitId; replacementItem.OutfitNameSnapshot="Snapshot Outfit";
            var additionalItem=new SuitRental.Domain.BookingItem { BookingId=booking.Id,Price=120m };
            BookingSnapshotFactory.ApplyProductSnapshot(additionalItem,new(additionalId,additional.Code,additional.Name,additional.RentalPrice,additional.Category,additional.Kind,additional.Size,additional.Color),true);
            additionalItem.OutfitIdSnapshot=outfitId; additionalItem.OutfitNameSnapshot="Snapshot Outfit";
            db.AddRange(replacementItem,additionalItem); await db.SaveChangesAsync(); replacementItemId=replacementItem.Id;

            var composition=new BookingComposition
            {
                OutfitId=outfitId,OutfitName="Snapshot Outfit",PricingMode=SuitRental.Domain.OutfitPricingMode.Fixed,OriginalConfiguredPrice=1500m,
                OriginalComponents=[
                    new(requiredComponentId,new(originalId,original.Code,original.Name,100m,original.Category,original.Kind,original.Size,original.Color),true),
                    new(optionalComponentId,new(optional.Id,optional.Code,optional.Name,80m,optional.Category,optional.Kind,optional.Size,optional.Color),false)
                ],
                Replacements=[new(requiredComponentId,new(replacementId,replacement.Code,replacement.Name,150m,replacement.Category,replacement.Kind,replacement.Size,replacement.Color))],
                RemovedOptionalComponentIds=[optionalComponentId],
                AdditionalProducts=[new(new(additionalId,additional.Code,additional.Name,120m,additional.Category,additional.Kind,additional.Size,additional.Color))]
            };
            var outfitSnapshot=BookingSnapshotFactory.CreateOutfitSnapshot(composition);
            outfitSnapshot.BookingId=booking.Id;
            outfitSnapshot.Components.Single(c=>c.ComponentIdSnapshot==requiredComponentId).BookingItemId=replacementItemId;
            db.Add(outfitSnapshot); await db.SaveChangesAsync();
            if(outfitSnapshot.FinalPrice!=1590m) throw new Exception("composition total was not captured");
        }

        async Task<(SuitRental.Domain.BookingOutfitSnapshot Outfit, List<SuitRental.Domain.BookingItem> Items)> LoadSnapshots()
        {
            await using var db=await factory.CreateDbContextAsync();
            var booking=db.Set<SuitRental.Domain.Booking>().Single(b=>b.CustomerId==customerId);
            return (booking.OutfitSnapshots.Single(),booking.Items);
        }
        var (savedSnapshot,savedItems)=await LoadSnapshots();
        if(savedSnapshot.OutfitIdSnapshot!=outfitId || savedSnapshot.OutfitNameSnapshot!="Snapshot Outfit" || savedSnapshot.PricingModeSnapshot!=SuitRental.Domain.OutfitPricingMode.Fixed || savedSnapshot.OriginalConfiguredPrice!=1500m || savedSnapshot.FinalPrice!=1590m)
            throw new Exception("outfit snapshot did not reload");
        var replaced=savedSnapshot.Components.Single(c=>c.ComponentIdSnapshot==requiredComponentId);
        var removed=savedSnapshot.Components.Single(c=>c.ComponentIdSnapshot==optionalComponentId);
        if(replaced.Status!=SuitRental.Domain.BookingComponentSnapshotStatus.Replaced || replaced.OriginalProductIdSnapshot!=originalId || replaced.OriginalProductNameSnapshot!="Original Shirt" || replaced.OriginalProductCodeSnapshot!="SNAP-O" || replaced.OriginalProductCategorySnapshot!="Shirt" || replaced.OriginalProductKindSnapshot!=SuitRental.Domain.ProductKind.Rental || replaced.OriginalProductSizeSnapshot!="M" || replaced.OriginalProductColorSnapshot!="White" || replaced.OriginalRentalPriceSnapshot!=100m || !replaced.IsRequiredSnapshot || replaced.ReplacementProductIdSnapshot!=replacementId || replaced.ReplacementProductNameSnapshot!="Replacement Shirt" || replaced.ReplacementProductCodeSnapshot!="SNAP-R" || replaced.ReplacementProductCategorySnapshot!="Shirt" || replaced.ReplacementProductKindSnapshot!=SuitRental.Domain.ProductKind.Rental || replaced.ReplacementProductSizeSnapshot!="L" || replaced.ReplacementProductColorSnapshot!="Blue" || replaced.ReplacementRentalPriceSnapshot!=150m || replaced.BookingItemId!=replacementItemId)
            throw new Exception("original/replacement component history did not reload");
        if(removed.Status!=SuitRental.Domain.BookingComponentSnapshotStatus.Removed || removed.IsRequiredSnapshot || removed.OriginalProductNameSnapshot!="Original Tie" || removed.OriginalProductCodeSnapshot!="SNAP-T" || removed.OriginalProductCategorySnapshot!="Tie" || removed.OriginalProductSizeSnapshot!="One" || removed.OriginalProductColorSnapshot!="Red" || removed.OriginalRentalPriceSnapshot!=80m || removed.ReplacementProductIdSnapshot is not null)
            throw new Exception("removed optional component history did not reload");
        var additionalRow=savedItems.Single(i=>i.ProductId==additionalId);
        if(!additionalRow.IsAdditionalProductSnapshot || additionalRow.ProductNameSnapshot!="Extra Vest" || additionalRow.ProductCodeSnapshot!="SNAP-A" || additionalRow.ProductCategorySnapshot!="Vest" || additionalRow.ProductSizeSnapshot!="M" || additionalRow.ProductColorSnapshot!="Black" || additionalRow.RentalPriceSnapshot!=120m)
            throw new Exception("additional product snapshot did not reload");

        await using(var db=await factory.CreateDbContextAsync())
        {
            var outfit=db.Set<SuitRental.Domain.ReadyMadeOutfit>().Single(o=>o.Id==outfitId);
            outfit.Name="Renamed Outfit"; outfit.FixedPrice=2000m; outfit.IsActive=false;
            var original=db.Set<SuitRental.Domain.Product>().Single(p=>p.Id==originalId);
            original.Name="Renamed Shirt"; original.Code="SNAP-O2"; original.Category="Changed"; original.Size="XL"; original.Color="Green"; original.RentalPrice=999m;
            var replacement=db.Set<SuitRental.Domain.Product>().Single(p=>p.Id==replacementId);
            replacement.Name="Renamed Replacement"; replacement.Code="SNAP-R2"; replacement.RentalPrice=500m;
            await db.SaveChangesAsync();
        }
        var (afterEdits,itemsAfterEdits)=await LoadSnapshots();
        var stableOriginal=afterEdits.Components.Single(c=>c.ComponentIdSnapshot==requiredComponentId);
        var stableReplacement=itemsAfterEdits.Single(i=>i.ProductId==replacementId);
        if(afterEdits.OutfitNameSnapshot!="Snapshot Outfit" || afterEdits.OriginalConfiguredPrice!=1500m || afterEdits.FinalPrice!=1590m || stableOriginal.OriginalProductNameSnapshot!="Original Shirt" || stableOriginal.OriginalProductCodeSnapshot!="SNAP-O" || stableOriginal.OriginalProductCategorySnapshot!="Shirt" || stableOriginal.OriginalProductSizeSnapshot!="M" || stableOriginal.OriginalProductColorSnapshot!="White" || stableOriginal.OriginalRentalPriceSnapshot!=100m || stableReplacement.ProductNameSnapshot!="Replacement Shirt" || stableReplacement.ProductCodeSnapshot!="SNAP-R" || stableReplacement.RentalPriceSnapshot!=150m)
            throw new Exception("historical snapshots changed with current outfit/product edits");
        if(await provider.GetRequiredService<SuitRental.Application.ReadyMadeOutfitService>().GetAsync(outfitId) is not { IsActive:false,Name:"Renamed Outfit" })
            throw new Exception("outfit was not deactivated for history check");

        var backups=provider.GetRequiredService<DatabaseBackupService>();
        var backup=await backups.CreateBackupAsync();
        await using(var db=await factory.CreateDbContextAsync())
        {
            var component=db.Set<SuitRental.Domain.BookingOutfitComponentSnapshot>().Single(c=>c.ComponentIdSnapshot==requiredComponentId);
            component.OriginalProductNameSnapshot="corrupted after backup";
            await db.SaveChangesAsync();
        }
        await backups.RestoreAsync(backup);
        var (afterRestore,restoredItems)=await LoadSnapshots();
        if(afterRestore.Components.Single(c=>c.ComponentIdSnapshot==requiredComponentId).OriginalProductNameSnapshot!="Original Shirt" || restoredItems.Single(i=>i.ProductId==additionalId).ProductNameSnapshot!="Extra Vest" || restoredItems.Single(i=>i.ProductId==additionalId).RentalPriceSnapshot!=120m)
            throw new Exception("backup/restore did not preserve booking snapshots");
        await using var integrity=await factory.CreateDbContextAsync(); await CheckIntegrity(integrity);
    }
    private static async Task BookingCompositionSaveAsync()
    {
        var root=TempRoot(); await using var provider=await Start(root);
        Authorization.SignIn(new SuitRental.Domain.Employee { IsOwner=true, IsActive=true });
        var inventory=provider.GetRequiredService<SuitRental.Application.InventoryService>();
        var customers=provider.GetRequiredService<SuitRental.Application.CustomerService>();
        var outfits=provider.GetRequiredService<SuitRental.Application.ReadyMadeOutfitService>();
        var bookings=provider.GetRequiredService<SuitRental.Application.BookingService>();
        var products=new Dictionary<string,(int Id,string Name,string Code,string Category,decimal Price)>();
        async Task<int> AddProduct(string code,string name,string category,decimal price,int quantity=1)
        {
            var id=await inventory.SaveAsync(new SuitRental.Domain.Product { Code=code,Name=name,Category=category,Size="M",Color="Navy",RentalPrice=price,Quantity=quantity });
            products[code]=(id,name,code,category,price); return id;
        }
        var original=await AddProduct("COM-O","Original Shirt","Shirt",100m);
        var optional=await AddProduct("COM-T","Original Tie","Tie",80m);
        var replacement=await AddProduct("COM-R","Replacement Shirt","Shirt",150m);
        var extra=await AddProduct("COM-X","Extra Vest","Vest",120m);
        var individual=await AddProduct("COM-I","Independent Jacket","Jacket",60m,2);
        var sumA=await AddProduct("SUM-A","Sum Jacket","Jacket",45m,2);
        var sumB=await AddProduct("SUM-B","Sum Trousers","Trousers",55m);
        var customer=await customers.SaveAsync(new SuitRental.Domain.Customer { FullName="Composition Customer",Phone="01055556666" });
        var fixedOutfitId=await outfits.SaveAsync(new SuitRental.Application.OutfitDraft
        {
            Name="Fixed Composition",PricingMode=SuitRental.Domain.OutfitPricingMode.Fixed,FixedPrice=1500m,
            Components=[new(original,true,0),new(optional,false,1)]
        },null);
        var sumOutfitId=await outfits.SaveAsync(new SuitRental.Application.OutfitDraft
        {
            Name="Sum Composition",PricingMode=SuitRental.Domain.OutfitPricingMode.SumOfComponents,
            Components=[new(sumA,true,0),new(sumB,true,1)]
        },null);
        var secondSumOutfitId=await outfits.SaveAsync(new SuitRental.Application.OutfitDraft
        {
            Name="Second Sum Composition",PricingMode=SuitRental.Domain.OutfitPricingMode.SumOfComponents,
            Components=[new(individual,true,0),new(optional,true,1)]
        },null);
        var fixedOutfit=await outfits.GetAsync(fixedOutfitId);
        var sumOutfit=await outfits.GetAsync(sumOutfitId);
        var secondSumOutfit=await outfits.GetAsync(secondSumOutfitId);
        SuitRental.Application.BookingProductSnapshot Snap(string code)
        {
            var p=products[code];
            return new(p.Id,p.Code,p.Name,p.Price,p.Category,SuitRental.Domain.ProductKind.Rental,"M","Navy");
        }
        var fixedComposition=new SuitRental.Application.BookingComposition
        {
            OutfitId=fixedOutfitId,OutfitName=fixedOutfit.Name,PricingMode=SuitRental.Domain.OutfitPricingMode.Fixed,OriginalConfiguredPrice=1500m,
            OriginalComponents=[
                new(fixedOutfit.Components.Single(c=>c.ProductId==original).Id,Snap("COM-O"),true),
                new(fixedOutfit.Components.Single(c=>c.ProductId==optional).Id,Snap("COM-T"),false)
            ],
            Replacements=[new(fixedOutfit.Components.Single(c=>c.ProductId==original).Id,Snap("COM-R"))],
            RemovedOptionalComponentIds=[fixedOutfit.Components.Single(c=>c.ProductId==optional).Id]
        };
        var sumComposition=new SuitRental.Application.BookingComposition
        {
            OutfitId=sumOutfitId,OutfitName=sumOutfit.Name,PricingMode=SuitRental.Domain.OutfitPricingMode.SumOfComponents,OriginalConfiguredPrice=100m,
            OriginalComponents=sumOutfit.Components.Select(c=>new SuitRental.Application.BookingOutfitComponent(c.Id,
                Snap(c.ProductId==sumA?"SUM-A":"SUM-B"),c.IsRequired)).ToList(),
        };
        var secondSumComposition=new SuitRental.Application.BookingComposition
        {
            OutfitId=secondSumOutfitId,OutfitName=secondSumOutfit.Name,PricingMode=SuitRental.Domain.OutfitPricingMode.SumOfComponents,
            OriginalConfiguredPrice=140m,
            OriginalComponents=secondSumOutfit.Components.Select(c=>new SuitRental.Application.BookingOutfitComponent(c.Id,
                Snap(c.ProductId==individual?"COM-I":"COM-T"),c.IsRequired)).ToList()
        };
        var from=DateOnly.FromDateTime(DateTime.Today).AddDays(15);
        var to=from.AddDays(2);
        var fixedBookingId=await bookings.SaveAsync(new SuitRental.Application.BookingDraft
        {
            CustomerId=customer,PickupDate=from,ReturnDate=to,OutfitCompositions=[fixedComposition],
            Lines=[new SuitRental.Application.BookingLine(individual,60m)],Deposit=100m
        });
        var fixedBooking=await bookings.GetAsync(fixedBookingId);
        if(fixedBooking.Total!=1530m || fixedBooking.Collected!=100m || fixedBooking.Items.Count!=2 || fixedBooking.OutfitSnapshots.Count!=1)
            throw new Exception("fixed outfit or independent line totals were not saved");
        var fixedSnapshot=fixedBooking.OutfitSnapshots.Single();
        var replaced=fixedSnapshot.Components.Single(c=>c.Status==SuitRental.Domain.BookingComponentSnapshotStatus.Replaced);
        var removed=fixedSnapshot.Components.Single(c=>c.Status==SuitRental.Domain.BookingComponentSnapshotStatus.Removed);
        if(fixedSnapshot.FinalPrice!=1470m || replaced.BookingItemId is null || fixedBooking.Items.Single(i=>i.Id==replaced.BookingItemId).ProductId!=replacement ||
            removed.BookingItemId is not null ||
            fixedBooking.Items.Single(i=>i.ProductId==individual).IsAdditionalProductSnapshot ||
            fixedBooking.Items.Single(i=>i.ProductId==replacement).ProductNameSnapshot!="Replacement Shirt" ||
            fixedBooking.Items.Single(i=>i.ProductId==replacement).RentalPriceSnapshot!=150m)
            throw new Exception("fixed outfit component links or product snapshots were not saved");

        var retail=await inventory.SaveAsync(new SuitRental.Domain.Product
        {
            Kind=SuitRental.Domain.ProductKind.Retail,Code="COM-RETAIL",Name="Retail Shirt",Category="Shirt",RentalPrice=20m,SalePrice=40m,Quantity=2
        });
        var retailRejected=false;
        try
        {
            await bookings.SaveAsync(new SuitRental.Application.BookingDraft
            {
                CustomerId=customer,PickupDate=from.AddDays(5),ReturnDate=to.AddDays(5),
                Lines=[new SuitRental.Application.BookingLine(retail,20m)]
            });
        }
        catch(SuitRental.Domain.RuleException) { retailRejected=true; }
        if(!retailRejected) throw new Exception("retail product became bookable through composition-aware save");

        var sumBookingId=await bookings.SaveAsync(new SuitRental.Application.BookingDraft
        {
            CustomerId=customer,PickupDate=from.AddDays(10),ReturnDate=to.AddDays(10),OutfitCompositions=[sumComposition,secondSumComposition]
        });
        var sumBooking=await bookings.GetAsync(sumBookingId);
        if(sumBooking.Total!=240m || sumBooking.Items.Count!=4 || sumBooking.OutfitSnapshots.Count!=2 ||
            sumBooking.OutfitSnapshots.Single(s=>s.OutfitIdSnapshot==sumOutfitId).FinalPrice!=100m ||
            sumBooking.OutfitSnapshots.Single(s=>s.OutfitIdSnapshot==secondSumOutfitId).FinalPrice!=140m ||
            sumBooking.Items.Count!=4)
            throw new Exception("multiple sum-of-components outfits were not saved correctly");

        await using(var db=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            var product=db.Set<SuitRental.Domain.Product>().Single(p=>p.Id==replacement);
            product.Name="Renamed Replacement"; product.Code="COM-R2"; product.RentalPrice=500m;
            await db.SaveChangesAsync();
        }
        await outfits.SaveAsync(new SuitRental.Application.OutfitDraft
        {
            Id=fixedOutfitId,Name="Renamed Fixed Outfit",PricingMode=SuitRental.Domain.OutfitPricingMode.Fixed,FixedPrice=2000m,
            Components=[new(extra,true,0)]
        },null);
        await outfits.SetActiveAsync(fixedOutfitId,false);
        var beforeEdit=await bookings.GetAsync(fixedBookingId);
        var preserved=beforeEdit.OutfitSnapshots.Single();
        if(preserved.OutfitNameSnapshot!="Fixed Composition" || preserved.OriginalConfiguredPrice!=1500m || preserved.FinalPrice!=1470m ||
            preserved.Components.Single(c=>c.Status==SuitRental.Domain.BookingComponentSnapshotStatus.Replaced).ReplacementProductNameSnapshot!="Replacement Shirt" ||
            beforeEdit.Items.Single(i=>i.ProductId==replacement).ProductNameSnapshot!="Replacement Shirt" ||
            beforeEdit.Items.Single(i=>i.ProductId==replacement).Product?.Name!="Renamed Replacement" || beforeEdit.Total!=1530m)
            throw new Exception("current product/outfit edits rewrote historical booking values");

        await bookings.SaveAsync(new SuitRental.Application.BookingDraft
        {
            Id=fixedBookingId,CustomerId=customer,PickupDate=from,ReturnDate=to,
            OutfitCompositions=[fixedComposition],Lines=[new SuitRental.Application.BookingLine(individual,60m)]
        });
        var afterEdit=await bookings.GetAsync(fixedBookingId);
        if(afterEdit.OutfitSnapshots.Count!=1 || afterEdit.Items.Count!=2 || afterEdit.Payments.Count!=1 || afterEdit.Total!=1530m ||
            afterEdit.OutfitSnapshots.Single().FinalPrice!=1470m)
            throw new Exception("editing a booking duplicated or overwrote composition history or payments");
        var omittedCompositionRejected=false;
        try { await bookings.SaveAsync(new SuitRental.Application.BookingDraft { Id=fixedBookingId,CustomerId=customer,PickupDate=from,ReturnDate=to,Lines=[new(replacement,150m),new(extra,120m),new(individual,60m)] }); }
        catch(SuitRental.Domain.RuleException) { omittedCompositionRejected=true; }
        if(!omittedCompositionRejected) throw new Exception("legacy edit silently dropped a saved outfit composition");
        var changedCompositionRejected=false;
        var changedFixed=new SuitRental.Application.BookingComposition
        {
            OutfitId=fixedComposition.OutfitId,OutfitName="Changed Composition",PricingMode=fixedComposition.PricingMode,
            OriginalConfiguredPrice=fixedComposition.OriginalConfiguredPrice,OriginalComponents=fixedComposition.OriginalComponents,
            Replacements=fixedComposition.Replacements,RemovedOptionalComponentIds=fixedComposition.RemovedOptionalComponentIds,
            AdditionalProducts=fixedComposition.AdditionalProducts
        };
        try { await bookings.SaveAsync(new SuitRental.Application.BookingDraft { Id=fixedBookingId,CustomerId=customer,PickupDate=from,ReturnDate=to,OutfitCompositions=[changedFixed],Lines=[new(individual,60m)] }); }
        catch(SuitRental.Domain.RuleException) { changedCompositionRejected=true; }
        if(!changedCompositionRejected || (await bookings.GetAsync(fixedBookingId)).OutfitSnapshots.Single().OutfitNameSnapshot!="Fixed Composition")
            throw new Exception("composition edit overwrote immutable history");

        long Count<T>() where T:SuitRental.Domain.Entity
        { using var db=provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext(); return db.Set<T>().LongCount(); }
        var beforeFailureBookings=Count<SuitRental.Domain.Booking>();
        var beforeFailureItems=Count<SuitRental.Domain.BookingItem>();
        var beforeFailureSnapshots=Count<SuitRental.Domain.BookingOutfitSnapshot>();
        await using(var db=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
            await Exec(db,"CREATE TRIGGER FailCompositionSnapshot BEFORE INSERT ON BookingOutfitSnapshot BEGIN SELECT RAISE(ABORT, 'forced snapshot write failure'); END;");
        var saveFailed=false;
        try
        {
            await bookings.SaveAsync(new SuitRental.Application.BookingDraft
            {
                CustomerId=customer,PickupDate=from.AddDays(30),ReturnDate=to.AddDays(30),OutfitCompositions=[sumComposition]
            });
        }
        catch { saveFailed=true; }
        await using(var db=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            await Exec(db,"DROP TRIGGER FailCompositionSnapshot;");
            if(!saveFailed || db.Set<SuitRental.Domain.Booking>().LongCount()!=beforeFailureBookings ||
                db.Set<SuitRental.Domain.BookingItem>().LongCount()!=beforeFailureItems ||
                db.Set<SuitRental.Domain.BookingOutfitSnapshot>().LongCount()!=beforeFailureSnapshots)
                throw new Exception("failed booking save left partial records or was not rejected");
        }
        await using var integrity=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        if(await Scalar(integrity,"SELECT count(*) FROM BookingOutfitSnapshot")!="3" ||
            await Scalar(integrity,"SELECT count(*) FROM BookingItem")!="6")
            throw new Exception("failed booking save left partial items or outfit snapshots");
        await CheckIntegrity(integrity);
    }
    private static async Task OutfitWorkflowAsync()
    {
        var root=TempRoot(); await using var provider=await Start(root); Authorization.SignIn(new SuitRental.Domain.Employee{IsOwner=true});
        await using(var db=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
            await Exec(db,"INSERT INTO Product (Kind,Code,Name,Category,Model,Size,Color,RentalPrice,SalePrice,PurchaseCost,Quantity,Condition,Care,Notes,ImageFile,IsArchived,IsSample,CreatedAt) VALUES (0,'OUT-J','Jacket','Jacket','','M','','150','0','0',1,1,0,'',NULL,0,0,'2025-01-01'),(1,'OUT-S','Shirt','Shirt','','M','','50','100','0',3,1,0,'',NULL,0,0,'2025-01-01'),(1,'OUT-V','Vest','Vest','','M','','75','150','0',2,1,0,'',NULL,0,0,'2025-01-01'),(1,'OUT-T','Tie','Tie','','M','','25','50','0',4,1,0,'',NULL,0,0,'2025-01-01'),(0,'OUT-P','Trousers','Trousers','','M','','125','0','0',1,1,0,'',NULL,0,0,'2025-01-01'),(1,'OUT-H','Shoes','Shoes','','42','','100','200','0',2,1,0,'',NULL,0,0,'2025-01-01'),(1,'OUT-A','Archived','Shirt','','M','','20','30','0',1,1,0,'',NULL,1,0,'2025-01-01'),(1,'OUT-Z','Empty stock','Shirt','','M','','20','30','0',0,1,0,'',NULL,0,0,'2025-01-01');");
        var service=provider.GetRequiredService<SuitRental.Application.ReadyMadeOutfitService>(); var products=await service.SearchProductsAsync();
        var categories=new[]{"Jacket","Shirt","Vest","Tie","Trousers","Shoes"};
        if(products.Count!=6 || products.Any(p=>p.Code is "OUT-A" or "OUT-Z"))throw new Exception("picker did not include all stocked categories or included invalid products");
        foreach(var category in categories) if((await service.SearchProductsAsync(category)).Count!=1)throw new Exception($"category filter failed for {category}");
        if((await service.SearchProductsAsync("OUT-J")).Single().Category!="Jacket" || (await service.SearchProductsAsync("Shoes")).Single().Code!="OUT-H")throw new Exception("inventory search by code/name/category failed");
        var jacket=products.Single(p=>p.Code=="OUT-J"); var shirt=products.Single(p=>p.Code=="OUT-S");
        var allComponents=products.Select((p,i)=>new SuitRental.Application.OutfitComponentInput(p.Id,true,i)).ToList();
        var id=await service.SaveAsync(new SuitRental.Application.OutfitDraft{Name="Starter",PricingMode=SuitRental.Domain.OutfitPricingMode.SumOfComponents,Components=allComponents},null);
        if(id<=0 || (await service.ListAsync()).Single().Price!=525m)throw new Exception("multi-category outfit creation or sum pricing failed");
        await using(var persisted=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync()) if(await Scalar(persisted,"SELECT count(*) FROM ReadyMadeOutfitComponent WHERE OutfitId=1")!="6")throw new Exception("not all inventory categories persisted as outfit components");
        await service.SaveAsync(new SuitRental.Application.OutfitDraft{Id=id,Name="Starter",PricingMode=SuitRental.Domain.OutfitPricingMode.SumOfComponents,Components=[new(shirt.Id,false,0),new(jacket.Id,true,1)]},null);
        await using(var order=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync()) if(await Scalar(order,$"SELECT ProductId FROM ReadyMadeOutfitComponent ORDER BY DisplayOrder LIMIT 1")!=shirt.Id.ToString())throw new Exception("component order was not persisted");
        await service.SaveAsync(new SuitRental.Application.OutfitDraft{Id=id,Name="Fixed",PricingMode=SuitRental.Domain.OutfitPricingMode.Fixed,FixedPrice=175m,IsActive=true,Components=[new(jacket.Id,true,0)]},null);
        var reloaded=await service.GetAsync(id);
        if((await service.ListAsync()).Single().Price!=175m || reloaded.FixedPrice!=175m || reloaded.PricingMode!=SuitRental.Domain.OutfitPricingMode.Fixed)throw new Exception("fixed price/edit/reload failed");
        await service.SetActiveAsync(id,false); if((await service.ListAsync(active:true)).Count!=0 || (await service.ListAsync(active:false)).Count!=1)throw new Exception("activation filter failed");
        var rejected=0;
        foreach(var draft in new[]{new SuitRental.Application.OutfitDraft{Name=" ",Components=[new(products[0].Id,true,0)]},new SuitRental.Application.OutfitDraft{Name="No components"},new SuitRental.Application.OutfitDraft{Name="Duplicate",Components=[new(products[0].Id,true,0),new(products[0].Id,false,1)]},new SuitRental.Application.OutfitDraft{Name="Bad product",Components=[new(99999,true,0)]},new SuitRental.Application.OutfitDraft{Name="Bad fixed",PricingMode=SuitRental.Domain.OutfitPricingMode.Fixed,FixedPrice=0,Components=[new(products[0].Id,true,0)]}})
            try{await service.SaveAsync(draft,null);}catch(SuitRental.Domain.RuleException){rejected++;}
        if(rejected!=5)throw new Exception("configuration validation failed");
        await using(var db=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync()) await Exec(db,$"INSERT INTO Customer (FullName,Phone,Address,Notes,CreatedAt,IsSample) VALUES ('Outfit History','01999999999','','','2025-01-01',0); INSERT INTO Booking (CustomerId,CreatedAt,PickupDate,ReturnDate,Status,Discount,ExtraCharges,ExtraChargesNote,Notes,CancelReason,IsSample) VALUES (1,'2025-01-01','2025-02-01','2025-02-02',0,'0','0','','','','0'); INSERT INTO BookingItem (BookingId,ProductId,Price,Notes,OutfitIdSnapshot,OutfitNameSnapshot,PricingSnapshot) VALUES (1,{jacket.Id},'175','',1,'Fixed','fixed:175');");
        var blockedDelete=false;try{await service.DeleteAsync(id);}catch(SuitRental.Domain.RuleException){blockedDelete=true;}if(!blockedDelete)throw new Exception("historical outfit deletion was not blocked");
        await service.SaveAsync(new SuitRental.Application.OutfitDraft{Id=id,Name="Changed after booking",PricingMode=SuitRental.Domain.OutfitPricingMode.Fixed,FixedPrice=250m,Components=[new(shirt.Id,true,0)]},null);
        Authorization.SignOut(); var blockedAuth=false;try{await service.SetActiveAsync(id,true);}catch(SuitRental.Domain.RuleException){blockedAuth=true;}if(!blockedAuth)throw new Exception("unauthorized outfit write allowed");Authorization.SignIn(new SuitRental.Domain.Employee{IsOwner=true});
        await using var check=await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        if(await Scalar(check,"SELECT count(*) FROM ReadyMadeOutfitComponent WHERE OutfitId=1")!="1" || await Scalar(check,"SELECT RentalPrice FROM Product WHERE Code='OUT-J'")!="150" || await Scalar(check,"SELECT Price FROM BookingItem WHERE Id=1")!="175" || await Scalar(check,"SELECT OutfitNameSnapshot FROM BookingItem WHERE Id=1")!="Fixed")throw new Exception("component, product, or historical booking data changed");
        await CheckIntegrity(check);
    }
}

