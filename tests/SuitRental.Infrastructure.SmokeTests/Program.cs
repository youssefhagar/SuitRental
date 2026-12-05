// End-to-end check against a real SQLite file in a temporary folder.
// Each "session" builds fresh services, which is what restarting the application does.
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using SuitRental.Application;
using SuitRental.Domain;
using SuitRental.Infrastructure;

var upgradeExisting = args.Length == 2 && args[0] == "--upgrade-existing";
var root = upgradeExisting ? Path.GetFullPath(args[1]) : Path.Combine(Path.GetTempPath(), "SuitRentalSmoke-" + Guid.NewGuid().ToString("N"));

async Task<ServiceProvider> Start()
{
    var provider = new ServiceCollection().AddSuitRentalCore(new AppPaths(root)).BuildServiceProvider();
    await provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
    var employees=provider.GetRequiredService<EmployeeService>();
    if (!await employees.HasOwnerAsync()) await employees.CreateOwnerAsync("Owner", "owner", "owner-password-123");
    Authorization.SignIn((await employees.SignInAsync("owner", "owner-password-123"))!);
    Check(Authorization.Allows("PermissionAddedInFuture") && Authorization.Allows("ManageOutfits") && Authorization.Allows("CreateBooking"), "owner centrally bypasses existing and future permissions");
    Authorization.SignIn(new Employee { Id = 900, IsOwner = false, IsActive = true, PermissionsJson = "[]" });
    Check(!Authorization.Allows("PermissionAddedInFuture") && !Authorization.Allows("ManageOutfits"), "admin or employee without permissions is denied");
    Authorization.SignOut();
    Check(!Authorization.Allows("PermissionAddedInFuture"), "unauthenticated principal is denied");
    Authorization.SignIn((await employees.SignInAsync("owner", "owner-password-123"))!);
    return provider;
}

void Check(bool ok, string what)
{
    if (!ok) throw new Exception("FAILED: " + what);
    Console.WriteLine("  ok    " + what);
}

