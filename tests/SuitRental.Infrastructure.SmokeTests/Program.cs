// End-to-end check against a real SQLite file in a temporary folder.
// Each "session" builds fresh services, which is what restarting the application does.
using Microsoft.Extensions.DependencyInjection;
using SuitRental.Application;
using SuitRental.Domain;
using SuitRental.Infrastructure;

var root = Path.Combine(Path.GetTempPath(), "SuitRentalSmoke-" + Guid.NewGuid().ToString("N"));

async Task<ServiceProvider> Start()
{
    var provider = new ServiceCollection().AddSuitRentalCore(new AppPaths(root)).BuildServiceProvider();
    await provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
    return provider;
}

void Check(bool ok, string what)
{
    if (!ok) throw new Exception("FAILED: " + what);
    Console.WriteLine("  ok    " + what);
}

try
{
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

        suit = await inventory.SaveAsync(new Product { Code = "T-1", Name = "بدلة اختبار", Category = "كلاسيك", RentalPrice = 500.25m }, picture);
        Check(suit > 0, "product saved with an id");
        customer = await customers.SaveAsync(new Customer { FullName = "عميل اختبار", Phone = "01099999999" }, new Measurement { Chest = 101.5m });
        booking = await bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = today, ReturnDate = today.AddDays(2),
            Lines = { new BookingLine(suit, 500.25m) }, Deposit = 100 });
        await bookings.AddPaymentAsync(booking, 50, PaymentKind.Payment, PaymentMethod.Cash);
    }

    await using (var app = await Start())
    {
        var bookings = app.GetRequiredService<BookingService>();
        var b = await bookings.GetAsync(booking);
        Check(b.Customer?.FullName == "عميل اختبار" && b.Items.Single().Product?.Code == "T-1", "booking relations survive a restart");
        Check(b.Total == 500.25m && b.Collected == 150m && b.Remaining == 350.25m, "decimal amounts survive a restart");
        var product = (await app.GetRequiredService<InventoryService>().ListAsync()).Single().Product;
        Check(app.GetRequiredService<IImageStore>().Resolve(product.ImageFile) is not null, "product image survives a restart");
        var profile = await app.GetRequiredService<CustomerService>().GetProfileAsync(customer);
        Check(profile.Customer.LatestMeasurement?.Chest == 101.5m, "measurements survive a restart");

        var rejected = false;
        try { await bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = today.AddDays(1), ReturnDate = today.AddDays(3), Lines = { new BookingLine(suit, 1) } }); }
        catch (RuleException) { rejected = true; }
        Check(rejected, "overlapping booking is rejected");

        await bookings.SaveAsync(new BookingDraft { Id = booking, CustomerId = customer, PickupDate = today, ReturnDate = today.AddDays(3),
            Lines = { new BookingLine(suit, 600) } });
        Check((await bookings.GetAsync(booking)).Total == 600m, "booking can be edited");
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

    Console.WriteLine("\nSmoke test passed.");
    return 0;
}
catch (Exception ex)
{
    Console.WriteLine(ex);
    return 1;
}
