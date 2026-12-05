using System.IO.Compression;
using System.Xml.Linq;
using SuitRental.Application;
using SuitRental.Domain;
using SuitRental.Desktop.ViewModels;
using SuitRental.Desktop.Services;
using SuitRental.Tests;

int passed = 0, failed = 0;

async Task Test(string name, Func<World, Task> body)
{
    try { await body(new World()); passed++; Console.WriteLine($"  ok    {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"  FAIL  {name}\n        {ex}"); }
}

void Check(bool condition, string what = "assertion failed") { if (!condition) throw new Exception(what); }
void Equal<T>(T expected, T actual) { if (!Equals(expected, actual)) throw new Exception($"expected {expected}, got {actual}"); }
async Task Rejects(Func<Task> action)
{
    try { await action(); } catch (RuleException) { return; }
    throw new Exception("expected the rule to reject this");
}
async Task<string> RejectsWithMessage(Func<Task> action)
{
    try { await action(); }
    catch (RuleException ex) { return ex.Message; }
    throw new Exception("expected the rule to reject this");
}
async Task MarkLegacyReservation(World w, int bookingId) => await w.Store.WriteAsync(s =>
{
    var booking = s.Require<Booking>(bookingId, "missing booking");
    if (booking.StockDeducted)
    {
        foreach (var item in booking.Items)
            s.Require<Product>(item.ProductId, "missing product").Quantity += item.Quantity - item.ReturnedQuantity;
        booking.StockDeducted = false;
    }
    return true;
});
BookingProductSnapshot Snapshot(int id, decimal price) => new(id, $"P{id}", $"Product {id}", price, "Category", ProductKind.Rental, "M", "Navy");
BookingComposition Composition(OutfitPricingMode mode = OutfitPricingMode.Fixed) => new()
{
    OutfitId = 1, OutfitName = "Classic", PricingMode = mode,
    OriginalConfiguredPrice = mode == OutfitPricingMode.Fixed ? 1500m : 380m,
    OriginalComponents =
    [
        new(10, Snapshot(1, 100m), true),
        new(20, Snapshot(2, 200m), true),
        new(30, Snapshot(3, 80m), false)
    ]
};
Task RejectsComposition(Func<decimal> calculate)
{
    try { calculate(); } catch (RuleException) { return Task.CompletedTask; }
    throw new Exception("expected composition pricing to reject this state");
}

async Task<(int CustomerId, int ProductId, int OutfitId, int ComponentId)> CreateFixedOutfit(World w, decimal outfitPrice = 500m, decimal componentPrice = 120m)
{
    var customerId = await w.Customer();
    var productId = await w.Inventory.SaveAsync(new Product
    {
        Code = "OUTFIT-COMP", Name = "Outfit component", Category = "Suits", Size = "M",
        Kind = ProductKind.Rental, RentalPrice = componentPrice, Quantity = 1
    });
    var outfitId = await w.Store.WriteAsync(s =>
    {
        var outfit = new ReadyMadeOutfit
        {
            Name = "Fixed outfit", PricingMode = OutfitPricingMode.Fixed,
            FixedPrice = outfitPrice, IsActive = true,
            Components = { new ReadyMadeOutfitComponent { Id = 901, ProductId = productId, IsRequired = true, DisplayOrder = 0 } }
        };
        s.Add(outfit);
        outfit.Components[0].OutfitId = outfit.Id;
        return outfit.Id;
    });
    return (customerId, productId, outfitId, 901);
}

BookingComposition SpoofedComposition(int outfitId, int productId, int componentId, decimal fakePrice) => new()
{
    OutfitId = outfitId, OutfitName = "Employee supplied name", PricingMode = OutfitPricingMode.Fixed,
    OriginalConfiguredPrice = fakePrice,
    OriginalComponents = [new(componentId, Snapshot(productId, fakePrice), true)]
};

Console.WriteLine("Availability");
await Test("pagination handles empty, boundary, partial, and clamped pages", _ =>
{
    Equal(0, PagedResult<int>.From(Array.Empty<int>(), 1).TotalPages);
    Equal(0, PagedResult<int>.From(Array.Empty<int>(), 1).Items.Count);
    Equal(1, PagedResult<int>.From(Enumerable.Range(1, 25), 1).TotalPages);
    Equal(25, PagedResult<int>.From(Enumerable.Range(1, 25), 1).Items.Count);
    var twentySix = PagedResult<int>.From(Enumerable.Range(1, 26), 2);
    Equal(2, twentySix.TotalPages); Equal(1, twentySix.Items.Count); Equal(26, twentySix.Items[0]);
    var many = PagedResult<int>.From(Enumerable.Range(1, 63), 3);
    Equal(3, many.TotalPages); Equal(13, many.Items.Count); Equal(51, many.Items[0]);
    var clamped = PagedResult<int>.From(Enumerable.Range(1, 26), 100);
    Equal(2, clamped.CurrentPage); Equal(26, clamped.Items[0]);
    return Task.CompletedTask;
});
await Test("pagination navigation, filter reset, and delete clamp", _ =>
{
    var pagination = new PaginationViewModel();
    pagination.SetTotalItems(63);
    pagination.MoveTo(3);
    Equal(3, pagination.CurrentPage);
    pagination.ResetToFirstPage();
    Equal(1, pagination.CurrentPage);
    pagination.MoveTo(3);
    pagination.SetTotalItems(50);
    Equal(2, pagination.CurrentPage);
    pagination.SetTotalItems(0);
    Equal(1, pagination.CurrentPage);
    Equal(0, pagination.TotalItems);
    return Task.CompletedTask;
});
await Test("paged employee query filters and orders before taking the requested page", async w =>
{
    await w.Store.WriteAsync(s =>
    {
        for (var i = 0; i < 27; i++) s.Add(new Employee
        {
            FullName = i < 26 ? $"Match {26 - i:00}" : "Other",
            Username = $"employee{i:00}", IsActive = true, PermissionsJson = "[]"
        });
        return true;
    });
    var service = new EmployeeService(w.Store, w.Clock);
    var first = await service.ListPageAsync("Match", 1, 25);
    Equal(26, first.TotalItems); Equal(25, first.Items.Count);
    Check(first.Items[0].FullName == "Match 01" && first.Items[^1].FullName == "Match 25", "first page follows the database sort");
    var last = await service.ListPageAsync("Match", 2, 25);
    Equal(1, last.Items.Count); Check(last.Items[0].FullName == "Match 26", "last page contains only the remaining match");
});
await Test("overlapping dates on the same suit are rejected", async w =>
{
    var (s, c) = (await w.Suit(), await w.Customer());
    await w.Book(c, s, 5, 8);
    foreach (var (a, b) in new[] { (5, 8), (6, 7), (3, 5), (8, 10), (4, 12) })
        await Rejects(() => w.Book(c, s, a, b));
});
await Test("quantity stock allows only the remaining units across overlapping bookings", async w =>
{
    var (product, customer) = (await w.Suit(quantity: 5), await w.Customer());
    await w.Bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = w.Day(5), ReturnDate = w.Day(8), Lines = [new(product, 500m, Quantity: 3)] });
    await w.Bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = w.Day(6), ReturnDate = w.Day(7), Lines = [new(product, 500m, Quantity: 2)] });
    await Rejects(() => w.Bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = w.Day(6), ReturnDate = w.Day(7), Lines = [new(product, 500m, Quantity: 1)] }));
});
await Test("outfit components and independent lines reserve the same product quantity", async w =>
{
    var customer = await w.Customer();
    var product = await w.Suit(quantity: 5);
    var outfitService = new ReadyMadeOutfitService(w.Store, w.Clock, w.Images);
    var outfitId = await outfitService.SaveAsync(new OutfitDraft { Name = "Shared stock", PricingMode = OutfitPricingMode.Fixed,
        FixedPrice = 800m, Components = [new(product, true, 0)] }, null);
    var outfit = await outfitService.GetAsync(outfitId);
    outfit.Components.Single().Id = 501;
    var snapshot = w.Store.Find<Product>(product)!;
    BookingComposition MakeComposition() => new() { OutfitId = outfit.Id, OutfitName = outfit.Name, PricingMode = outfit.PricingMode, Units = 3,
        OriginalConfiguredPrice = outfit.FixedPrice!.Value,
        OriginalComponents = [new(outfit.Components.Single().Id, new(snapshot.Id, snapshot.Code, snapshot.Name, snapshot.RentalPrice, snapshot.Category, snapshot.Kind, snapshot.Size, snapshot.Color), true)] };
    var outfitBooking = await w.Bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = w.Day(5), ReturnDate = w.Day(8), OutfitCompositions = [MakeComposition()] });
    Equal(2400m, (await w.Bookings.GetAsync(outfitBooking)).Total);
    await w.Bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = w.Day(6), ReturnDate = w.Day(7), Lines = [new(product, snapshot.RentalPrice, Quantity: 2)] });
    await Rejects(() => w.Bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = w.Day(6), ReturnDate = w.Day(7), Lines = [new(product, snapshot.RentalPrice, Quantity: 3)] }));
});
await Test("outfit picker refreshes capacity, filters states, and books multiple outfit units", async w =>
{
    var customer = await w.Customer();
    var product = await w.Suit(quantity: 5);
    await w.Bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = w.Day(5), ReturnDate = w.Day(8), Lines = [new(product, 500m, Quantity: 3)] });
    var outfits = new ReadyMadeOutfitService(w.Store, w.Clock, w.Images);
    var outfit = new ReadyMadeOutfit { Name = "Quantity outfit", PricingMode = OutfitPricingMode.Fixed, FixedPrice = 700m, IsActive = true };
    w.Store.Add(outfit);
    var component = new ReadyMadeOutfitComponent { OutfitId = outfit.Id, ProductId = product, IsRequired = true };
    w.Store.Add(component); outfit.Components.Add(component);
    var editor = await NewBookingEditor(w, TestUi(new RecordingNotifier()), outfits);
    editor.Pickup = w.Day(5).ToDateTime(TimeOnly.MinValue); editor.Return = w.Day(7).ToDateTime(TimeOnly.MinValue);
    editor.OpenOutfitPickerCommand.Execute(null);
    Equal(1, editor.OutfitPickerItems.Count);
    Equal(2, editor.OutfitPickerItems.Single().AvailableUnits);
    editor.OutfitAvailabilityFilter = editor.OutfitAvailabilityFilters.Single(x => x.Value == "غير متاح");
    Equal(0, editor.OutfitPickerItems.Count);
    editor.OutfitAvailabilityFilter = editor.OutfitAvailabilityFilters.Single(x => x.Value == "متاح");
    var card = editor.OutfitPickerItems.Single(); card.IsSelected = true; card.Units = 2;
    editor.ConfirmOutfitPickerCommand.Execute(null);
    Equal(2, editor.OutfitCompositions.Single().ToComposition().Units);
    Equal(1400m, editor.OutfitCompositions.Single().Total);
});
await Test("changing dates flags a selected outfit whose full unit count no longer fits", async w =>
{
    var customer = await w.Customer();
    var product = await w.Suit(quantity: 5);
    var priorBooking = await w.Bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = w.Day(10), ReturnDate = w.Day(12), Lines = [new(product, 500m, Quantity: 3)] });
    await MarkLegacyReservation(w, priorBooking);
    var outfits = new ReadyMadeOutfitService(w.Store, w.Clock, w.Images);
    var outfit = new ReadyMadeOutfit { Name = "Three unit outfit", PricingMode = OutfitPricingMode.Fixed, FixedPrice = 700m, IsActive = true };
    w.Store.Add(outfit);
    var component = new ReadyMadeOutfitComponent { OutfitId = outfit.Id, ProductId = product, IsRequired = true };
    w.Store.Add(component); outfit.Components.Add(component);
    var editor = await NewBookingEditor(w, TestUi(new RecordingNotifier()), outfits);
    editor.Pickup = w.Day(5).ToDateTime(TimeOnly.MinValue); editor.Return = w.Day(7).ToDateTime(TimeOnly.MinValue);
    editor.OpenOutfitPickerCommand.Execute(null);
    var card = editor.OutfitPickerItems.Single(); card.IsSelected = true; card.Units = 3;
    editor.ConfirmOutfitPickerCommand.Execute(null);
    Check(!editor.HasConflict, "three units should fit before the other booking period");
    editor.Pickup = w.Day(10).ToDateTime(TimeOnly.MinValue); editor.Return = w.Day(11).ToDateTime(TimeOnly.MinValue);
    Check(editor.HasConflict, "the selected outfit must be flagged when only two units remain");
});
await Test("editing a booking does not count its saved outfit against its own picker availability", async w =>
{
    var customer = await w.Customer();
    var productId = await w.Suit(quantity: 2);
    var product = w.Store.Find<Product>(productId)!;
    var outfits = new ReadyMadeOutfitService(w.Store, w.Clock, w.Images);
    var outfit = new ReadyMadeOutfit { Name = "Saved outfit", PricingMode = OutfitPricingMode.Fixed, FixedPrice = 700m, IsActive = true };
    w.Store.Add(outfit);
    var component = new ReadyMadeOutfitComponent { OutfitId = outfit.Id, ProductId = productId, IsRequired = true };
    w.Store.Add(component);
    outfit.Components.Add(component);
    var bookingId = await w.Bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = w.Day(5), ReturnDate = w.Day(7),
        OutfitCompositions = [new BookingComposition { OutfitId = outfit.Id, OutfitName = outfit.Name, PricingMode = outfit.PricingMode,
            OriginalConfiguredPrice = outfit.FixedPrice!.Value,
            OriginalComponents = [new(outfit.Components.Single().Id,
                new(product.Id, product.Code, product.Name, product.RentalPrice, product.Category, product.Kind, product.Size, product.Color), true)] }] });
    var editor = new BookingEditorViewModel(TestUi(new RecordingNotifier()), w.Bookings, w.Customers, w.Inventory,
        w.Settings, outfits, w.Images, w.Clock);
    await editor.InitializeAsync(await w.Bookings.GetAsync(bookingId), null, null);
    editor.OpenOutfitPickerCommand.Execute(null);
    editor.OutfitAvailabilityFilter = editor.OutfitAvailabilityFilters.Single(x => x.Value == "متاح");
    Equal(1, editor.OutfitPickerItems.Count);
    Check(editor.OutfitPickerItems.Single().IsAvailable, "saved outfit should remain available when its own reservation is excluded");
});
await Test("damage records each unit and repaired items return exactly once", async w =>
{
    var productId = await w.Suit(quantity: 5);
    await w.DamagedItems.RegisterAsync(productId, "تمزق", "الكم الأيمن");
    await w.DamagedItems.RegisterAsync(productId, "بقعة", "" );
    Equal(3, w.Store.Find<Product>(productId)!.Quantity);
    Equal(2, await w.Store.ReadAsync(s => s.All<DamagedItem>().Count));
    var first = await w.Store.ReadAsync(s => s.All<DamagedItem>().First().Id);
    await w.DamagedItems.ReturnRepairedAsync(first);
    Equal(4, w.Store.Find<Product>(productId)!.Quantity);
    await Rejects(() => w.DamagedItems.ReturnRepairedAsync(first));
    Equal(4, w.Store.Find<Product>(productId)!.Quantity);
});
await Test("one unreserved unit can be registered and repaired exactly once", async w =>
{
    var productId = await w.Suit(quantity: 1);
    await w.DamagedItems.RegisterAsync(productId, "تمزق", "");
    Equal(0, w.Store.Find<Product>(productId)!.Quantity);
    Equal(1, await w.Store.ReadAsync(s => s.All<DamagedItem>().Count));
    var damageId = await w.Store.ReadAsync(s => s.All<DamagedItem>().Single().Id);
    await w.DamagedItems.ReturnRepairedAsync(damageId);
    Equal(1, w.Store.Find<Product>(productId)!.Quantity);
    Equal(DamagedItemStatus.RepairedAndReturned, w.Store.Find<DamagedItem>(damageId)!.Status);
    await Rejects(() => w.DamagedItems.ReturnRepairedAsync(damageId));
    Equal(1, w.Store.Find<Product>(productId)!.Quantity);
});
await Test("a fully reserved single unit reports the booking reason without changing stock or history", async w =>
{
    var productId = await w.Suit(quantity: 1);
    await w.Book(await w.Customer(), productId, 3, 5);
    var message = await RejectsWithMessage(() => w.DamagedItems.RegisterAsync(productId, "تمزق", ""));
    Equal("لا توجد كمية متاحة من هذه القطعة للتسجيل في الهوالك.", message);
    Equal(0, w.Store.Find<Product>(productId)!.Quantity);
    Equal(0, await w.Store.ReadAsync(s => s.All<DamagedItem>().Count));
});
await Test("one unreserved unit can be damaged when one of two units is reserved", async w =>
{
    var productId = await w.Suit(quantity: 2);
    await w.Book(await w.Customer(), productId, 3, 5);
    await w.DamagedItems.RegisterAsync(productId, "تمزق", "");
    Equal(0, w.Store.Find<Product>(productId)!.Quantity);
    Equal(1, await w.Store.ReadAsync(s => s.All<DamagedItem>().Count));
    var message = await RejectsWithMessage(() => w.DamagedItems.RegisterAsync(productId, "بقعة", ""));
    Equal("لا توجد كمية متاحة من هذه القطعة للتسجيل في الهوالك.", message);
    Equal(0, w.Store.Find<Product>(productId)!.Quantity);
    Equal(1, await w.Store.ReadAsync(s => s.All<DamagedItem>().Count));
});
await Test("zero stock reports stock shortage and care restriction reports care state", async w =>
{
    var noStockId = await w.Suit(quantity: 0);
    var stockMessage = await RejectsWithMessage(() => w.DamagedItems.RegisterAsync(noStockId, "تمزق", ""));
    Equal("لا توجد كمية متاحة من هذه القطعة للتسجيل في الهوالك.", stockMessage);
    Equal(0, w.Store.Find<Product>(noStockId)!.Quantity);
    Equal(0, await w.Store.ReadAsync(s => s.All<DamagedItem>().Count));

    var careId = await w.Suit(code: "CARE-1", quantity: 2);
    await w.Inventory.SetCareAsync(careId, CareState.Cleaning);
    var careMessage = await RejectsWithMessage(() => w.DamagedItems.RegisterAsync(careId, "تمزق", ""));
    Equal("لا يمكن تسجيل هذه القطعة حاليًا لأنها تحت التجهيز أو الرعاية.", careMessage);
    Equal(2, w.Store.Find<Product>(careId)!.Quantity);
    Equal(0, await w.Store.ReadAsync(s => s.All<DamagedItem>().Count));
});
await Test("damaged-items workflow shows the service reservation reason to the employee", async w =>
{
    var productId = await w.Suit(quantity: 1);
    await w.Book(await w.Customer(), productId, 3, 5);
    var notifier = new RecordingNotifier();
    var dialogs = new NoopDialogService { ConfirmResult = true };
    var ui = new Ui(notifier, dialogs, new QuietUiSounds(), new TestErrorLog());
    var page = new DamagedItemsViewModel(ui, w.DamagedItems, w.Inventory, w.Images);
    await page.LoadAsync();
    page.SelectedProduct = w.Store.Find<Product>(productId);
    page.Reason = "تمزق";
    await page.RegisterCommand.ExecuteAsync(null);
    Check(notifier.Messages.Any(m => m.Kind == ToastKind.Warning &&
        m.Message == "لا توجد كمية متاحة من هذه القطعة للتسجيل في الهوالك."),
        "employee notification must explain that the unit is reserved");
    Equal(0, w.Store.Find<Product>(productId)!.Quantity);
    Equal(0, await w.Store.ReadAsync(s => s.All<DamagedItem>().Count));
});
await Test("damaged product picker searches, filters eligibility, and returns only confirmed selection", async w =>
{
    var eligible = new Product { Id = 1, Code = "DAMAGE-BLACK-32", Name = "Black Trousers", Category = "Trousers", Size = "32", Color = "Black", Quantity = 3 };
    var alternate = new Product { Id = 6, Code = "DAMAGE-WHITE-S", Name = "White Shirt", Category = "Shirts", Size = "S", Color = "White", Quantity = 1 };
    var noStock = new Product { Id = 2, Code = "DAMAGE-ZERO", Name = "Zero stock", Category = "Trousers", Quantity = 0 };
    var archived = new Product { Id = 3, Code = "DAMAGE-ARCHIVE", Name = "Archived", Category = "Trousers", Quantity = 2, IsArchived = true };
    var retail = new Product { Id = 4, Code = "DAMAGE-RETAIL", Name = "Retail", Category = "Trousers", Quantity = 2, Kind = ProductKind.Retail };
    var care = new Product { Id = 5, Code = "DAMAGE-CARE", Name = "In care", Category = "Trousers", Quantity = 2, Care = CareState.Cleaning };
    var picker = new DamagedProductPickerViewModel(w.Images, [eligible, noStock, archived, retail, care, alternate], eligible.Id);
    Equal(2, picker.Products.Count);
    Equal(eligible, picker.SelectedProduct);
    Equal(null, picker.Products.Single(x => x.Product.Id == eligible.Id).ImagePath);
    picker.Search = "black trousers";
    Equal(1, picker.ResultCount);
    picker.Search = "DAMAGE-BLACK";
    Equal(1, picker.ResultCount);
    picker.Category = "Missing";
    Equal(0, picker.ResultCount);
    Equal(true, picker.ConfirmCommand.CanExecute(null));
    picker.Category = picker.Categories[0];
    bool? result = null;
    picker.CloseRequested += value => result = value;
    picker.ConfirmCommand.Execute(null);
    Equal(true, result);
    Equal(eligible, picker.SelectedProduct);
    var confirmedSelection = result == true ? picker.SelectedProduct : null;

    result = null;
    picker.CancelCommand.Execute(null);
    Equal(false, result);
    Equal(eligible, picker.SelectedProduct);
    picker.Selected = picker.Products.Single(x => x.Product.Id == alternate.Id);
    result = null;
    picker.CancelCommand.Execute(null);
    Equal(false, result);
    Equal(eligible, confirmedSelection);

    picker.Selected = null;
    Equal(false, picker.ConfirmCommand.CanExecute(null));
    var empty = new DamagedProductPickerViewModel(w.Images, []);
    Equal(0, empty.ResultCount);
    Equal(false, empty.ConfirmCommand.CanExecute(null));
});
await Test("damage history prevents changing rental kind and causes archive on removal", async w =>
{
    var productId = await w.Suit(quantity: 2);
    await w.DamagedItems.RegisterAsync(productId, "تمزق", "سجل محفوظ");
    var product = w.Store.Find<Product>(productId)!;
    await Rejects(() => w.Inventory.SaveAsync(new Product
    {
        Id = product.Id, Kind = ProductKind.Retail, Code = product.Code, Name = product.Name,
        Category = product.Category, SalePrice = 100m, Quantity = product.Quantity
    }));
    Equal(ProductKind.Rental, w.Store.Find<Product>(productId)!.Kind);
    Equal(RemoveOutcome.Archived, await w.Inventory.RemoveAsync(productId));
    Equal(1, await w.Store.ReadAsync(s => s.All<DamagedItem>().Count));
});
await Test("damaging stock is refused when every unit is committed", async w =>
{
    var productId = await w.Suit(quantity: 2);
    var customer = await w.Customer();
    await w.Bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = w.Day(3), ReturnDate = w.Day(5), Lines = [new(productId, 500m, Quantity: 2)] });
    await Rejects(() => w.DamagedItems.RegisterAsync(productId, "تمزق", ""));
    Equal(0, w.Store.Find<Product>(productId)!.Quantity);
    Equal(0, await w.Store.ReadAsync(s => s.All<DamagedItem>().Count));
});
await Test("cleaning buffer blocks the following day only", async w =>
{
    var (s, c) = (await w.Suit(quantity: 2), await w.Customer());
    var booking = await w.Bookings.SaveAsync(new BookingDraft { CustomerId = c, PickupDate = w.Day(5), ReturnDate = w.Day(8), Lines = [new(s, 500m, Quantity: 2)] });
    await MarkLegacyReservation(w, booking);
    await Rejects(() => w.Book(c, s, 9, 10));
    await Rejects(() => w.Book(c, s, 3, 4));
    await w.Book(c, s, 10, 11);
    await w.Book(c, s, 2, 3);
});
await Test("buffer of zero allows back-to-back bookings", async w =>
{
    await w.Settings.SaveAsync(new ShopSettings { ShopName = "x", CleaningBufferDays = 0 });
    var (s, c) = (await w.Suit(), await w.Customer());
    var booking = await w.Book(c, s, 5, 8);
    await MarkLegacyReservation(w, booking);
    await w.Book(c, s, 9, 10);
});
await Test("a different suit and a cancelled booking do not block", async w =>
{
    var (s1, s2, c) = (await w.Suit(), await w.Suit("S2"), await w.Customer());
    var id = await w.Book(c, s1, 5, 8);
    await w.Book(c, s2, 5, 8);
    await w.Bookings.CancelAsync(id, "تأجلت المناسبة");
    await w.Book(c, s1, 5, 8);
});
await Test("editing a booking does not conflict with itself", async w =>
{
    var (s, c) = (await w.Suit(), await w.Customer());
    var id = await w.Book(c, s, 5, 8);
    await w.Bookings.SaveAsync(new BookingDraft { Id = id, CustomerId = c, PickupDate = w.Day(6), ReturnDate = w.Day(9), Lines = { new BookingLine(s, 500) } });
});
await Test("a suit that was not returned stays blocked", async w =>
{
    var (s, c) = (await w.Suit(), await w.Customer());
    var id = await w.Book(c, s, 0, 1);
    await w.Bookings.MarkReadyAsync(id);
    await w.Bookings.DeliverAsync(id);
    w.Clock.Now = w.Clock.Now.AddDays(5);
    await Rejects(() => w.Book(c, s, 0, 2));
    var booking = await w.Bookings.GetAsync(id);
    Check(booking.IsLateReturn(w.Day(0)));
    Equal(ProductStatus.Late, (await w.Inventory.ListAsync())[0].Status);
});
await Test("past pickup and reversed dates are rejected", async w =>
{
    var (s, c) = (await w.Suit(), await w.Customer());
    await Rejects(() => w.Book(c, s, -1, 2));
    await Rejects(() => w.Book(c, s, 4, 3));
});
await Test("suit under cleaning: blocked today, allowed later with a warning", async w =>
{
    var (s, c) = (await w.Suit(), await w.Customer());
    await w.Inventory.SetCareAsync(s, CareState.Cleaning);
    await Rejects(() => w.Book(c, s, 0, 1));
    var product = w.Store.Find<Product>(s)!;
    var result = Availability.Check(product, new List<Booking>(), w.Day(4), w.Day(5), w.Day(0), 1);
    Check(result.IsAvailable && result.Warning is not null);
});
await Test("legacy distant reservation leaves physical stock available today", async w =>
{
    var (s, c) = (await w.Suit(), await w.Customer());
    var future = await w.Book(c, s, 20, 22);
    await MarkLegacyReservation(w, future);
    Equal(ProductStatus.Available, (await w.Inventory.ListAsync())[0].Status);
    await w.Book(c, s, 1, 2);
    Equal(ProductStatus.Reserved, (await w.Inventory.ListAsync())[0].Status);
});