try
{
    await MigrationVerification.RunAsync();
    if (upgradeExisting)
    {
        await using var upgraded = await Start();
        await using var db = await upgraded.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        await db.Database.OpenConnectionAsync();
        using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='Employees';";
            Check(Convert.ToInt32(await command.ExecuteScalarAsync()) == 1, "canonical Employees table exists after v1 upgrade");
            command.CommandText = "PRAGMA user_version;";
            Check(Convert.ToInt32(await command.ExecuteScalarAsync()) == DatabaseInitializer.SchemaVersion, "database version advanced after upgrade");
        }
        var employees=upgraded.GetRequiredService<EmployeeService>();
        var owner=await employees.SignInAsync("owner","owner-password-123");
        Check(owner is { IsOwner: true, IsActive: true }, "first-run owner creation and login work after upgrade");
        var customers=await upgraded.GetRequiredService<CustomerService>().ListAsync();
        var bookings=await upgraded.GetRequiredService<BookingService>().ListAsync();
        var products=await upgraded.GetRequiredService<InventoryService>().ListAsync();
        Check(customers.Count==5 && bookings.Count==5 && products.Count==12,"existing customers, bookings, and inventory are preserved");
        Check(bookings.Sum(b=>b.Payments.Count)==4,"existing payment rows are preserved");
        Console.WriteLine("Existing v1 database upgrade passed.");
        return 0;
    }

    var today = DateOnly.FromDateTime(DateTime.Now);
    // The smallest PNG header is enough for the type check.
    var picture = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
    File.WriteAllBytes(picture, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 });

    int suit, customer, booking;
    await using (var app = await Start())
    {
        var inventory = app.GetRequiredService<InventoryService>();
        var customers = app.GetRequiredService<CustomerService>();
        var bookings = app.GetRequiredService<BookingService>();
        var salesService = app.GetRequiredService<SalesService>();
        var zeroSales = await salesService.PeriodTotalsAsync(today);
        Check(zeroSales.Today == 0m && zeroSales.Month == 0m, "sales period aggregate query handles empty data");

        suit = await inventory.SaveAsync(new Product { Code = "T-1", Name = "Ø¨Ø¯Ù„Ø© Ø§Ø®ØªØ¨Ø§Ø±", Category = "ÙƒÙ„Ø§Ø³ÙŠÙƒ", RentalPrice = 500.25m }, picture);
        Check(suit > 0, "product saved with an id");
        var outfits = app.GetRequiredService<ReadyMadeOutfitService>();
        await outfits.SaveAsync(new OutfitDraft { Name = "Pagination outfit", PricingMode = OutfitPricingMode.SumOfComponents,
            Components = [new OutfitComponentInput(suit, true, 0)] }, null);
        var outfitPage = await outfits.ListPageAsync("Pagination", true, 1, 25);
        Check(outfitPage.TotalItems == 1 && outfitPage.Items.Single().Price == 500.25m,
            "ready-made outfit search, price projection, and paging execute in SQLite");
        await app.GetRequiredService<IDataStore>().WriteAsync(s =>
        {
            for (var i = 0; i < 26; i++) s.Add(new Product
            {
                Code = $"PICKER-ITEM-{i:00}", Name = $"Picker item {i:00}", Category = "Picker",
                RentalPrice = 1, Quantity = 1, Kind = ProductKind.Rental
            });
            return true;
        });
        var pickerFirst = await outfits.SearchProductsPageAsync("PICKER-ITEM", "Picker", 1);
        var pickerLast = await outfits.SearchProductsPageAsync("PICKER-ITEM", "Picker", 2);
        Check(pickerFirst.TotalItems == 26 && pickerFirst.Items.Count == 25 && pickerLast.Items.Count == 1,
            "ready-made outfit component picker filters and pages eligible products in SQLite");
        var pageInventory = new[]
        {
            await inventory.SaveAsync(new Product { Code = "PAGE-B", Name = "Page Beta", Category = "Test", RentalPrice = 1 }),
            await inventory.SaveAsync(new Product { Code = "PAGE-A", Name = "Page Alpha", Category = "Test", RentalPrice = 1 })
        };
        var page = await app.GetRequiredService<IDataStore>().ReadPageAsync(s => s.Query<Product>()
            .Where(p => p.Code.StartsWith("PAGE-"))
            .OrderBy(p => p.Name).ThenBy(p => p.Id), 1, 1);
        var lastPage = await app.GetRequiredService<IDataStore>().ReadPageAsync(s => s.Query<Product>()
            .Where(p => p.Code.StartsWith("PAGE-"))
            .OrderBy(p => p.Name).ThenBy(p => p.Id), 2, 1);
        Check(page.TotalItems == 2 && page.Items.Single().Code == "PAGE-A" && lastPage.Items.Single().Code == "PAGE-B",
            "SQLite query filters, counts, sorts, skips, and fetches pages asynchronously");
        var emptyPage = await app.GetRequiredService<IDataStore>().ReadPageAsync(s => s.Query<Product>().Where(p => p.Code == "missing"), 1, 25);
        Check(emptyPage.TotalItems == 0 && emptyPage.Items.Count == 0, "SQLite pagination returns an empty page without loading rows");
        foreach (var id in pageInventory) await inventory.RemoveAsync(id);
        var inventoryPage = await inventory.ListPageAsync("T-1", null, null, null, false,
            InventoryAvailabilityFilter.Any, today, today.AddDays(1), 1, today, 1, 25);
        Check(inventoryPage.TotalItems == 1 && inventoryPage.Items.Single().Product.Id == suit,
            "inventory search and SQL page projection preserve product status");
        var availableOnDates = await inventory.ListPageAsync("T-1", null, null, null, false,
            InventoryAvailabilityFilter.ForDates, today, today.AddDays(1), 1, today, 1, 25);
        Check(availableOnDates.TotalItems == 1 && availableOnDates.Items.Single().Product.Id == suit,
            "inventory date availability is filtered before pagination in SQLite");
        customer = await customers.SaveAsync(new Customer { FullName = "Ø¹Ù…ÙŠÙ„ Ø§Ø®ØªØ¨Ø§Ø±", Phone = "01099999999" }, new Measurement { Chest = 101.5m });
        var customersPage = await customers.ListPageAsync("01099999999", 1, 25);
        Check(customersPage.TotalItems == 1 && customersPage.Items.Single().Customer.Id == customer, "customer SQL filter, aggregate projection, and paging work");
        await customers.SaveAsync(new Customer { FullName = "أحمد اختبار", Phone = "01099999998" });
        var normalizedArabicSearch = await customers.ListPageAsync("احمد", 1, 25);
        Check(normalizedArabicSearch.TotalItems == 1 && normalizedArabicSearch.Items.Single().Customer.FullName.Contains("أحمد"),
            "database search preserves Arabic letter folding");
        await app.GetRequiredService<IDataStore>().WriteAsync(s =>
        {
            var sale = new Sale { CustomerId = customer, SoldAt = DateTime.Now, CustomerName = "Paged customer", Notes = "SQL page test" };
            sale.Items.Add(new SaleItem { ProductId = suit, Quantity = 1, UnitPrice = 10m });
            s.Add(sale);
            return true;
        });
        var salesPage = await salesService.ListPageAsync("Paged", 1, 25);
        Check(salesPage.TotalItems == 1 && salesPage.Items.Single().CustomerName == "Paged customer",
            "sales search and paging execute in SQLite");
        var customerSales = await customers.SalesHistoryPageAsync(customer, 1, 25);
        Check(customerSales.TotalItems == 1 && customerSales.Items.Single().CustomerName == "Paged customer",
            "customer purchase history is retrieved as a database page");
        var salesTotals = await salesService.PeriodTotalsAsync(today);
        Check(salesTotals.Today == 10m && salesTotals.Month == 10m, "sales period totals include all current-month rows");
        booking = await bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = today, ReturnDate = today.AddDays(2),
            Lines = { new BookingLine(suit, 500.25m) }, Deposit = 100 });
        await bookings.AddPaymentAsync(booking, 50, PaymentKind.Payment, PaymentMethod.Cash);
        var bookingPage = await bookings.ListPageAsync(BookingListFilter.Active, "01099999999", today, 1, 25);
        Check(bookingPage.TotalItems == 1 && bookingPage.Items.Single().Id == booking,
            "booking search, status filtering, and paging execute in SQLite");
        var customerBookings = await customers.BookingHistoryPageAsync(customer, 1, 25);
        Check(customerBookings.TotalItems == 1 && customerBookings.Items.Single().Id == booking,
            "customer booking history is retrieved as a database page");
        await customers.SaveAsync(new Customer { Id = customer, FullName = "Ø¹Ù…ÙŠÙ„ Ø§Ø®ØªØ¨Ø§Ø±", Phone = "01099999999" },
            new Measurement { Chest = 102.5m });
        var oldMeasurements = await customers.MeasurementHistoryPageAsync(customer, 1, 25);
        Check(oldMeasurements.TotalItems == 1 && oldMeasurements.Items.Single().Chest == 101.5m,
            "customer older measurements are queried and paged without including the latest measurement");
        customersPage = await customers.ListPageAsync("01099999999", 1, 25);
        Check(customersPage.Items.Single().BookingCount == 1 && customersPage.Items.Single().Outstanding == 350.25m,
            "customer page correlated booking and payment aggregates match business totals");
    }

    await using (var app = await Start())
    {
        var bookings = app.GetRequiredService<BookingService>();
        var b = await bookings.GetAsync(booking);
        Check(b.Customer?.FullName == "Ø¹Ù…ÙŠÙ„ Ø§Ø®ØªØ¨Ø§Ø±" && b.Items.Single().Product?.Code == "T-1" &&
              b.Items.Single().ProductNameSnapshot == "Ø¨Ø¯Ù„Ø© Ø§Ø®ØªØ¨Ø§Ø±" && b.Items.Single().ProductCodeSnapshot == "T-1" &&
              b.Items.Single().RentalPriceSnapshot == 500.25m && !b.Items.Single().IsAdditionalProductSnapshot,
            "booking relations and individual product snapshots survive a restart");
        Check(b.Total == 500.25m && b.Collected == 150m && b.Remaining == 350.25m, "decimal amounts survive a restart");
        var product = (await app.GetRequiredService<InventoryService>().ListAsync()).Single(x => x.Product.Id == suit).Product;
        Check(app.GetRequiredService<IImageStore>().Resolve(product.ImageFile) is not null, "product image survives a restart");
        var profile = await app.GetRequiredService<CustomerService>().GetProfileAsync(customer);
        Check(profile.Customer.LatestMeasurement?.Chest == 102.5m, "latest measurement survives a restart without loading measurement history");

        var rejected = false;
        try { await bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = today.AddDays(1), ReturnDate = today.AddDays(3), Lines = { new BookingLine(suit, 500.25m) } }); }
        catch (RuleException) { rejected = true; }
        Check(rejected, "overlapping booking is rejected");

        await bookings.SaveAsync(new BookingDraft { Id = booking, CustomerId = customer, PickupDate = today, ReturnDate = today.AddDays(3),
            Lines = { new BookingLine(suit, 500.25m) } });
        Check((await bookings.GetAsync(booking)).Total == 500.25m, "booking edit preserves the historical item price");
        await bookings.MarkReadyAsync(booking);
        await bookings.DeliverAsync(booking);
        await bookings.ReturnAsync(booking, Array.Empty<ReturnChoice>());
    }

    await using (var app = await Start())
    {
        Check((await app.GetRequiredService<BookingService>().GetAsync(booking)).Status == BookingStatus.Returned, "lifecycle persisted");
        Check((await app.GetRequiredService<InventoryService>().RemoveAsync(suit)) == RemoveOutcome.Archived, "used product is archived");

        var samples = app.GetRequiredService<SampleDataService>();
        var dashboard = await app.GetRequiredService<DashboardService>().LoadAsync();
        Check(dashboard.Activity.Count > 0, "dashboard reads activity");
        foreach (var type in Enum.GetValues<ReportType>())
            await app.GetRequiredService<ReportService>().BuildAsync(type, today.AddDays(-7), today.AddDays(7));
        Check(true, "all reports build");
        await samples.RemoveAsync();
        Check((await app.GetRequiredService<BookingService>().ListAsync()).Count == 1, "removing sample data leaves real records");

        var employeeService=app.GetRequiredService<EmployeeService>();
        var owner=(await employeeService.ListAsync()).Single(e=>e.IsOwner);
        Check(PermissionCatalog.All.All(Authorization.Allows),"owner bypass grants every registered permission");
        var ownerProtected=false;
        try { await employeeService.SetActiveAsync(owner.Id,false); } catch(RuleException) { ownerProtected=true; }
        Check(ownerProtected,"owner account cannot be locked");
        await employeeService.SaveAsync(0,"Staff","staff", "staff-password-123",true,["ViewInventory"]);
        Authorization.SignOut();
        Authorization.SignIn((await employeeService.SignInAsync("staff","staff-password-123"))!);
        Check((await app.GetRequiredService<InventoryService>().ListAsync()).Count > 0,"employee can view an assigned module");
        var blocked=false;
        try { await app.GetRequiredService<InventoryService>().SaveAsync(new Product { Code="DENIED",Name="Denied",Category="Test",RentalPrice=1 }); }
        catch(RuleException) { blocked=true; }
        Check(blocked,"business service rejects an unassigned inventory action");
        var selfGrantBlocked=false;
        try { await employeeService.SaveAsync(0,"Escalated","escalated","another-password-123",true,["ViewInventory","AddClothing"]); }
        catch(RuleException) { selfGrantBlocked=true; }
        Check(selfGrantBlocked,"employee cannot grant itself additional permissions");
        Authorization.SignOut();
        Authorization.SignIn((await employeeService.SignInAsync("owner","owner-password-123"))!);
        var staff=(await employeeService.ListAsync()).Single(e=>e.Username=="staff");
        await employeeService.SaveAsync(staff.Id,staff.FullName,staff.Username,null,true,["ViewInventory","AddClothing"]);
        Authorization.SignOut();
        Authorization.SignIn((await employeeService.SignInAsync("staff","staff-password-123"))!);
        Check(await app.GetRequiredService<InventoryService>().SaveAsync(new Product { Code="ALLOWED",Name="Allowed",Category="Test",RentalPrice=1 })>0,"updated permissions apply at next sign in");
        Authorization.SignOut();
        Authorization.SignIn((await employeeService.SignInAsync("owner","owner-password-123"))!);
        await employeeService.SetActiveAsync(staff.Id,false);
        Check(await employeeService.SignInAsync("staff","staff-password-123") is null,"locked employee cannot sign in");
    }

    root += "-inventory-lifecycle";
    await using (var app = await Start())
    {
        var inventory = app.GetRequiredService<InventoryService>();
        var customers = app.GetRequiredService<CustomerService>();
        var bookings = app.GetRequiredService<BookingService>();
        var product = await inventory.SaveAsync(new Product { Code = "LIFE-1", Name = "Lifecycle stock", Category = "Test", RentalPrice = 100m, Quantity = 3 });
        var customerId = await customers.SaveAsync(new Customer { FullName = "Lifecycle", Phone = "01011112222" });
        var draft = new BookingDraft { CustomerId = customerId, PickupDate = today, ReturnDate = today.AddDays(2), Lines = [new BookingLine(product, 100m, Quantity: 2)] };
        var first = await bookings.SaveAsync(draft);
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == product).Product.Quantity == 1, "confirmed booking deducts exactly its quantity in SQLite");
        var stored = await bookings.GetAsync(first);
        await bookings.SaveAsync(new BookingDraft { Id = first, CustomerId = customerId, PickupDate = stored.PickupDate, ReturnDate = stored.ReturnDate,
            Lines = [new BookingLine(product, 100m, Quantity: 2)] });
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == product).Product.Quantity == 1, "reopening and saving does not deduct stock twice");
        var second = await bookings.SaveAsync(new BookingDraft { CustomerId = customerId, PickupDate = today, ReturnDate = today.AddDays(1), Lines = [new BookingLine(product, 100m)] });
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == product).Product.Quantity == 0, "second booking consumes only the remaining stock");
        var insufficient = false;
        try { await bookings.SaveAsync(new BookingDraft { CustomerId = customerId, PickupDate = today, ReturnDate = today, Lines = [new BookingLine(product, 100m)] }); }
        catch (RuleException) { insufficient = true; }
        Check(insufficient, "booking is rejected when physical stock is insufficient");
        await bookings.CancelAsync(second, "cancel test");
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == product).Product.Quantity == 1, "cancellation restores its deduction once");
        var duplicateCancelRejected = false;
        try { await bookings.CancelAsync(second, "duplicate cancel"); } catch (RuleException) { duplicateCancelRejected = true; }
        Check(duplicateCancelRejected && (await inventory.ListAsync()).Single(x => x.Product.Id == product).Product.Quantity == 1,
            "repeated cancellation cannot restore stock twice");
        await bookings.MarkReadyAsync(first); await bookings.DeliverAsync(first);
        await bookings.ReturnAsync(first, [new ReturnChoice(product, CareState.Cleaning, 1)]);
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == product).Product.Quantity == 2, "partial return restores only the returned unit");
        await bookings.ReturnAsync(first, [new ReturnChoice(product, CareState.Cleaning, 1)]);
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == product).Product.Quantity == 3 &&
            (await bookings.GetAsync(first)).Status == BookingStatus.Returned, "remaining return restores the final unit exactly once");
        var duplicateReturnRejected = false;
        try { await bookings.ReturnAsync(first, [new ReturnChoice(product, CareState.Cleaning, 1)]); } catch (RuleException) { duplicateReturnRejected = true; }
        Check(duplicateReturnRejected && (await inventory.ListAsync()).Single(x => x.Product.Id == product).Product.Quantity == 3,
            "repeated return cannot restore stock twice");

        var jacket = await inventory.SaveAsync(new Product { Code = "LIFE-J", Name = "Outfit jacket", Category = "Test", RentalPrice = 80m, Quantity = 3 });
        var trousers = await inventory.SaveAsync(new Product { Code = "LIFE-T", Name = "Outfit trousers", Category = "Test", RentalPrice = 60m, Quantity = 4 });
        var outfits = app.GetRequiredService<ReadyMadeOutfitService>();
        var outfitId = await outfits.SaveAsync(new OutfitDraft { Name = "Lifecycle outfit", PricingMode = OutfitPricingMode.Fixed, FixedPrice = 140m,
            Components = [new OutfitComponentInput(jacket, true, 0), new OutfitComponentInput(trousers, true, 1)] }, null);
        var outfit = await outfits.GetAsync(outfitId);
        var composition = new BookingComposition { OutfitId = outfitId, OutfitName = outfit.Name, PricingMode = outfit.PricingMode,
            OriginalConfiguredPrice = outfit.FixedPrice!.Value, Units = 2,
            OriginalComponents = outfit.Components.Select(c =>
            {
                var p = c.ProductId == jacket ? new Product { Id = jacket, Code = "LIFE-J", Name = "Outfit jacket", Category = "Test", RentalPrice = 80m }
                    : new Product { Id = trousers, Code = "LIFE-T", Name = "Outfit trousers", Category = "Test", RentalPrice = 60m };
                return new BookingOutfitComponent(c.Id, new BookingProductSnapshot(p.Id, p.Code, p.Name, p.RentalPrice, p.Category), true);
            }).ToList() };
        await bookings.SaveAsync(new BookingDraft { CustomerId = customerId, PickupDate = today.AddDays(5), ReturnDate = today.AddDays(6), OutfitCompositions = [composition] });
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == jacket).Product.Quantity == 1 &&
            (await inventory.ListAsync()).Single(x => x.Product.Id == trousers).Product.Quantity == 2, "outfit booking deducts each component for every outfit unit");

        var damaged = await inventory.SaveAsync(new Product { Code = "LIFE-D", Name = "Repair lifecycle", Category = "Test", RentalPrice = 40m, Quantity = 1 });
        var damage = app.GetRequiredService<DamagedItemsService>();
        await damage.RegisterAsync(damaged, "smoke damage", "");
        var damagePage = await damage.ListPageAsync("smoke", DamagedItemStatus.AwaitingRepair, 1, 25);
        Check(damagePage.TotalItems == 1 && damagePage.Items.Single().Item.ProductId == damaged,
            "damaged item filtering and paging execute in SQLite");
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == damaged).Product.Quantity == 0, "damaged item remains outside usable stock");
        var damageId = (await damage.ListAsync()).Single().Item.Id;
        await damage.ReturnRepairedAsync(damageId);
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == damaged).Product.Quantity == 1, "repair restores the damaged unit exactly once");

        var returnedDamaged = await inventory.SaveAsync(new Product { Code = "LIFE-RD", Name = "Returned damaged", Category = "Test", RentalPrice = 40m, Quantity = 1 });
        var damagedBooking = await bookings.SaveAsync(new BookingDraft { CustomerId = customerId, PickupDate = today, ReturnDate = today.AddDays(2),
            Lines = [new BookingLine(returnedDamaged, 40m)] });
        await bookings.MarkReadyAsync(damagedBooking); await bookings.DeliverAsync(damagedBooking);
        await bookings.ReturnAsync(damagedBooking, [new ReturnChoice(returnedDamaged, CareState.Maintenance)]);
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == returnedDamaged).Product.Quantity == 0 &&
            (await damage.ListAsync()).Any(x => x.Item.ProductId == returnedDamaged && x.Item.Status == DamagedItemStatus.AwaitingRepair),
            "damaged booking return stays out of stock and enters repair workflow");
        var returnedDamageId = (await damage.ListAsync()).Single(x => x.Item.ProductId == returnedDamaged).Item.Id;
        await damage.ReturnRepairedAsync(returnedDamageId);
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == returnedDamaged).Product.Quantity == 1 &&
            (await inventory.ListAsync()).Single(x => x.Product.Id == returnedDamaged).Product.Care == CareState.None,
            "repair restores the returned damaged unit and clears maintenance");
    }

    // Sample data on a second, empty database.
    root += "-damage-atomic";
    await using (var app = await Start())
    {
        var inventory = app.GetRequiredService<InventoryService>();
        var damage = app.GetRequiredService<DamagedItemsService>();
        var productId = await inventory.SaveAsync(new Product { Code = "DAMAGE-1", Name = "Damage atomicity test", Category = "Test", RentalPrice = 80m, Quantity = 2 });
        await using var db = await app.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectDamage BEFORE INSERT ON DamagedItem BEGIN SELECT RAISE(ABORT, 'forced damage failure'); END;");
        try { await damage.RegisterAsync(productId, "test reason", ""); throw new Exception("damage insert failure was not raised"); }
        catch (InvalidOperationException) { }
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == productId).Product.Quantity == 2 && (await damage.ListAsync()).Count == 0,
            "failed damage record rolls stock back atomically");
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectDamage;");
        await damage.RegisterAsync(productId, "test reason", "");
        var damagedId = (await damage.ListAsync()).Single().Item.Id;
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectRepair BEFORE UPDATE ON DamagedItem BEGIN SELECT RAISE(ABORT, 'forced repair failure'); END;");
        try { await damage.ReturnRepairedAsync(damagedId); throw new Exception("repair update failure was not raised"); }
        catch (InvalidOperationException) { }
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == productId).Product.Quantity == 1 &&
            (await damage.ListAsync()).Single().Item.Status == DamagedItemStatus.AwaitingRepair,
            "failed repair update rolls stock restoration back atomically");
    }

    // Sample data on a second, empty database.
    root += "-booking-customer-transaction";
    await using (var app = await Start())
    {
        var inventory = app.GetRequiredService<InventoryService>();
        var customers = app.GetRequiredService<CustomerService>();
        var bookings = app.GetRequiredService<BookingService>();
        var productId = await inventory.SaveAsync(new Product { Code = "ATOMIC-1", Name = "Atomic test rental", Category = "Test", RentalPrice = 120m, Quantity = 2 });
        var draft = new BookingDraft
        {
            NewCustomer = new BookingCustomerDraft("Atomic customer", "01012344321", "Test address"),
            PickupDate = today.AddDays(10), ReturnDate = today.AddDays(11),
            Lines = [new BookingLine(-999, 120m)], OutfitCompositions = [], Notes = "Atomic booking notes"
        };
        var rejected = false;
        try { await bookings.SaveAsync(draft); } catch (RuleException) { rejected = true; }
        Check(rejected, "invalid booking with new customer is rejected");
        Check((await customers.ListAsync()).Count == 0, "failed booking transaction rolls back the new customer");

        draft.Lines = [new BookingLine(productId, 120m)];
        var bookingId = await bookings.SaveAsync(draft);
        var saved = await bookings.GetAsync(bookingId);
        Check(saved.Customer?.FullName == "Atomic customer" && saved.Customer.Phone == "01012344321", "new customer and booking persist together");
        Check(saved.Notes == "Atomic booking notes", "booking notes persist on the booking");
        await bookings.SaveAsync(new BookingDraft { CustomerId = saved.CustomerId, PickupDate = today.AddDays(30), ReturnDate = today.AddDays(31), Lines = [new BookingLine(productId, 120m)] });
        Check((await customers.ListAsync()).Count == 1, "booking reuses an existing customer without duplication");
        var duplicateRejected = false;
        try { await bookings.SaveAsync(new BookingDraft { NewCustomer = new BookingCustomerDraft("Duplicate", "Ù Ù¡Ù Ù¡Ù¢Ù£Ù¤Ù¤Ù£Ù¢Ù¡", ""), PickupDate = today.AddDays(20), ReturnDate = today.AddDays(21), Lines = [new BookingLine(productId, 120m)] }); }
        catch (RuleException) { duplicateRejected = true; }
        Check(duplicateRejected && (await customers.ListAsync()).Count == 1, "normalized duplicate phone cannot create another customer");
    }

    // Sample data on a second, empty database.
    root += "-sample";
    await using (var app = await Start())
    {
        var samples = app.GetRequiredService<SampleDataService>();
        await samples.AddAsync();
        Check((await app.GetRequiredService<BookingService>().ListAsync()).Count == 4, "sample data is added");
        await samples.RemoveAsync();
        Check(await app.GetRequiredService<SettingsService>().IsEmptyAsync(), "sample data is removed");
    }

    // Stocktake start, count, post and cancel against a real database.
    root += "-stocktake";
    await using (var app = await Start())
    {
        var inventory = app.GetRequiredService<InventoryService>();
        var stocktake = app.GetRequiredService<StocktakeService>();
        var productId = await inventory.SaveAsync(new Product { Code = "STK-1", Name = "Ø¬Ø±Ø¯ Ø­Ù‚ÙŠÙ‚ÙŠ", Category = "Test", RentalPrice = 60m, Quantity = 3 });
        var id = await stocktake.StartAsync("Ø¬Ø±Ø¯ Ø­Ù‚ÙŠÙ‚ÙŠ");
        await stocktake.SetCountedAsync(id, productId, 2, "Ù†Ù‚Øµ");
        var result = await stocktake.CompleteAsync(id, false);
        Check(result.Shortage == 1 && result.Surplus == 0, "shortage posted once");
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == productId).Product.Quantity == 2, "posted quantity is stored");
        Check((await stocktake.ListAsync()).Single(t => t.Id == id).Status == StocktakeStatus.Completed, "stocktake is completed");
        var second = await stocktake.StartAsync("");
        var refused = false;
        try { await inventory.RemoveAsync(productId); }
        catch (RuleException) { refused = true; }
        Check(refused, "a product inside an open count cannot be removed");
        await stocktake.SetCountedAsync(second, productId, 1, "");
        await stocktake.CancelAsync(second, "Ø®Ø·Ø£ ÙÙŠ Ø§Ù„Ø¹Ø¯");
        Check((await inventory.ListAsync()).Single(x => x.Product.Id == productId).Product.Quantity == 2, "cancelled count leaves stock untouched");
    }
    await using (var app = await Start())
    {
        var stocktake = app.GetRequiredService<StocktakeService>();
        var list = await stocktake.ListAsync();
        Check(list.Count == 2 && list.All(t => t.Status != StocktakeStatus.InProgress), "stocktake history survives a restart with no open count");
        await app.GetRequiredService<IDataStore>().WriteAsync(s =>
        {
            for (var i = 0; i < 27; i++) s.Add(new Stocktake
            {
                StartedAt = DateTime.Now.AddMinutes(-i), StartedByName = "Paging test",
                Notes = $"history filter {i:00}", Status = StocktakeStatus.Cancelled
            });
            return true;
        });
        var history = await stocktake.ListHistoryPageAsync("history filter", 1);
        var historyLast = await stocktake.ListHistoryPageAsync("history filter", 2);
        var searchedHistory = await stocktake.ListHistoryPageAsync("history filter 07", 1);
        Check(history.TotalItems == 27 && history.Items.Count == 25 && history.CurrentPage == 1,
            "stocktake history filters and returns the first server page with matching count");
        Check(historyLast.TotalItems == 27 && historyLast.Items.Count == 2 && historyLast.CurrentPage == 2,
            "stocktake history returns the final partial page after filtering");
        Check(searchedHistory.TotalItems == 1 && searchedHistory.Items.Single().Notes.EndsWith("07"),
            "stocktake history search executes before pagination in SQLite");
        var report = await stocktake.BuildReportAsync(list.First(t => t.Status == StocktakeStatus.Completed).Id);
        Check(report.Tables.Count == 2 && report.Tables.All(t => t.Rows.All(row => row.Length == t.Headers.Count)), "stocktake report builds after a restart");
    }

    Console.WriteLine("\nSmoke test passed.");
    return 0;
}
catch (Exception ex)
{
    Console.WriteLine(ex);
    return 1;
}