Console.WriteLine("Stocktake");
await Test("stocktake exports stay enabled across cached navigation, refresh, failures, and repeated runs", async w =>
{
    var notifier = new RecordingNotifier();
    var dialogs = new NoopDialogService();
    var log = new TestErrorLog();
    var printer = new RecordingReportPrinter();
    var page = new StocktakeViewModel(new Ui(notifier, dialogs, new QuietUiSounds(), log),
        w.Stocktake, w.Settings, printer, w.Clock);
    var changes = new List<string?>();
    page.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

    await page.LoadAsync();
    Check(!page.IsBusy && !page.HasReportTarget);
    Check(!page.ExportCommand.CanExecute(null) && !page.PrintCommand.CanExecute(null));

    await w.Suit(quantity: 2);
    await w.Stocktake.StartAsync("export lifecycle");
    var initialPage = new StocktakeViewModel(new Ui(notifier, dialogs, new QuietUiSounds(), log),
        w.Stocktake, w.Settings, printer, w.Clock);
    await initialPage.LoadAsync();
    Check(initialPage.HasReportTarget && initialPage.ExportCommand.CanExecute(null) && initialPage.PrintCommand.CanExecute(null),
        "commands should be available after the first load when a report target exists");
    Check(!initialPage.IsBusy);

    // Shell navigation caches the page instance and calls LoadAsync when returning to it.
    await page.LoadAsync();
    Check(changes.Contains(nameof(page.HasReportTarget)), "the computed target property must notify bindings when Running changes");
    Check(page.HasReportTarget && page.ExportCommand.CanExecute(null) && page.PrintCommand.CanExecute(null));
    Check(!page.IsBusy, "page loading must restore its busy state");

    await page.RefreshCommand.ExecuteAsync(null);
    Check(page.HasReportTarget && page.ExportCommand.CanExecute(null) && page.PrintCommand.CanExecute(null));

    var outputDirectory = Path.Combine(Path.GetTempPath(), $"SuitRentalStocktakeExport-{Guid.NewGuid():N}");
    dialogs.SaveFilePath = Path.Combine(outputDirectory, "stocktake.xlsx");
    await page.ExportCommand.ExecuteAsync(null);
    Check(log.Errors.Count == 1, "a failed file write should be reported through the existing UI error path");
    Check(!page.ExportCommand.IsRunning && page.ExportCommand.CanExecute(null), "failed export must release the command");

    Directory.CreateDirectory(outputDirectory);
    await page.ExportCommand.ExecuteAsync(null);
    await page.ExportCommand.ExecuteAsync(null);
    Check(File.Exists(dialogs.SaveFilePath), "Excel export should succeed repeatedly");
    Check(!page.ExportCommand.IsRunning && page.ExportCommand.CanExecute(null));

    printer.Failure = new IOException("simulated printer failure");
    await page.PrintCommand.ExecuteAsync(null);
    Equal(2, log.Errors.Count);
    Check(!page.PrintCommand.IsRunning && page.PrintCommand.CanExecute(null), "failed PDF/print command must become available again");
    printer.Failure = null;
    await page.PrintCommand.ExecuteAsync(null);
    await page.PrintCommand.ExecuteAsync(null);
    Equal(3, printer.Calls);
    Check(!page.PrintCommand.IsRunning && page.PrintCommand.CanExecute(null));
    Check(!page.IsBusy, "export completion must not leave the cached page busy");

    Directory.Delete(outputDirectory, recursive: true);
});
await Test("starting a count freezes recorded quantities for every active product", async w =>
{
    var product = await w.Suit(quantity: 3);
    await w.Inventory.SaveAsync(new Product { Kind = ProductKind.Retail, Code = "R1", Name = "قميص", Category = "c", SalePrice = 50, Quantity = 7 });
    var id = await w.Stocktake.StartAsync("جرد نهاية الشهر");
    var detail = await w.Stocktake.GetAsync(id);
    Equal(2, detail.Lines.Count);
    Equal(3, detail.Lines.Single(x => x.Item.ProductId == product).Item.SystemQuantity);
    Equal(7, detail.Lines.Single(x => x.Item.ProductKindSnapshot == ProductKind.Retail).Item.SystemQuantity);
    Check(detail.AddedSince == 0);
    var message = await RejectsWithMessage(() => w.Stocktake.StartAsync(""));
    Check(message.Contains("جرد جارٍ"), message);
});
await Test("delivered stock is not deducted twice during stocktake", async w =>
{
    var product = await w.Suit(quantity: 4);
    var booking = await w.Book(await w.Customer(), product, 0, 2, 500, 100);
    await w.Bookings.MarkReadyAsync(booking);
    await w.Bookings.DeliverAsync(booking);
    var id = await w.Stocktake.StartAsync("");
    var line = (await w.Stocktake.GetAsync(id)).Lines.Single();
    Equal(3, line.Item.SystemQuantity);
    Equal(0, line.Item.OutQuantity);
    Equal(3, line.Item.ExpectedQuantity);
    await w.Stocktake.SetCountedAsync(id, product, 2, "الكم الأيسر مفقود");
    Equal(-1, (await w.Stocktake.GetAsync(id)).Lines.Single().Item.Difference);
    var result = await w.Stocktake.CompleteAsync(id, false);
    Equal(1, result.Shortage); Equal(0, result.Surplus);
    Equal(2, w.Store.Find<Product>(product)!.Quantity);
    await Rejects(() => w.Stocktake.SetCountedAsync(id, product, 5, ""));
});
await Test("a count taken before a stock change is refused until it is retaken", async w =>
{
    var product = await w.Suit(quantity: 2);
    var id = await w.Stocktake.StartAsync("");
    await w.Stocktake.SetCountedAsync(id, product, 2, "");
    await w.Sales.CreateAsync(new SaleDraft { Lines = { new SaleLine(product, 1, 100) } });
    await Rejects(() => w.Stocktake.CompleteAsync(id, false));
    await w.Stocktake.SetCountedAsync(id, product, 2, "");
    var result = await w.Stocktake.CompleteAsync(id, false);
    Equal(1, result.Surplus);
    Equal(2, w.Store.Find<Product>(product)!.Quantity);
});
await Test("marking the rest as matching completes the board", async w =>
{
    var p1 = await w.Suit("S1", quantity: 2);
    var p2 = await w.Suit("S2", quantity: 5);
    var id = await w.Stocktake.StartAsync("");
    await w.Stocktake.SetCountedAsync(id, p1, 1, "");
    Equal(1, await w.Stocktake.MarkRemainingMatchingAsync(id));
    var lines = (await w.Stocktake.GetAsync(id)).Lines;
    Equal(5, lines.Single(x => x.Item.ProductId == p2).Item.CountedQuantity);
    var result = await w.Stocktake.CompleteAsync(id, false);
    Equal(1, result.Shortage);
    Equal(1, w.Store.Find<Product>(p1)!.Quantity);
    Equal(5, w.Store.Find<Product>(p2)!.Quantity);
});
await Test("completing refuses while lines are uncounted unless asked to post only the counted", async w =>
{
    var p1 = await w.Suit("S1", quantity: 3);
    var p2 = await w.Suit("S2", quantity: 3);
    var id = await w.Stocktake.StartAsync("");
    await w.Stocktake.SetCountedAsync(id, p1, 4, "");
    var message = await RejectsWithMessage(() => w.Stocktake.CompleteAsync(id, false));
    Check(message.Contains("لم تُعدّ"), message);
    await w.Stocktake.CompleteAsync(id, true);
    Equal(4, w.Store.Find<Product>(p1)!.Quantity);
    Equal(3, w.Store.Find<Product>(p2)!.Quantity);
});
await Test("cancelling closes the count without touching quantities", async w =>
{
    var product = await w.Suit(quantity: 2);
    var id = await w.Stocktake.StartAsync("");
    await w.Stocktake.SetCountedAsync(id, product, 9, "");
    await w.Stocktake.CancelAsync(id, "ضياع العد");
    Equal(2, w.Store.Find<Product>(product)!.Quantity);
    await Rejects(() => w.Stocktake.SetCountedAsync(id, product, 1, ""));
    await Rejects(() => w.Stocktake.CompleteAsync(id, false));
    var report = await w.Stocktake.BuildReportAsync(id);
    Check(report.Tables.All(t => t.Rows.All(row => row.Length == t.Headers.Count)));
});
await Test("posting cannot push rental stock below what open bookings hold", async w =>
{
    var product = await w.Suit(quantity: 3);
    var customer = await w.Customer();
    var bookingId = await w.Bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = w.Day(3), ReturnDate = w.Day(5), Lines = { new BookingLine(product, 500, Quantity: 2) } });
    await MarkLegacyReservation(w, bookingId);
    var id = await w.Stocktake.StartAsync("");
    await w.Stocktake.SetCountedAsync(id, product, 0, "");
    await Rejects(() => w.Stocktake.CompleteAsync(id, false));
    Equal(3, w.Store.Find<Product>(product)!.Quantity);
});
await Test("products in an open count cannot be removed; past counts force archiving", async w =>
{
    var product = await w.Suit(quantity: 1);
    var id = await w.Stocktake.StartAsync("");
    await Rejects(() => w.Inventory.RemoveAsync(product));
    await Rejects(() => w.Inventory.SaveAsync(new Product
    {
        Id = product, Kind = ProductKind.Retail, Code = "S1", Name = "x", Category = "c", SalePrice = 10, Quantity = 1
    }));
    await w.Stocktake.CancelAsync(id, "");
    Equal(RemoveOutcome.Archived, await w.Inventory.RemoveAsync(product));
});
await Test("the stocktake report lists differences and every line with matching columns", async w =>
{
    var product = await w.Suit(quantity: 3);
    var id = await w.Stocktake.StartAsync("");
    await w.Stocktake.SetCountedAsync(id, product, 2, "كم شارب");
    var report = await w.Stocktake.BuildReportAsync(id);
    Check(report.Tables.All(t => t.Rows.All(row => row.Length == t.Headers.Count)), "column mismatch");
    Equal(1, report.Tables[0].Rows.Count);
    Check(report.Metrics.Single(m => m.Label == "نقص").Value == "1");
});
await Test("stocktake actions demand their permissions", async w =>
{
    var product = await w.Suit(quantity: 1);
    Authorization.SignIn(new Employee { Id = 77, IsOwner = false, IsActive = true, PermissionsJson = Authorization.WritePermissions(["ViewStocktake"]) });
    await w.Stocktake.OverviewAsync();
    await Rejects(() => w.Stocktake.StartAsync(""));
    Authorization.SignIn(new Employee { Id = 78, IsOwner = false, IsActive = true, PermissionsJson = Authorization.WritePermissions(["PerformStocktake"]) });
    var id = await w.Stocktake.StartAsync("");
    await Rejects(() => w.Stocktake.ListAsync());
    await Rejects(() => w.Stocktake.BuildReportAsync(id));
});

Console.WriteLine("Lifecycle");
await Test("confirmed booking deducts stock once and cancellation restores it once", async w =>
{
    var (s, c) = (await w.Suit(quantity: 3), await w.Customer());
    var id = await w.Bookings.SaveAsync(new BookingDraft { CustomerId = c, PickupDate = w.Day(5), ReturnDate = w.Day(7), Lines = [new(s, 500, Quantity: 2)] });
    Equal(1, w.Store.Find<Product>(s)!.Quantity);
    await w.Bookings.GetAsync(id);
    Equal(1, w.Store.Find<Product>(s)!.Quantity);
    await w.Bookings.CancelAsync(id, "test");
    Equal(3, w.Store.Find<Product>(s)!.Quantity);
    await Rejects(() => w.Bookings.CancelAsync(id, "again"));
    Equal(3, w.Store.Find<Product>(s)!.Quantity);
});
await Test("insufficient stock rejects booking atomically", async w =>
{
    var (s, c) = (await w.Suit(quantity: 1), await w.Customer());
    await Rejects(() => w.Bookings.SaveAsync(new BookingDraft { CustomerId = c, PickupDate = w.Day(5), ReturnDate = w.Day(7), Lines = [new(s, 500, Quantity: 2)] }));
    Equal(1, w.Store.Find<Product>(s)!.Quantity);
    Equal(0, (await w.Bookings.ListAsync()).Count);
});
await Test("outfit units deduct each selected component by its unit count", async w =>
{
    var (jacket, trousers, customer) = (await w.Suit("OUTFIT-J", quantity: 5), await w.Suit("OUTFIT-T", quantity: 4), await w.Customer());
    var outfitId = await w.Store.WriteAsync(s =>
    {
        var outfit = new ReadyMadeOutfit { Name = "Two component outfit", PricingMode = OutfitPricingMode.Fixed, FixedPrice = 900m };
        s.Add(outfit);
        var first = new ReadyMadeOutfitComponent { OutfitId = outfit.Id, ProductId = jacket, IsRequired = true };
        var second = new ReadyMadeOutfitComponent { OutfitId = outfit.Id, ProductId = trousers, IsRequired = true };
        s.Add(first); s.Add(second); outfit.Components.AddRange([first, second]);
        return outfit.Id;
    });
    var outfit = await w.Store.ReadAsync(s => s.Require<ReadyMadeOutfit>(outfitId, "missing outfit"));
    var products = await w.Inventory.ListAsync();
    BookingProductSnapshot Snap(int id)
    {
        var p = products.Single(x => x.Product.Id == id).Product;
        return new(p.Id, p.Code, p.Name, p.RentalPrice, p.Category, p.Kind, p.Size, p.Color);
    }
    var composition = new BookingComposition { OutfitId = outfit.Id, OutfitName = outfit.Name, PricingMode = outfit.PricingMode,
        OriginalConfiguredPrice = outfit.FixedPrice!.Value, Units = 2,
        OriginalComponents = outfit.Components.Select(c => new BookingOutfitComponent(c.Id, Snap(c.ProductId), true)).ToList() };
    var id = await w.Bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = w.Day(5), ReturnDate = w.Day(7), OutfitCompositions = [composition] });
    Equal(3, w.Store.Find<Product>(jacket)!.Quantity);
    Equal(2, w.Store.Find<Product>(trousers)!.Quantity);
    await w.Bookings.GetAsync(id);
    Equal(3, w.Store.Find<Product>(jacket)!.Quantity);
    Equal(2, w.Store.Find<Product>(trousers)!.Quantity);
});
await Test("partial and full returns restore only each newly returned unit", async w =>
{
    var (s, c) = (await w.Suit(quantity: 3), await w.Customer());
    var id = await w.Bookings.SaveAsync(new BookingDraft { CustomerId = c, PickupDate = w.Day(0), ReturnDate = w.Day(3), Lines = [new(s, 500, Quantity: 3)] });
    await w.Bookings.MarkReadyAsync(id); await w.Bookings.DeliverAsync(id);
    await w.Bookings.ReturnAsync(id, [new ReturnChoice(s, CareState.Cleaning, 1)]);
    Equal(1, w.Store.Find<Product>(s)!.Quantity);
    await w.Bookings.ReturnAsync(id, [new ReturnChoice(s, CareState.Cleaning, 2)]);
    Equal(3, w.Store.Find<Product>(s)!.Quantity);
    Equal(BookingStatus.Returned, (await w.Bookings.GetAsync(id)).Status);
});
await Test("partial return does not implicitly return omitted product lines", async w =>
{
    var (jacket, shirt, customer) = (await w.Suit("RETURN-J", quantity: 2), await w.Suit("RETURN-S", quantity: 2), await w.Customer());
    var id = await w.Bookings.SaveAsync(new BookingDraft { CustomerId = customer, PickupDate = w.Day(0), ReturnDate = w.Day(3),
        Lines = [new(jacket, 500m, Quantity: 2), new(shirt, 500m, Quantity: 2)] });
    await w.Bookings.MarkReadyAsync(id); await w.Bookings.DeliverAsync(id);
    await w.Bookings.ReturnAsync(id, [new ReturnChoice(jacket, CareState.Cleaning, 1)]);
    Equal(1, w.Store.Find<Product>(jacket)!.Quantity);
    Equal(0, w.Store.Find<Product>(shirt)!.Quantity);
    var saved = await w.Bookings.GetAsync(id);
    Equal(1, saved.Items.Single(x => x.ProductId == jacket).ReturnedQuantity);
    Equal(0, saved.Items.Single(x => x.ProductId == shirt).ReturnedQuantity);
});
await Test("full cycle: reserved, preparing, ready, delivered, returned", async w =>
{
    var (s, c) = (await w.Suit(), await w.Customer());
    var id = await w.Book(c, s, 0, 2);
    await Rejects(() => w.Bookings.DeliverAsync(id));
    await w.Bookings.StartPreparingAsync(id);
    await w.Bookings.MarkReadyAsync(id);
    await w.Bookings.DeliverAsync(id);
    await Rejects(() => w.Bookings.CancelAsync(id, "x"));
    await Rejects(() => w.Inventory.SetCareAsync(s, CareState.None));
    await w.Bookings.ReturnAsync(id, Array.Empty<ReturnChoice>(), 100, "تأخير");
    var b = await w.Bookings.GetAsync(id);
    Equal(BookingStatus.Returned, b.Status);
    Equal(600m, b.Total);
    Equal(CareState.Cleaning, w.Store.Find<Product>(s)!.Care);
});
await Test("return can send a suit to maintenance", async w =>
{
    var (s, c) = (await w.Suit(quantity: 2), await w.Customer());
    var id = await w.Book(c, s, 0, 2);
    await w.Bookings.MarkReadyAsync(id);
    await w.Bookings.DeliverAsync(id);
    await w.Bookings.ReturnAsync(id, new[] { new ReturnChoice(s, CareState.Maintenance) });
    Equal(CareState.Maintenance, w.Store.Find<Product>(s)!.Care);
    Equal(1, w.Store.Find<Product>(s)!.Quantity);
    var damagedId = await w.Store.ReadAsync(session => session.All<DamagedItem>().Single().Id);
    await w.DamagedItems.ReturnRepairedAsync(damagedId);
    Equal(2, w.Store.Find<Product>(s)!.Quantity);
    Equal(CareState.None, w.Store.Find<Product>(s)!.Care);
});
await Test("early delivery is refused when it runs into another booking", async w =>
{
    var (s, c) = (await w.Suit(quantity: 2), await w.Customer());
    var earlier = await w.Book(c, s, 1, 2);
    var later = await w.Book(c, s, 6, 8);
    await MarkLegacyReservation(w, earlier);
    await MarkLegacyReservation(w, later);
    await w.Store.WriteAsync(session => { session.Require<Product>(s, "missing").Quantity = 1; return true; });
    await w.Bookings.MarkReadyAsync(later);
    await Rejects(() => w.Bookings.DeliverAsync(later));
});
await Test("expired booking cannot be delivered", async w =>
{
    var (s, c) = (await w.Suit(), await w.Customer());
    var id = await w.Book(c, s, 0, 1);
    await w.Bookings.MarkReadyAsync(id);
    w.Clock.Now = w.Clock.Now.AddDays(3);
    await Rejects(() => w.Bookings.DeliverAsync(id));
});
await Test("delivered booking: suits are fixed, return date can move only into free days", async w =>
{
    var (s1, s2, c) = (await w.Suit(quantity: 2), await w.Suit("S2"), await w.Customer());
    var id = await w.Book(c, s1, 0, 1);
    await w.Book(c, s1, 6, 7);
    await w.Bookings.MarkReadyAsync(id);
    await w.Bookings.DeliverAsync(id);
    BookingDraft Edit(int to, int suit) => new() { Id = id, CustomerId = c, PickupDate = w.Day(0), ReturnDate = w.Day(to), Lines = { new BookingLine(suit, 500) } };
    await Rejects(() => w.Bookings.SaveAsync(Edit(1, s2)));
    await w.Bookings.SaveAsync(Edit(6, s1));
    await w.Bookings.SaveAsync(Edit(4, s1));
});
await Test("cancellation needs a reason and records it", async w =>
{
    var (s, c) = (await w.Suit(), await w.Customer());
    var id = await w.Book(c, s, 3, 4, 500, 200);
    await Rejects(() => w.Bookings.CancelAsync(id, "  "));
    await Rejects(() => w.Bookings.CancelAsync(id, "x", 300));
    await w.Bookings.CancelAsync(id, "سفر", 150);
    var b = await w.Bookings.GetAsync(id);
    Equal(50m, b.Collected);
    Equal(0m, b.Remaining);
    Equal("سفر", b.CancelReason);
});

Console.WriteLine("Money");
await Test("total, deposit, collected and remaining stay distinct", async w =>
{
    var (s1, s2, c) = (await w.Suit(rent: 600.50m), await w.Suit("S2", 399.50m), await w.Customer());
    var id = await w.Bookings.SaveAsync(new BookingDraft
    {
        CustomerId = c, PickupDate = w.Day(1), ReturnDate = w.Day(2),
        Lines = { new BookingLine(s1, 600.50m), new BookingLine(s2, 399.50m) }, Discount = 100, ExtraCharges = 50, Deposit = 300
    });
    var b = await w.Bookings.GetAsync(id);
    Equal(950m, b.Total); Equal(300m, b.Collected); Equal(650m, b.Remaining); Equal(PaymentState.Partial, b.PaymentState);
    await w.Bookings.AddPaymentAsync(id, 650, PaymentKind.Payment, PaymentMethod.Cash);
    Equal(PaymentState.Paid, b.PaymentState); Equal(300m, b.DepositCollected);
});
await Test("overpayment, over-refund, big deposit and big discount are rejected", async w =>
{
    var (s, c) = (await w.Suit(), await w.Customer());
    await Rejects(() => w.Book(c, s, 1, 2, 500, 501));
    var id = await w.Book(c, s, 1, 2, 500, 100);
    await Rejects(() => w.Bookings.AddPaymentAsync(id, 401, PaymentKind.Payment, PaymentMethod.Cash));
    await Rejects(() => w.Bookings.AddPaymentAsync(id, 101, PaymentKind.Refund, PaymentMethod.Cash));
    await Rejects(() => w.Bookings.AddPaymentAsync(id, 0, PaymentKind.Payment, PaymentMethod.Cash));
    await Rejects(() => w.Bookings.SaveAsync(new BookingDraft { Id = id, CustomerId = c, PickupDate = w.Day(1), ReturnDate = w.Day(2), Lines = { new BookingLine(s, 500) }, Discount = 600 }));
    await Rejects(() => w.Bookings.SaveAsync(new BookingDraft { Id = id, CustomerId = c, PickupDate = w.Day(1), ReturnDate = w.Day(2), Lines = { new BookingLine(s, 50) } }));
});
await Test("revenue report separates booked value from cash", async w =>
{
    var (s, c) = (await w.Suit(rent: 1000m), await w.Customer());
    await w.Book(c, s, 1, 2, 1000, 250);
    var r = await w.Reports.BuildAsync(ReportType.Revenue, w.Day(-1), w.Day(5));
    string M(string label) => r.Metrics.Single(m => m.Label == label).Value;
    Equal(Ar.Money(1000), M("قيمة حجوزات الفترة"));
    Equal(Ar.Money(250), M("صافي النقدية الداخلة"));
    Equal(Ar.Money(750), M("متبقٍ على العملاء الآن"));
});

Console.WriteLine("Inventory, customers, sales");
await Test("product codes are unique and required fields checked", async w =>
{
    await w.Suit("A1");
    await Rejects(() => w.Suit("a1"));
    await Rejects(() => w.Suit(""));
    await Rejects(() => w.Suit("A2", 0));
    Equal("SR-001", await w.Inventory.SuggestCodeAsync(ProductKind.Rental));
});
await Test("replacing and removing an image deletes the old file", async w =>
{
    var id = await w.Inventory.SaveAsync(new Product { Code = "I", Name = "n", Category = "c", RentalPrice = 1 }, "a.png");
    var p = w.Store.Find<Product>(id)!;
    Equal("img1.png", p.ImageFile);
    await w.Inventory.SaveAsync(p, "b.png");
    Check(w.Images.Deleted.Contains("img1.png"));
    await w.Inventory.SaveAsync(p, removeImage: true);
    Check(w.Images.Deleted.Contains("img2.png") && p.ImageFile is null);
});
await Test("a failed save removes the newly copied image", async w =>
{
    await Rejects(() => w.Inventory.SaveAsync(new Product { Code = "", Name = "n" }, "a.png"));
    Check(w.Images.Deleted.Contains("img1.png"));
});
await Test("unused product is deleted, used one is archived, open one is protected", async w =>
{
    var (s1, s2, c) = (await w.Suit(), await w.Suit("S2"), await w.Customer());
    Equal(RemoveOutcome.Deleted, await w.Inventory.RemoveAsync(s2));
    var id = await w.Book(c, s1, 1, 2);
    await Rejects(() => w.Inventory.RemoveAsync(s1));
    await w.Bookings.CancelAsync(id, "x");
    Equal(RemoveOutcome.Archived, await w.Inventory.RemoveAsync(s1));
    await Rejects(() => w.Book(c, s1, 5, 6));
});
await Test("phone numbers are normalised and unique", async w =>
{
    await w.Customer("٠١٠ ١٢٣٤ ٥٦٧٨");
    Equal("01012345678", w.Store.All<Customer>()[0].Phone);
    await Rejects(() => w.Customer("01012345678", "آخر"));
    await Rejects(() => w.Customer("123", "آخر"));
});
await Test("measurements keep history and skip unchanged values", async w =>
{
    var c = new Customer { FullName = "سالم", Phone = "01112345678" };
    c.Id = await w.Customers.SaveAsync(c, new Measurement { Chest = 100 });
    await w.Customers.SaveAsync(c, new Measurement { Chest = 100 });
    w.Clock.Now = w.Clock.Now.AddDays(1);
    await w.Customers.SaveAsync(c, new Measurement { Chest = 104 });
    var saved = (await w.Customers.GetProfileAsync(c.Id)).Customer;
    Equal(2, saved.Measurements.Count);
    Equal<decimal?>(104, saved.LatestMeasurement!.Chest);
    await Rejects(() => w.Customers.SaveAsync(c, new Measurement { Chest = 900 }));
});
await Test("customer with history cannot be deleted", async w =>
{
    var (s, c) = (await w.Suit(), await w.Customer());
    await w.Book(c, s, 1, 2);
    await Rejects(() => w.Customers.DeleteAsync(c));
});
await Test("sale reduces stock, void restores it", async w =>
{
    var id = await w.Inventory.SaveAsync(new Product { Kind = ProductKind.Retail, Code = "R", Name = "قميص", Category = "c", SalePrice = 100, Quantity = 3 });
    await Rejects(() => w.Sales.CreateAsync(new SaleDraft { Lines = { new SaleLine(id, 4, 100) } }));
    var sale = await w.Sales.CreateAsync(new SaleDraft { Lines = { new SaleLine(id, 2, 100) }, Discount = 20 });
    Equal(1, w.Store.Find<Product>(id)!.Quantity);
    Equal(180m, w.Store.Find<Sale>(sale)!.Total);
    await w.Sales.VoidAsync(sale);
    await Rejects(() => w.Sales.VoidAsync(sale));
    Equal(3, w.Store.Find<Product>(id)!.Quantity);
});
await Test("sales invoice catalog filters by product kind, care state, category, and search", w =>
{
    var retail = new Product { Id = 1, Kind = ProductKind.Retail, Code = "RT-101", Name = "حزام جلد", Category = "إكسسوارات", Color = "بني", SalePrice = 250, Quantity = 3 };
    var rental = new Product { Id = 2, Kind = ProductKind.Rental, Code = "SR-202", Name = "بدلة كحلي", Category = "بدل", Size = "52", Color = "كحلي", SalePrice = 3200, Quantity = 2 };
    var cared = new Product { Id = 3, Kind = ProductKind.Rental, Code = "SR-303", Name = "بدلة رمادي", Category = "بدل", SalePrice = 2800, Quantity = 1, Care = CareState.Cleaning };
    var editor = new SaleEditorViewModel(TestUi(new RecordingNotifier()), w.Sales,
        new[] { retail, rental, cared }.Select(product => new SellChoice(product, null)));
    Equal(3, editor.Products.Count);
    Equal("كل الحالات", editor.CareFilter.Label); Equal("كل التصنيفات", editor.CategoryFilter.Label);

    editor.ProductTypeFilter = SaleProductTypeFilter.Retail;
    Equal(1, editor.Products.Count); Equal(1, editor.Products.Single().Product.Id);
    editor.ProductTypeFilter = SaleProductTypeFilter.All;
    editor.CareFilter = editor.CareFilters.Single(option => option.Value == CareState.Cleaning);
    Equal(1, editor.Products.Count); Equal(3, editor.Products.Single().Product.Id);
    editor.CareFilter = editor.CareFilters[0];
    editor.CategoryFilter = editor.CategoryFilters.Single(option => option.Value == "بدل");
    Equal(2, editor.Products.Count);
    editor.Search = "SR-202";
    Equal(1, editor.Products.Count); Equal(2, editor.Products.Single().Product.Id);
    editor.AddCommand.Execute(editor.Products.Single());
    Equal(1, editor.Lines.Count); Equal("بدل", editor.Lines.Single().Product.Category);
    editor.RemoveCommand.Execute(editor.Lines.Single());
    Equal(0, editor.Lines.Count);
    return Task.CompletedTask;
});
await Test("a booked suit cannot be sold; a sold suit cannot be booked", async w =>
{
    var (s1, s2, c) = (await w.Suit(), await w.Suit("S2"), await w.Customer());
    await w.Book(c, s1, 3, 4);
    await Rejects(() => w.Sales.CreateAsync(new SaleDraft { Lines = { new SaleLine(s1, 1, 3000) } }));
    await w.Sales.CreateAsync(new SaleDraft { Lines = { new SaleLine(s2, 1, 3000) } });
    await Rejects(() => w.Book(c, s2, 10, 11));
});

Console.WriteLine("Dashboard, reports, export, sample data");
await Test("analytics groups refunds by date and fills zero periods", w =>
{
    var d = w.Day(0); var p = new Product { Id = 1, Name = "Suit", Code = "A", Size = "50", Category = "Classic" };
    var b = new Booking { Id = 1, PickupDate = d, ReturnDate = d, Items = { new BookingItem { ProductId = 1, Product = p, Price = 100 } }, Payments = { new Payment { PaidAt = d.ToDateTime(new TimeOnly(12, 0)), Kind = PaymentKind.Deposit, Amount = 50 }, new Payment { PaidAt = d.AddDays(1).ToDateTime(new TimeOnly(12, 0)), Kind = PaymentKind.Refund, Amount = 20 } } };
    var result = AnalyticsService.Build(new[] { b }, Array.Empty<Sale>(), new[] { p }, d, d.AddDays(2), d);
    Equal("day", result.Grouping); Equal(3, result.Collection.Count); Equal(30m, result.Collected); Equal(-20m, result.Collection[1].Value); Equal(0m, result.Collection[2].Value);
    return Task.CompletedTask;
});
await Test("analytics net total reconciles when the best day exceeds the period", w =>
{
    var d=w.Day(0);
    var booking=new Booking { Id=1, PickupDate=d, ReturnDate=d, Payments={
        new Payment { PaidAt=d.ToDateTime(new TimeOnly(12,0)), Kind=PaymentKind.Deposit, Amount=8600 },
        new Payment { PaidAt=d.AddDays(1).ToDateTime(new TimeOnly(12,0)), Kind=PaymentKind.Refund, Amount=100 }
    }};
    var result=AnalyticsService.Build(new[]{booking},Array.Empty<Sale>(),Array.Empty<Product>(),d,d.AddDays(1),d);
    Equal(8600m,result.Collection.Max(x=>x.Value)); Equal(8500m,result.Collected);
    Equal(8600m,result.Gross); Equal(100m,result.Refunds);
    Equal(result.Collection.Sum(x=>x.Value),result.Collected);
    return Task.CompletedTask;
});
await Test("analytics ignores voided sales and cancelled booking demand", w =>
{
    var d = w.Day(0); var p = new Product { Id = 1, Name = "A", Code = "A", Size = "48", Category = "Classic" };
    var b = new Booking { Status = BookingStatus.Cancelled, PickupDate = d, ReturnDate = d, Items = { new BookingItem { ProductId = 1, Product = p, Price = 900 } } };
    var sale = new Sale { SoldAt = d.ToDateTime(new TimeOnly(12, 0)), IsVoided = true, Items = { new SaleItem { Quantity = 1, UnitPrice = 400 } } };
    var result = AnalyticsService.Build(new[] { b }, new[] { sale }, new[] { p }, d, d, d);
    Equal(0, result.TopSuits.Count); Equal(0m, result.Collected); return Task.CompletedTask;
});
await Test("analytics groups stock states and percentages total one hundred", w =>
{
    var d = w.Day(0); var free = new Product { Id = 1, Quantity = 1 }; var ready = new Product { Id = 2, Quantity = 1 };
    var b = new Booking { Id = 8, PickupDate = d, ReturnDate = d, Status = BookingStatus.Ready, Items = { new BookingItem { ProductId = 2, Product = ready } } };
    var result = AnalyticsService.Build(new[] { b }, Array.Empty<Sale>(), new[] { free, ready, new Product { Quantity = 0 }, new Product { IsArchived = true } }, d, d, d);
    Equal(2, result.SuitTotal); Equal(100m, result.Statuses.Sum(x => x.Percent)); Equal(2, result.Statuses.Count(x => x.Count > 0));
    return Task.CompletedTask;
});
await Test("analytics single status is a complete slice and zero inventory is safe", w =>
{
    var d=w.Day(0);var only=new Product { Id=1, Quantity=1 };
    var one=AnalyticsService.Build(Array.Empty<Booking>(),Array.Empty<Sale>(),new[]{only},d,d,d);
    Equal(1,one.Statuses.Count);Equal(100m,one.Statuses[0].Percent);Equal(1,one.SuitTotal);
    var empty=AnalyticsService.Build(Array.Empty<Booking>(),Array.Empty<Sale>(),Array.Empty<Product>(),d,d,d);
    Equal(0,empty.SuitTotal);Equal(0,empty.Statuses.Count);
    return Task.CompletedTask;
});
await Test("analytics groups by week and month and returns empty snapshots", w =>
{
    var d = w.Day(0); Equal("week", AnalyticsService.Build(Array.Empty<Booking>(), Array.Empty<Sale>(), Array.Empty<Product>(), d, d.AddDays(31), d).Grouping);
    var result = AnalyticsService.Build(Array.Empty<Booking>(), Array.Empty<Sale>(), Array.Empty<Product>(), d, d.AddDays(120), d);
    Equal("month", result.Grouping); Check(result.Collection.Count > 1 && result.Collection.All(x => x.Value == 0)); return Task.CompletedTask;
});
await Test("sample data fills the dashboard and can be removed", async w =>
{
    await w.Samples.AddAsync();
    var d = await w.Dashboard.LoadAsync();
    Equal(1, d.DeliveriesToday.Count); Equal(1, d.ReturnsToday.Count); Equal(2, d.Upcoming.Count);
    Check(d.Outstanding > 0);
    await Rejects(() => w.Samples.AddAsync());
    await w.Samples.RemoveAsync();
    Check(await w.Settings.IsEmptyAsync());
    Equal(0, w.Store.All<Booking>().Count);
});
await Test("removing sample data keeps records that real bookings use", async w =>
{
    await w.Samples.AddAsync();
    var sample = w.Store.All<Product>().First(p => p.Code == "DEMO-302");
    var real = await w.Customer();
    await w.Book(real, sample.Id, 15, 16, sample.RentalPrice);
    await w.Samples.RemoveAsync();
    Equal(1, w.Store.All<Product>().Count);
    Equal(1, w.Store.All<Booking>().Count);
    Check(!sample.IsSample);
});
await Test("every report builds and exports a valid workbook", async w =>
{
    await w.Samples.AddAsync();
    foreach (var type in Enum.GetValues<ReportType>())
    {
        var r = await w.Reports.BuildAsync(type, w.Day(-30), w.Day(30));
        Check(r.Tables.Count > 0 && r.Tables.All(t => t.Rows.All(row => row.Length == t.Headers.Count)), $"{type}: column mismatch");
        var path = Path.Combine(Environment.GetEnvironmentVariable("SR_EXPORT_DIR") ?? Path.GetTempPath(), $"report-{type}.xlsx");
        XlsxExporter.Save(r, path);
        using var zip = ZipFile.OpenRead(path);
        foreach (var entry in zip.Entries) { using var s = entry.Open(); XDocument.Load(s); }
    }
});
await Test("report rejects a reversed period", async w => await Rejects(() => w.Reports.BuildAsync(ReportType.Bookings, w.Day(1), w.Day(0))));
await Test("week list stops at Friday", async w =>
{
    var (s, c) = (await w.Suit(quantity: 2), await w.Customer());
    await w.Book(c, s, 2, 2);  // Friday
    await w.Book(c, s, 4, 4);  // Sunday
    var r = await w.Reports.BuildAsync(ReportType.Bookings, w.Day(0), w.Day(10));
    Equal(1, r.Tables[0].Rows.Count);
});

Console.WriteLine("Booking composition pricing");
await Test("fixed outfit without modifications keeps its configured price", _ =>
{
    Equal(1500m, BookingCompositionPricing.Calculate(Composition()));
    return Task.CompletedTask;
});
await Test("fixed outfit replacement adds the rental price difference", _ =>
{
    var c = Composition();
    c.Replacements = [new(10, Snapshot(11, 150m))];
    Equal(1550m, BookingCompositionPricing.Calculate(c));
    return Task.CompletedTask;
});
await Test("fixed outfit supports multiple replacements", _ =>
{
    var c = Composition();
    c.Replacements = [new(10, Snapshot(11, 150m)), new(20, Snapshot(12, 250m))];
    Equal(1600m, BookingCompositionPricing.Calculate(c));
    return Task.CompletedTask;
});
await Test("fixed outfit removes one optional component at its original rental price", _ =>
{
    var c = Composition(); c.RemovedOptionalComponentIds = [30];
    Equal(1420m, BookingCompositionPricing.Calculate(c));
    return Task.CompletedTask;
});
await Test("fixed outfit removes multiple optional components", _ =>
{
    var c = Composition();
    c.OriginalComponents = c.OriginalComponents.Append(new(40, Snapshot(4, 40m), false)).ToList();
    c.RemovedOptionalComponentIds = [30, 40];
    Equal(1380m, BookingCompositionPricing.Calculate(c));
    return Task.CompletedTask;
});
await Test("fixed outfit combines replacements, removals, and independent items", _ =>
{
    var c = Composition();
    c.Replacements = [new(10, Snapshot(11, 150m))];
    c.RemovedOptionalComponentIds = [30];
    c.AdditionalProducts = [new(Snapshot(4, 120m))];
    Equal(1590m, BookingCompositionPricing.Calculate(c));
    return Task.CompletedTask;
});
await Test("sum-of-components outfit uses captured component prices", _ =>
{
    Equal(380m, BookingCompositionPricing.Calculate(Composition(OutfitPricingMode.SumOfComponents)));
    return Task.CompletedTask;
});
await Test("sum-of-components replacement uses replacement rental price", _ =>
{
    var c = Composition(OutfitPricingMode.SumOfComponents);
    c.Replacements = [new(10, Snapshot(11, 150m))];
    Equal(430m, BookingCompositionPricing.Calculate(c));
    return Task.CompletedTask;
});
await Test("sum-of-components removes optional component price", _ =>
{
    var c = Composition(OutfitPricingMode.SumOfComponents); c.RemovedOptionalComponentIds = [30];
    Equal(300m, BookingCompositionPricing.Calculate(c));
    return Task.CompletedTask;
});
await Test("additional products are charged separately", _ =>
{
    var c = Composition(OutfitPricingMode.SumOfComponents); c.AdditionalProducts = [new(Snapshot(4, 120m))];
    Equal(500m, BookingCompositionPricing.Calculate(c));
    return Task.CompletedTask;
});
await Test("required outfit components cannot be removed", _ =>
{
    var c = Composition(); c.RemovedOptionalComponentIds = [10];
    return RejectsComposition(() => BookingCompositionPricing.Calculate(c));
});
await Test("negative captured monetary values are rejected", _ =>
{
    var c = Composition(); c.AdditionalProducts = [new(Snapshot(4, -1m))];
    return RejectsComposition(() => BookingCompositionPricing.Calculate(c));
});
await Test("customization does not mutate the original outfit", _ =>
{
    var outfit = new ReadyMadeOutfit
    {
        Id = 1, Name = "Classic", PricingMode = OutfitPricingMode.Fixed, FixedPrice = 1500m,
        Components =
        [
            new() { Id = 10, ProductId = 1, IsRequired = true },
            new() { Id = 30, ProductId = 3, IsRequired = false }
        ]
    };
    var c = Composition(); c.Replacements = [new(10, Snapshot(11, 150m))]; c.RemovedOptionalComponentIds = [30];
    Equal(1470m, BookingCompositionPricing.Calculate(c));
    Equal("Classic", outfit.Name); Equal(1500m, outfit.FixedPrice);
    Equal(2, outfit.Components.Count); Equal(1, outfit.Components[0].ProductId); Equal(3, outfit.Components[1].ProductId);
    return Task.CompletedTask;
});
await Test("recalculating the same composition is deterministic", _ =>
{
    var c = Composition();
    c.Replacements = [new(10, Snapshot(11, 150m))]; c.RemovedOptionalComponentIds = [30];
    c.AdditionalProducts = [new(Snapshot(4, 120m))];
    Equal(1590m, BookingCompositionPricing.Calculate(c));
    Equal(1590m, BookingCompositionPricing.Calculate(c));
    return Task.CompletedTask;
});
await Test("duplicate selected products are rejected", _ =>
{
    var c = Composition(); c.AdditionalProducts = [new(Snapshot(1, 100m))];
    return RejectsComposition(() => BookingCompositionPricing.Calculate(c));
});

Console.WriteLine("Booking outfit price trust boundary");
await Test("booking outfit price displays are not editable input controls", _ =>
{
    var root = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (root is not null && !File.Exists(Path.Combine(root.FullName, "SuitRental.slnx"))) root = root.Parent;
    Check(root is not null, "could not locate the solution root for XAML verification");
    XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    foreach (var file in new[] { "BookingEditorView.xaml", "BookingReviewPageView.xaml" })
    {
        var document = XDocument.Load(Path.Combine(root!.FullName, "src", "SuitRental.Desktop", "Views", file));
        var outfitItems = document.Descendants(presentation + "ItemsControl")
            .Where(x => ((string?)x.Attribute("ItemsSource"))?.Contains("OutfitCompositions", StringComparison.Ordinal) == true &&
                x.Descendants(presentation + "WrapPanel").Any());
        Check(outfitItems.Any(), $"{file} has no outfit composition display");
        var templates = outfitItems.SelectMany(x => x.Elements(presentation + "ItemsControl.ItemTemplate")
            .SelectMany(t => t.Elements(presentation + "DataTemplate"))).ToList();
        Check(templates.All(t => !t.Descendants(presentation + "ItemsControl").Any() &&
            !t.Descendants(presentation + "ComboBox").Any() && !t.Descendants(presentation + "CheckBox").Any() &&
            !t.Descendants(presentation + "TextBox").Any()),
            $"{file} still exposes outfit component editing or detail rows");
        Check(templates.All(t => t.Descendants(presentation + "TextBlock").Any(x => (string?)x.Attribute("Text") == "{Binding OutfitName}") &&
            t.Descendants(presentation + "TextBlock").Any(x => (string?)x.Attribute("Text") == "{Binding TotalText}") &&
            t.Descendants().Any(x => x.Name.LocalName == "ProductImage" && (string?)x.Attribute("Path") == "{Binding ImagePath}")),
            $"{file} outfit cards are missing the name, calculated price, image, or responsive layout");
        Check(outfitItems.All(x => x.Descendants(presentation + "WrapPanel").Any()),
            $"{file} outfit cards are not arranged in a responsive wrapping layout");
        Check(templates.All(t => !t.Descendants().Any(x =>
            ((string?)x.Attribute("ItemsSource"))?.Contains("Components", StringComparison.Ordinal) == true ||
            ((string?)x.Attribute("Text"))?.Contains("SelectedPrice", StringComparison.Ordinal) == true ||
            ((string?)x.Attribute("Text"))?.Contains("PricingLabel", StringComparison.Ordinal) == true)),
            $"{file} outfit card includes component or technical pricing details");
    }
    var editor = XDocument.Load(Path.Combine(root!.FullName, "src", "SuitRental.Desktop", "Views", "BookingEditorView.xaml"));
    var review = XDocument.Load(Path.Combine(root.FullName, "src", "SuitRental.Desktop", "Views", "BookingReviewPageView.xaml"));
    var bookingViews = new[] { editor, review };
    Check(bookingViews.SelectMany(x => x.Descendants(presentation + "TextBox"))
        .All(x => !(((string?)x.Attribute("Text"))?.Contains("Price", StringComparison.Ordinal) == true)),
        "a booking screen exposes an editable price input");
    Check(typeof(LineEdit).GetProperty(nameof(LineEdit.Price))?.SetMethod is null,
        "the selected independent item price is writable in the booking ViewModel");
    var priceControls = editor.Descendants(presentation + "Border")
        .Where(x => (string?)x.Attribute("Style") == "{StaticResource BookingReadOnlyPrice}").ToList();
    Check(priceControls.Count >= 4, "booking editor item prices are missing the fixed green price display");
    Check(review.Descendants(presentation + "Border")
        .Any(x => (string?)x.Attribute("Style") == "{StaticResource BookingReadOnlyPrice}"),
        "booking review item prices are missing the fixed green price display");
    var createPage = XDocument.Load(Path.Combine(root.FullName, "src", "SuitRental.Desktop", "Views", "BookingCreationPageView.xaml"));
    var backButton = createPage.Descendants(presentation + "Button")
        .Single(x => ((string?)x.Attribute("Command"))?.Contains("BackCommand", StringComparison.Ordinal) == true);
    Check((string?)backButton.Attribute("Style") == "{StaticResource DangerButton}", "booking cancel button is not styled as a danger action");
    Check(createPage.Descendants(presentation + "Button").Any(x =>
        ((string?)x.Attribute("Command"))?.Contains("ReviewCommand", StringComparison.Ordinal) == true &&
        (string?)x.Attribute("Style") == "{StaticResource Primary}"), "booking confirmation lost its gold primary style");
    Check(!editor.Descendants(presentation + "Button").Any(x =>
        ((string?)x.Attribute("Command"))?.Contains("AdditionalProduct", StringComparison.Ordinal) == true),
        "booking editor still exposes an add/remove outfit component action");
    Check(!editor.Descendants(presentation + "Button").Any(x =>
        ((string?)x.Attribute("Content"))?.Contains("إضافة قطعة للطقم", StringComparison.Ordinal) == true),
        "booking editor still displays the add component button");
    var outfitTemplate = editor.Descendants(presentation + "ItemsControl")
        .Single(x => (string?)x.Attribute("ItemsSource") == "{Binding OutfitCompositions}")
        .Element(presentation + "ItemsControl.ItemTemplate")!.Element(presentation + "DataTemplate")!;
    var removeButton = outfitTemplate.Descendants(presentation + "Button").Single();
    Check(((string?)removeButton.Attribute("Command"))?.Contains("RemoveOutfitCommand", StringComparison.Ordinal) == true &&
        (string?)removeButton.Attribute("CommandParameter") == "{Binding}" &&
        (string?)removeButton.Attribute("Style") == "{StaticResource DangerButton}" &&
        (string?)removeButton.Attribute("ToolTip") == "إزالة الطقم من الحجز" &&
        removeButton.Descendants().Any(x => x.Name.LocalName == "Icon" && (string?)x.Attribute("Data") == "{StaticResource Icon.Trash2}"),
        "outfit card remove action is missing its specific command, red icon, or accessible label");
    var imageControl = outfitTemplate.Descendants().Single(x => x.Name.LocalName == "ProductImage");
    Check((string?)imageControl.Attribute("Path") == "{Binding ImagePath}", "outfit card does not use the resolved outfit image");
    var controlStyles = XDocument.Load(Path.Combine(root.FullName, "src", "SuitRental.Desktop", "Themes", "Controls.xaml"));
    XNamespace controls = "clr-namespace:SuitRental.Desktop.Controls";
    var productImageStyle = controlStyles.Descendants(presentation + "Style").Single(x =>
        (string?)x.Attribute("TargetType") == "c:ProductImage");
    Check(productImageStyle.Descendants(presentation + "Trigger").Any(x =>
        (string?)x.Attribute("Property") == "Source" && (string?)x.Attribute("Value") == "{x:Null}") &&
        productImageStyle.Descendants(controls + "Icon").Any(x => (string?)x.Attribute("Data") == "{StaticResource Icon.Shirt}"),
        "outfit thumbnail does not have the existing missing-image fallback");
    Check(!review.Descendants(presentation + "TextBlock").Any(x =>
        ((string?)x.Attribute("Text"))?.Contains("Components", StringComparison.Ordinal) == true ||
        ((string?)x.Attribute("Text"))?.Contains("SelectedPrice", StringComparison.Ordinal) == true),
        "booking review still exposes outfit component details");
    Check(!editor.Descendants(presentation + "TextBlock").Any(x =>
        ((string?)x.Attribute("Text"))?.Contains("ReviewComponents", StringComparison.Ordinal) == true ||
        ((string?)x.Attribute("Text"))?.Contains("PricingMode", StringComparison.Ordinal) == true),
        "booking editor summary still exposes component details or pricing implementation mode");
    Check(editor.Descendants(presentation + "Button").Any(x =>
        ((string?)x.Attribute("Command"))?.Contains("OpenOutfitPickerCommand", StringComparison.Ordinal) == true) &&
        editor.Descendants(presentation + "Button").Any(x =>
            ((string?)x.Attribute("Command"))?.Contains("OpenIndependentProductPickerCommand", StringComparison.Ordinal) == true),
        "outfit or independent rental product picker is missing");
    return Task.CompletedTask;
});
await Test("employee booking rejects a supplied ready-made outfit price override", async w =>
{
    var setup = await CreateFixedOutfit(w);
    Authorization.SignIn(new Employee { Id = 44, IsActive = true, IsOwner = false,
        PermissionsJson = Authorization.WritePermissions(["CreateBooking"]) });
    await Rejects(() => w.Bookings.SaveAsync(new BookingDraft
    {
        CustomerId = setup.CustomerId, PickupDate = w.Day(2), ReturnDate = w.Day(3),
        OutfitCompositions = [SpoofedComposition(setup.OutfitId, setup.ProductId, setup.ComponentId, 90000m)]
    }));
    Equal(0, await w.Store.ReadAsync(s => s.All<Booking>().Count));
});
await Test("owner booking cannot override a ready-made outfit price", async w =>
{
    var setup = await CreateFixedOutfit(w);
    await Rejects(() => w.Bookings.SaveAsync(new BookingDraft
    {
        CustomerId = setup.CustomerId, PickupDate = w.Day(2), ReturnDate = w.Day(3),
        OutfitCompositions = [SpoofedComposition(setup.OutfitId, setup.ProductId, setup.ComponentId, 77777m)]
    }));
    Equal(0, await w.Store.ReadAsync(s => s.All<Booking>().Count));
});
await Test("manipulated composition prices and labels cannot persist in an outfit booking", async w =>
{
    var setup = await CreateFixedOutfit(w, 640m, 120m);
    var request = SpoofedComposition(setup.OutfitId, setup.ProductId, setup.ComponentId, 123456m);
    request.PricingMode = OutfitPricingMode.SumOfComponents;
    request.OriginalComponents = [new(setup.ComponentId, Snapshot(setup.ProductId, 98765m), false)];
    await Rejects(() => w.Bookings.SaveAsync(new BookingDraft
    {
        CustomerId = setup.CustomerId, PickupDate = w.Day(2), ReturnDate = w.Day(3), OutfitCompositions = [request]
    }));
    Equal(0, await w.Store.ReadAsync(s => s.All<Booking>().Count));
});
await Test("valid outfit booking persists the trusted calculated price", async w =>
{
    var setup = await CreateFixedOutfit(w, 640m, 120m);
    var valid = new BookingComposition
    {
        OutfitId = setup.OutfitId, OutfitName = "Fixed outfit", PricingMode = OutfitPricingMode.Fixed,
        OriginalConfiguredPrice = 640m,
        OriginalComponents = [new(setup.ComponentId,
            new BookingProductSnapshot(setup.ProductId, "OUTFIT-COMP", "Outfit component", 120m,
                "Suits", ProductKind.Rental, "M", ""), true)]
    };
    var id = await w.Bookings.SaveAsync(new BookingDraft
    {
        CustomerId = setup.CustomerId, PickupDate = w.Day(2), ReturnDate = w.Day(3), OutfitCompositions = [valid]
    });
    var saved = await w.Store.ReadAsync(s => s.Require<Booking>(id, "missing"));
    Equal(640m, saved.Total); Equal(640m, saved.OutfitSnapshots.Single().FinalPrice);
    Equal(120m, saved.Items.Single().Price);
});
await Test("new outfit booking rejects an arbitrary added component", async w =>
{
    var setup = await CreateFixedOutfit(w, 640m, 120m);
    var extraProductId = await w.Suit(rent: 900m);
    var request = SpoofedComposition(setup.OutfitId, setup.ProductId, setup.ComponentId, 640m);
    request.AdditionalProducts = [new(Snapshot(extraProductId, 900m))];
    await Rejects(() => w.Bookings.SaveAsync(new BookingDraft
    {
        CustomerId = setup.CustomerId, PickupDate = w.Day(2), ReturnDate = w.Day(3), OutfitCompositions = [request]
    }));
    Equal(0, await w.Store.ReadAsync(s => s.All<Booking>().Count));
});
await Test("employee cannot override an independent rental item price", async w =>
{
    var customerId = await w.Customer();
    var productId = await w.Suit(rent: 500m);
    Authorization.SignIn(new Employee { Id = 45, IsActive = true, IsOwner = false,
        PermissionsJson = Authorization.WritePermissions(["CreateBooking"]) });
    await Rejects(() => w.Bookings.SaveAsync(new BookingDraft
    {
        CustomerId = customerId, PickupDate = w.Day(2), ReturnDate = w.Day(3),
        Lines = [new BookingLine(productId, 375m)]
    }));
    Equal(0, await w.Store.ReadAsync(s => s.All<Booking>().Count));
});
await Test("owner cannot override an independent rental item price", async w =>
{
    var customerId = await w.Customer();
    var productId = await w.Suit(rent: 500m);
    await Rejects(() => w.Bookings.SaveAsync(new BookingDraft
    {
        CustomerId = customerId, PickupDate = w.Day(2), ReturnDate = w.Day(3),
        Lines = [new BookingLine(productId, 2500m)]
    }));
    Equal(0, await w.Store.ReadAsync(s => s.All<Booking>().Count));
});
await Test("independent item booking persists catalog price and preserves payments", async w =>
{
    var customerId = await w.Customer();
    var productId = await w.Suit(rent: 500m);
    var id = await w.Bookings.SaveAsync(new BookingDraft
    {
        CustomerId = customerId, PickupDate = w.Day(2), ReturnDate = w.Day(3),
        Lines = [new BookingLine(productId, 500m)], Discount = 50m, ExtraCharges = 25m, Deposit = 100m
    });
    var saved = await w.Store.ReadAsync(s => s.Require<Booking>(id, "missing"));
    Equal(475m, saved.Total); Equal(500m, saved.Items.Single().Price);
    Equal(100m, saved.Collected); Equal(375m, saved.Remaining);
});
await Test("historical independent item price remains immutable when the catalog later changes", async w =>
{
    var customerId = await w.Customer();
    var productId = await w.Suit(rent: 500m);
    var bookingId = await w.Bookings.SaveAsync(new BookingDraft
    {
        CustomerId = customerId, PickupDate = w.Day(2), ReturnDate = w.Day(3), Lines = [new(productId, 500m)]
    });
    var product = w.Store.Find<Product>(productId)!;
    product.RentalPrice = 700m;
    await w.Inventory.SaveAsync(product);
    await w.Bookings.SaveAsync(new BookingDraft
    {
        Id = bookingId, CustomerId = customerId, PickupDate = w.Day(2), ReturnDate = w.Day(3), Lines = [new(productId, 500m)]
    });
    var saved = await w.Store.ReadAsync(s => s.Require<Booking>(bookingId, "missing"));
    Equal(500m, saved.Total); Equal(500m, saved.Items.Single().Price);
    await Rejects(() => w.Bookings.SaveAsync(new BookingDraft
    {
        Id = bookingId, CustomerId = customerId, PickupDate = w.Day(2), ReturnDate = w.Day(3), Lines = [new(productId, 700m)]
    }));
});
await Test("ready-made outfit management can still update its fixed price", async w =>
{
    var setup = await CreateFixedOutfit(w);
    var outfits = new ReadyMadeOutfitService(w.Store, w.Clock, w.Images);
    await outfits.SaveAsync(new OutfitDraft
    {
        Id = setup.OutfitId, Name = "Fixed outfit", PricingMode = OutfitPricingMode.Fixed,
        FixedPrice = 825m, Components = [new(setup.ProductId, true, 0)]
    }, null);
    var managed = await outfits.GetAsync(setup.OutfitId);
    Equal(825m, managed.FixedPrice);
});
await Test("inventory management can still update a rental product price", async w =>
{
    var productId = await w.Suit(rent: 500m);
    var product = w.Store.Find<Product>(productId)!;
    product.RentalPrice = 875m;
    await w.Inventory.SaveAsync(product);
    Equal(875m, w.Store.Find<Product>(productId)!.RentalPrice);
});

Console.WriteLine("Booking composition draft mapping");
Booking SavedCompositionBooking(params BookingComposition[] compositions)
{
    var booking = new Booking();
    var nextItemId = 100;
    foreach (var composition in compositions)
    {
        var outfitSnapshot = BookingSnapshotFactory.CreateOutfitSnapshot(composition);
        var replacements = composition.Replacements.ToDictionary(x => x.OriginalComponentId);
        foreach (var row in outfitSnapshot.Components.Where(x => x.Status != BookingComponentSnapshotStatus.Removed))
        {
            var component = composition.OriginalComponents.Single(x => x.ComponentId == row.ComponentIdSnapshot);
            var product = replacements.TryGetValue(component.ComponentId, out var replacement)
                ? replacement.Product : component.OriginalProduct;
            var item = SavedItem(product, composition, false, nextItemId++);
            booking.Items.Add(item);
            row.BookingItem = item;
            row.BookingItemId = item.Id;
        }
        foreach (var addition in composition.AdditionalProducts)
            booking.Items.Add(SavedItem(addition.Product, composition, true, nextItemId++));
        booking.OutfitSnapshots.Add(outfitSnapshot);
    }
    return booking;
}
BookingItem SavedItem(BookingProductSnapshot product, BookingComposition composition, bool additional, int id)
{
    var item = new BookingItem { Id = id, Price = product.RentalPrice, OutfitIdSnapshot = composition.OutfitId,
        OutfitNameSnapshot = composition.OutfitName, IsAdditionalProductSnapshot = additional };
    BookingSnapshotFactory.ApplyProductSnapshot(item, product, additional);
    return item;
}

await Test("one outfit maps required, removed, replaced, and additional state without duplicating component lines", _ =>
{
    var composition = Composition();
    composition.Replacements = [new(10, Snapshot(4, 150m))];
    composition.RemovedOptionalComponentIds = [30];
    composition.AdditionalProducts = [new(Snapshot(5, 120m))];
    var saved = SavedCompositionBooking(composition);
    var mapped = BookingCompositionDraftMapper.FromSavedBooking(saved).Single();
    Equal(10, mapped.OriginalComponents[0].ComponentId);
    Check(mapped.OriginalComponents[0].IsRequired);
    Check(!mapped.OriginalComponents.Single(x => x.ComponentId == 30).IsRequired);
    Equal(30, mapped.RemovedOptionalComponentIds.Single());
    Equal(10, mapped.Replacements.Single().OriginalComponentId);
    Equal(4, mapped.Replacements.Single().Product.ProductId);
    Equal(5, mapped.AdditionalProducts.Single().Product.ProductId);
    Equal(120m, mapped.AdditionalProducts.Single().Product.RentalPrice);
    Equal(1590m, BookingCompositionPricing.Calculate(mapped));
    Equal(1590m, BookingCompositionPricing.Calculate(mapped));
    var rebuiltSnapshot = BookingSnapshotFactory.CreateOutfitSnapshot(mapped);
    var savedSnapshot = saved.OutfitSnapshots.Single();
    Equal(savedSnapshot.OutfitIdSnapshot, rebuiltSnapshot.OutfitIdSnapshot);
    Equal(savedSnapshot.OutfitNameSnapshot, rebuiltSnapshot.OutfitNameSnapshot);
    Equal(savedSnapshot.PricingModeSnapshot, rebuiltSnapshot.PricingModeSnapshot);
    Equal(savedSnapshot.OriginalConfiguredPrice, rebuiltSnapshot.OriginalConfiguredPrice);
    Equal(savedSnapshot.FinalPrice, rebuiltSnapshot.FinalPrice);
    foreach (var savedComponent in savedSnapshot.Components)
    {
        var rebuilt = rebuiltSnapshot.Components.Single(x => x.ComponentIdSnapshot == savedComponent.ComponentIdSnapshot);
        Equal(savedComponent.Status, rebuilt.Status);
        Equal(savedComponent.OriginalProductIdSnapshot, rebuilt.OriginalProductIdSnapshot);
        Equal(savedComponent.ReplacementProductIdSnapshot, rebuilt.ReplacementProductIdSnapshot);
        Equal(savedComponent.ReplacementRentalPriceSnapshot, rebuilt.ReplacementRentalPriceSnapshot);
    }

    var independent = new BookingLine(6, 60m, "standalone");
    var baseDraft = new BookingDraft { Id = 42, CustomerId = 9, PickupDate = new(2026, 12, 1), ReturnDate = new(2026, 12, 3),
        Lines = [independent], Discount = 5m, ExtraCharges = 7m, ExtraChargesNote = "charge", Notes = "booking",
        Deposit = 20m, DepositMethod = PaymentMethod.Card };
    var draft = BookingCompositionDraftMapper.ApplyCompositionState(baseDraft, [mapped], compositionAware: true);
    Equal(1, draft.Lines.Count);
    Equal(6, draft.Lines.Single().ProductId);
    Equal(1, draft.OutfitCompositions!.Count);
    Check(!draft.Lines.Any(x => new[] { 1, 4, 5 }.Contains(x.ProductId)));
    Equal(42, draft.Id); Equal(9, draft.CustomerId); Equal(5m, draft.Discount); Equal(7m, draft.ExtraCharges);
    Equal("charge", draft.ExtraChargesNote); Equal("booking", draft.Notes); Equal(20m, draft.Deposit);
    Equal(PaymentMethod.Card, draft.DepositMethod);
    Check(!ReferenceEquals(mapped, draft.OutfitCompositions.Single()));
    return Task.CompletedTask;
});
await Test("multiple saved outfits map independently", _ =>
{
    var first = Composition();
    var second = new BookingComposition
    {
        OutfitId = 2, OutfitName = "Second", PricingMode = OutfitPricingMode.SumOfComponents,
        OriginalConfiguredPrice = 300m,
        OriginalComponents = [new(100, Snapshot(7, 100m), true), new(200, Snapshot(8, 200m), false)]
    };
    var mapped = BookingCompositionDraftMapper.FromSavedBooking(SavedCompositionBooking(first, second));
    Equal(2, mapped.Count); Equal(1, mapped[0].OutfitId); Equal(2, mapped[1].OutfitId);
    Equal(300m, BookingCompositionPricing.Calculate(mapped[1]));
    return Task.CompletedTask;
});
await Test("legacy line-only drafts retain null composition semantics and all independent lines", _ =>
{
    var legacy = new BookingDraft { CustomerId = 1, Lines = [new(20, 80m), new(21, 40m)] };
    var mapped = BookingCompositionDraftMapper.ApplyCompositionState(legacy, [], compositionAware: false);
    Check(mapped.OutfitCompositions is null);
    Equal(2, mapped.Lines.Count); Equal(20, mapped.Lines[0].ProductId); Equal(21, mapped.Lines[1].ProductId);
    return Task.CompletedTask;
});
await Test("incomplete saved composition history is rejected instead of fabricated or omitted", _ =>
{
    var saved = SavedCompositionBooking(Composition());
    saved.OutfitSnapshots[0].Components[0].BookingItemId = null;
    var rejected = false;
    try { var ignored = BookingCompositionDraftMapper.FromSavedBooking(saved); }
    catch (RuleException) { rejected = true; }
    Check(rejected);
    return Task.CompletedTask;
});

Console.WriteLine("Booking editor composition state");
BookingProductOption Option(int id, decimal price) => new()
{
    Product = new Product { Id = id, Code = $"P{id}", Name = $"Product {id}", Category = "Category",
        Kind = ProductKind.Rental, Size = "M", Color = "Navy", RentalPrice = price, Quantity = 1 },
    IsAvailable = true
};
await Test("editor state maps replacements, optional removals, additions, and pricing deterministically", _ =>
{
    var original = Composition();
    var replacement = Option(11, 150m);
    var addition = Option(4, 120m);
    var state = new BookingOutfitEditorState(original, null, false, [replacement, addition], () => { });
    state.Components.Single(x => x.ComponentId == 10).ReplacementChoice = replacement;
    state.Components.Single(x => x.ComponentId == 30).IsRemoved = true;
    state.AdditionalProducts.Add(new BookingAdditionalProductEditorState(addition));
    var mapped = state.ToComposition();
    Equal(1590m, state.Total); Equal(1590m, BookingCompositionPricing.Calculate(mapped));
    Equal(10, mapped.Replacements.Single().OriginalComponentId);
    Equal(11, mapped.Replacements.Single().Product.ProductId);
    Equal(30, mapped.RemovedOptionalComponentIds.Single());
    Equal(4, mapped.AdditionalProducts.Single().Product.ProductId);
    Equal(1590m, state.Total);
    Check(state.Components.Single(x => x.ComponentId == 10).IsRequired);
    Check(!state.Components.Single(x => x.ComponentId == 10).IsRemoved);
    return Task.CompletedTask;
});
await Test("historical editor state preserves captured additional product snapshot and locks changes", _ =>
{
    var saved = Composition();
    saved.Replacements = [new(10, Snapshot(11, 150m))];
    saved.RemovedOptionalComponentIds = [30];
    saved.AdditionalProducts = [new(Snapshot(4, 120m))];
    var currentProduct = Option(4, 999m);
    var state = new BookingOutfitEditorState(saved, null, true, [Option(11, 999m), currentProduct], () => { });
    state.Components.Single(x => x.ComponentId == 20).IsRemoved = true;
    var mapped = state.ToComposition();
    Equal(1590m, state.Total);
    Equal(120m, mapped.AdditionalProducts.Single().Product.RentalPrice);
    Equal(150m, mapped.Replacements.Single().Product.RentalPrice);
    Check(!mapped.RemovedOptionalComponentIds.Contains(20));
    return Task.CompletedTask;
});

await Test("booking product selection labels omit product codes", _ =>
{
    var option = Option(123, 120m);
    option.Product.Code = "SECRET-SKU";
    var display = option.Display;
    var details = new SuitChoice(option.Product, null).Details;
    Check(!display.Contains(option.Product.Code) && !details.Contains(option.Product.Code));
    Check(display.Contains(option.Product.Name) && display.Contains(option.Product.Category) && display.Contains(option.Product.Size));
    Check(details.Contains(option.Product.Category) && details.Contains(option.Product.Size) && details.Contains(option.Product.Color));
    return Task.CompletedTask;
});

Ui TestUi(RecordingNotifier notifier, TestErrorLog? log = null) =>
    new(notifier, new NoopDialogService(), new QuietUiSounds(), log ?? new TestErrorLog());

async Task<BookingEditorViewModel> NewBookingEditor(World world, Ui ui, ReadyMadeOutfitService outfits)
{
    var editor = new BookingEditorViewModel(ui, world.Bookings, world.Customers, world.Inventory,
        world.Settings, outfits, world.Images, world.Clock);
    await editor.InitializeAsync(null, null, null);
    return editor;
}

Console.WriteLine("Booking selection sessions and review workflow");
await Test("outfit and independent product sessions support multi-select, category filters, cancellation, and reopen", async w =>
{
    var notifier = new RecordingNotifier();
    var ui = TestUi(notifier);
    var outfits = new ReadyMadeOutfitService(w.Store, w.Clock, w.Images);
    foreach (var (name, price) in new[] { ("Outfit A", 500m), ("Outfit B", 600m), ("Outfit C", 700m) })
    {
        var productId = await w.Inventory.SaveAsync(new Product { Code = $"COMP-{name[^1]}", Name = $"Component {name[^1]}",
            Category = "Shirts", Size = "M", Kind = ProductKind.Rental, RentalPrice = 100m, SalePrice = 0, Quantity = 1 });
        var outfit = new ReadyMadeOutfit { Name = name, PricingMode = OutfitPricingMode.Fixed, FixedPrice = price, IsActive = true };
        w.Store.Add(outfit);
        var component = new ReadyMadeOutfitComponent { OutfitId = outfit.Id, ProductId = productId, IsRequired = true, DisplayOrder = 0 };
        w.Store.Add(component);
        outfit.Components.Add(component);
    }
    var shirtId = await w.Inventory.SaveAsync(new Product { Code = "SKU-SHIRT", Name = "Rental Shirt", Category = "Shirts", Size = "L",
        Kind = ProductKind.Rental, RentalPrice = 120m, SalePrice = 0, Quantity = 1 });
    var accessoryId = await w.Inventory.SaveAsync(new Product { Code = "SKU-ACC", Name = "Rental Accessory", Category = "Accessories", Color = "Gold",
        Kind = ProductKind.Rental, RentalPrice = 80m, SalePrice = 0, Quantity = 1 });
    var otherProductId = await w.Inventory.SaveAsync(new Product { Code = "SKU-OTHER", Name = "Extra Rental Item", Category = "Accessories",
        Kind = ProductKind.Rental, RentalPrice = 45m, SalePrice = 0, Quantity = 1 });
    var retailId = await w.Inventory.SaveAsync(new Product { Code = "SKU-RETAIL", Name = "Retail only", Category = "Accessories",
        Kind = ProductKind.Retail, RentalPrice = 90m, SalePrice = 200m, Quantity = 5 });
    var editor = await NewBookingEditor(w, ui, outfits);

    editor.OpenOutfitPickerCommand.Execute(null);
    Equal(3, editor.OutfitPickerItems.Count);
    Check(editor.OutfitPickerItems.All(x => x.CanToggle), string.Join(" | ", editor.OutfitPickerItems.Select(x => $"{x.Name}:{x.CanToggle}:{x.Choice.CanBook}")));
    editor.OutfitPickerItems[0].IsSelected = true;
    editor.OutfitPickerItems[1].IsSelected = true;
    Equal(2, editor.OutfitPickerSelectionSummary.Count);
    Equal(Ar.Money(1100m), editor.OutfitPickerTotal);
    editor.ConfirmOutfitPickerCommand.Execute(null);
    Equal(2, editor.OutfitCompositions.Count);
    Check(editor.OutfitCompositions.Select(x => x.OutfitId).Distinct().Count() == 2,
        "each selected outfit must retain its own identity");
    Check(editor.OutfitCompositions.All(x => x.Components.Count == 1 && x.Components.Single().IsRequired),
        "each selected outfit must retain its own predefined required component");
    Check(editor.OutfitCompositions.Any(x => x.OutfitName == "Outfit A" && x.Total == 500m) &&
        editor.OutfitCompositions.Any(x => x.OutfitName == "Outfit B" && x.Total == 600m),
        "each selected outfit must retain its own calculated price");

    editor.OpenOutfitPickerCommand.Execute(null);
    editor.OutfitPickerItems.Single(x => x.Name == "Outfit C").IsSelected = true;
    editor.CancelSelectionPickerCommand.Execute(null);
    Equal(2, editor.OutfitCompositions.Count);
    editor.OpenOutfitPickerCommand.Execute(null);
    var third = editor.OutfitPickerItems.Single(x => x.Name == "Outfit C");
    third.IsSelected = true;
    Equal(3, editor.OutfitPickerSelectionSummary.Count);
    editor.ConfirmOutfitPickerCommand.Execute(null);
    Equal(3, editor.OutfitCompositions.Count);
    Check(editor.OutfitCompositions.Any(x => x.OutfitName == "Outfit C" && x.Total == 700m && x.Components.Count == 1),
        "newly selected outfit did not keep its own component and calculated price");
    editor.OpenOutfitPickerCommand.Execute(null);
    editor.ConfirmOutfitPickerCommand.Execute(null);
    Equal(3, editor.OutfitCompositions.Count);

    editor.OpenIndependentProductPickerCommand.Execute(null);
    Check(editor.ProductPickerCategories.Contains("الكل") && editor.ProductPickerCategories.Contains("Shirts") && editor.ProductPickerCategories.Contains("Accessories"));
    editor.ProductPickerCategory = "Accessories";
    Check(editor.ProductPickerItems.All(x => x.Category == "Accessories"));
    Check(editor.ProductPickerItems.All(x => x.ProductId != retailId));
    editor.ProductPickerItems.Single(x => x.ProductId == accessoryId).IsSelected = true;
    editor.CancelSelectionPickerCommand.Execute(null);
    Equal(0, editor.Lines.Count);

    editor.OpenIndependentProductPickerCommand.Execute(null);
    editor.ProductPickerCategory = "الكل";
    editor.ProductPickerItems.Single(x => x.ProductId == shirtId).IsSelected = true;
    editor.ProductPickerItems.Single(x => x.ProductId == accessoryId).IsSelected = true;
    Equal(2, editor.ProductPickerSelectionSummary.Count);
    Equal(Ar.Money(200m), editor.ProductPickerTotal);
    editor.ConfirmIndependentProductPickerCommand.Execute(null);
    Equal(2, editor.Lines.Count);
    var removeOutfit = editor.OutfitCompositions.Single(x => x.OutfitName == "Outfit B");
    editor.RemoveOutfitCommand.Execute(removeOutfit);
    Equal(2, editor.OutfitCompositions.Count);
    Check(editor.OutfitCompositions.All(x => x.OutfitId != removeOutfit.OutfitId),
        "remove action did not remove only its matching outfit");
    Equal(Ar.Money(1400m), editor.Subtotal);
    Equal(2, editor.Lines.Count);
    Check(editor.Lines.All(x => x.Suit.Product.Id != retailId));
    editor.OpenIndependentProductPickerCommand.Execute(null);
    editor.ProductPickerItems.Single(x => x.ProductId == otherProductId).IsSelected = true;
    editor.CancelSelectionPickerCommand.Execute(null);
    Equal(2, editor.Lines.Count);
    editor.OpenIndependentProductPickerCommand.Execute(null);
    editor.ConfirmIndependentProductPickerCommand.Execute(null);
    Equal(2, editor.Lines.Count);
});

await Test("review navigation does not save, back preserves draft, and final save notifies then resets", async w =>
{
    var notifier = new RecordingNotifier();
    var ui = TestUi(notifier);
    var bookingCountAtNotification = -1;
    notifier.BookingCreatedCallback = () => bookingCountAtNotification = w.Store.All<Booking>().Count;
    var outfits = new ReadyMadeOutfitService(w.Store, w.Clock, w.Images);
    var customerId = await w.Customer("01044556677", "Review Customer");
    var productId = await w.Suit("REVIEW-SUIT", 500m);
    var editor = await NewBookingEditor(w, ui, outfits);
    editor.PickCustomerCommand.Execute((await w.Customers.ListAsync()).Single());
    editor.ToggleSuitCommand.Execute(editor.Suits.Single(x => x.Product.Id == productId));
    editor.Lines[0].Notes = "Keep these notes";
    editor.Deposit = "125";
    editor.ProductSearch = "temporary filter";

    var page = new BookingCreationPageViewModel(ui, editor);
    BookingReviewPageViewModel? review = null;
    page.ReviewRequested += value => review = value;
    editor.Discount = "600";
    page.ReviewCommand.Execute(null);
    Check(review is null && editor.HasError);
    editor.Discount = "";
    page.ReviewCommand.Execute(null);
    Check(review is not null);
    Equal(0, (await w.Bookings.ListAsync()).Count);
    Equal("Review Customer", review!.CustomerName);
    Equal("01044556677", review.CustomerPhone);
    Equal(Ar.Money(500m), review.Subtotal);
    Equal(Ar.Money(125m), review.Paid);
    var retainedEditor = review.Editor;
    var retainedNote = editor.Lines[0].Notes;
    var retainedSearch = editor.ProductSearch;
    var returnedToEdit = false;
    review.BackRequested += () => returnedToEdit = true;
    review.BackToEditCommand.Execute(null);
    Check(returnedToEdit && ReferenceEquals(editor, retainedEditor));
    Equal(retainedNote, editor.Lines[0].Notes);
    Equal(retainedSearch, editor.ProductSearch);

    review = null;
    // A command reuses the same editor while creating a fresh review projection.
    page.ReviewRequested += value => review = value;
    page.ReviewCommand.Execute(null);
    Check(review is not null);
    await review!.CompleteBookingCommand.ExecuteAsync(null);
    var savedRows = await w.Bookings.ListAsync();
    Equal(1, savedRows.Count);
    Check(review.Confirmation is not null, "a successful save must surface the booking confirmation with its code");
    var saved = await w.Bookings.GetAsync(savedRows[0].Id);
    Equal(saved.Number, review.Confirmation!.Code);
    Equal(1, saved.Items.Count);
    Equal(productId, saved.Items[0].ProductId);
    Equal(1, notifier.BookingNotifications.Count);
    Equal(1, bookingCountAtNotification);
    Equal("Review Customer", notifier.BookingNotifications[0].CustomerName);
    Equal("01044556677", notifier.BookingNotifications[0].CustomerPhone);
    Equal(Ar.Money(125m), notifier.BookingNotifications[0].Paid);
    Equal(Ar.Money(375m), notifier.BookingNotifications[0].Remaining);
    Check(editor.Customer is null && editor.Lines.Count == 0 && editor.OutfitCompositions.Count == 0);
    Equal("", editor.ProductSearch);
    Equal("", editor.Deposit);
    Equal(w.Clock.Now.Date, editor.Pickup!.Value.Date);
    Equal(1, (await w.Customers.ListAsync()).Count(x => x.Customer.Id == customerId));
});

await Test("review validation and failed final save retain the draft and do not notify success", async w =>
{
    var notifier = new RecordingNotifier();
    var ui = TestUi(notifier);
    var bookingCountAtNotification = -1;
    notifier.BookingCreatedCallback = () => bookingCountAtNotification = w.Store.All<Booking>().Count;
    var outfits = new ReadyMadeOutfitService(w.Store, w.Clock, w.Images);
    var productId = await w.Suit("CONFLICT-SUIT", 450m);
    var editor = await NewBookingEditor(w, ui, outfits);
    var page = new BookingCreationPageViewModel(ui, editor);
    BookingReviewPageViewModel? review = null;
    page.ReviewRequested += value => review = value;
    page.ReviewCommand.Execute(null);
    Check(review is null && editor.HasError);

    editor.NewCustomerName = "Inline Customer";
    editor.NewCustomerPhone = "01099887766";
    editor.NewCustomerAddress = "Test address";
    editor.ToggleSuitCommand.Execute(editor.Suits.Single(x => x.Product.Id == productId));
    editor.Deposit = "50";
    editor.Notes = "Preserve on failure";
    var conflictCustomerId = await w.Customers.SaveAsync(new Customer { FullName = "Conflict Customer", Phone = "01111112222" });
    var conflictBookingId = await w.Bookings.SaveAsync(new BookingDraft { CustomerId = conflictCustomerId, PickupDate = w.Day(0), ReturnDate = w.Day(1),
        Lines = [new BookingLine(productId, 450m)] });

    page.ReviewCommand.Execute(null);
    Check(review is not null);
    await review!.CompleteBookingCommand.ExecuteAsync(null);
    Check(review.Error.Length > 0);
    Check(review.Confirmation is null, "a failed save must not show a booking confirmation or code");
    Equal(0, notifier.BookingNotifications.Count);
    Check((await w.Bookings.ListAsync()).Count == 1, "conflict booking retained");
    Check(editor.Customer is null && editor.Lines.Count == 1);
    Equal("Inline Customer", editor.NewCustomerName);
    Equal("01099887766", editor.NewCustomerPhone);
    Equal("Preserve on failure", editor.Notes);
    Equal("50", editor.Deposit);
    Check((await w.Customers.ListAsync()).Count == 1, "failed atomic save leaves only the conflict customer");

    review.BackToEditCommand.Execute(null);
    Equal("Inline Customer", editor.NewCustomerName);
    Equal("01099887766", editor.NewCustomerPhone);
    Equal("Test address", editor.NewCustomerAddress);
    Equal("Preserve on failure", editor.Notes);
    Equal(1, editor.Lines.Count);
    await w.Bookings.CancelAsync(conflictBookingId, "Free physical stock for retry");
    editor.Pickup = w.Clock.Now.AddDays(5);
    editor.Return = w.Clock.Now.AddDays(6);
    review = null;
    page.ReviewRequested += value => review = value;
    page.ReviewCommand.Execute(null);
    await review!.CompleteBookingCommand.ExecuteAsync(null);
    Check(review.Error.Length == 0, "retry failed: " + review.Error);
    Equal(1, notifier.BookingNotifications.Count);
    Equal(2, bookingCountAtNotification);
    Check((await w.Customers.ListAsync()).Count == 2, "successful retry creates exactly one customer");
    Check(editor.Customer is null && editor.Lines.Count == 0);
    Check((await w.Bookings.ListAsync()).Count == 2, "successful retry creates exactly one booking");
});

Console.WriteLine("Ready-made outfit component picker");
await Test("picker combines search and category filters and preserves hidden temporary selections", async _ =>
{
    var ui = TestUi(new RecordingNotifier());
    var products = new[]
    {
        new Product { Id = 1, Name = "Classic Jacket", Code = "JK-001", Category = "Jackets", Size = "50", Color = "Navy", RentalPrice = 120m },
        new Product { Id = 2, Name = "Slim Jacket", Code = "JK-002", Category = "Jackets", Size = "52", Color = "Black", RentalPrice = 140m },
        new Product { Id = 3, Name = "Formal Shirt", Code = "SH-001", Category = "Shirts", Size = "L", RentalPrice = 60m }
    };
    var picker = new OutfitComponentPickerViewModel(ui, products, [2]);
    Check(picker.Categories.Contains("الكل") && picker.Categories.Contains("Jackets") && picker.Categories.Contains("Shirts"));
    Equal(1, picker.SelectedCount);
    picker.Category = "Jackets";
    picker.Search = "JK-001";
    Equal(1, picker.VisibleCount);
    Equal(1, picker.FilteredProducts.Single().Product.Id);
    picker.FilteredProducts.Single().IsSelected = true;
    Equal(2, picker.SelectedCount);
    picker.Category = "Shirts";
    picker.Search = "";
    Equal(1, picker.VisibleCount);
    Equal(2, picker.SelectedCount);
    picker.SelectVisibleCommand.Execute(null);
    Equal(3, picker.SelectedCount);
    picker.SelectVisibleCommand.Execute(null);
    Equal(2, picker.SelectedCount);
    picker.RemoveSelectedCommand.Execute(picker.SelectedProducts.Single(x => x.Product.Id == 1));
    Equal(1, picker.SelectedCount);
    Check(picker.Products.Single(x => x.Product.Id == 2).IsSelected);
});

Console.WriteLine("Text, input, sounds");
await Test("source files contain no common Arabic mojibake sequences", _ =>
{
    var root = new DirectoryInfo(AppContext.BaseDirectory);
    while (root is not null &&
           (!Directory.Exists(Path.Combine(root.FullName, "src")) || !Directory.Exists(Path.Combine(root.FullName, "tests"))))
        root = root.Parent;
    Check(root is not null, "could not locate the solution root");
    var suspicious = new System.Text.RegularExpressions.Regex(
        "(?:\\u00D8[\\u00A0-\\u00FF]|\\u00D9[\\u0080-\\u00BF]|\\u00C3[\\u0080-\\u00BF\\u2122\\u203A]|\\u00C2[\\u0080-\\u00BF\\u00AB\\u00BB\\u00B7]|\\u00E2\\u20AC|\\uFFFD)");
    var files = Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*", SearchOption.AllDirectories)
        .Concat(Directory.EnumerateFiles(Path.Combine(root.FullName, "tests"), "*", SearchOption.AllDirectories))
        .Where(path => Path.GetExtension(path) is ".cs" or ".xaml" or ".resx");
    var hits = files.Where(path => suspicious.IsMatch(File.ReadAllText(path, System.Text.Encoding.UTF8))).ToArray();
    Check(hits.Length == 0, "suspicious encoding sequence found in: " + string.Join(", ", hits));
    return Task.CompletedTask;
});
await Test("toast replacement and dismissal clean up the active notification", w =>
{
    var toast = new ToastService();
    toast.Show(ToastKind.Info, "First");
    Equal(1, toast.Items.Count);
    toast.BookingCreated(new BookingCreatedNotification("Customer", "01000000000", "100", "50"));
    Equal(1, toast.Items.Count);
    Check(toast.Items.Single().IsBookingCreated);
    toast.Dismiss(toast.Items.Single());
    Equal(0, toast.Items.Count);
    toast.Show(ToastKind.Error, "Retry");
    toast.Clear();
    Equal(0, toast.Items.Count);
    return Task.CompletedTask;
});
await Test("Arabic digits, separators and search folding", w =>
{
    Check(Input.TryAmount("١٬٢٥٠٫٥", out var v) && v == 1250.5m);
    Check(!Input.TryAmount("-5", out _) && !Input.TryAmount("abc", out _));
    Check(Input.Matches("احمد", "أحمد علي") && Input.Matches("بدله ٥٠", "بدلة", "50"));
    Equal("1,250.5 ج.م", Ar.Money(1250.5m));
    Equal("25/11/2026", Ar.Date(new DateOnly(2026, 11, 25)));
    Equal("25/11/2026، 12:00 م", Ar.DateTimeText(new DateTime(2026, 11, 25, 12, 0, 0)));
    return Task.CompletedTask;
});
await Test("synthesized sounds are valid, quiet WAV data", w =>
{
    foreach (var sound in Enum.GetValues<UiSound>())
    {
        var data = SoundSynth.Render(sound, 25);
        Check(data.Length > 44 && data[0] == 'R' && BitConverter.ToInt32(data, 40) == data.Length - 44);
        var peak = Enumerable.Range(0, (data.Length - 44) / 2).Max(i => Math.Abs((int)BitConverter.ToInt16(data, 44 + i * 2)));
        Check(peak > 0 && peak < short.MaxValue / 3, $"{sound} peak {peak}");
    }
    return Task.CompletedTask;
});

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
