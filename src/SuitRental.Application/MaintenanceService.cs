using SuitRental.Domain;

namespace SuitRental.Application;

/// <summary>Shop settings and the optional demonstration data.</summary>
public sealed class SettingsService
{
    private readonly IDataStore _store;
    private readonly IClock _clock;

    public SettingsService(IDataStore store, IClock clock) { _store = store; _clock = clock; }

    public Task<ShopSettings> GetAsync() { Authorization.Demand("ManageSettings"); return _store.ReadAsync(s => s.Settings()); }

    public Task SaveAsync(ShopSettings input) { Authorization.Demand("ManageSettings"); return _store.WriteAsync(s =>
    {
        if (string.IsNullOrWhiteSpace(input.ShopName)) throw new RuleException("اكتب اسم المحل.");
        if (input.CleaningBufferDays is < 0 or > 14) throw new RuleException("أيام التنظيف بين صفر و14.");
        var current = s.All<ShopSettings>().FirstOrDefault();
        if (current is null) { current = new ShopSettings(); s.Add(current); }
        current.ShopName = input.ShopName.Trim();
        current.ShopPhone = input.ShopPhone.Trim();
        current.SoundEnabled = input.SoundEnabled;
        current.SoundVolume = Math.Clamp(input.SoundVolume, 0, 100);
        current.CleaningBufferDays = input.CleaningBufferDays;
        return true;
    }); }

    public Task<bool> HasSampleDataAsync() => _store.ReadAsync(s =>
        s.All<Product>().Any(p => p.IsSample) || s.All<Customer>().Any(c => c.IsSample));

    public Task<bool> IsEmptyAsync() => _store.ReadAsync(s =>
        s.All<Product>().Count == 0 && s.All<Customer>().Count == 0);
}

/// <summary>Demonstration records, each flagged IsSample. Only offered on an empty database.</summary>
public sealed class SampleDataService
{
    private readonly IDataStore _store;
    private readonly IClock _clock;
    private readonly BookingService _bookings;

    public SampleDataService(IDataStore store, IClock clock, BookingService bookings)
    {
        _store = store; _clock = clock; _bookings = bookings;
    }

    public async Task AddAsync()
    {
        Authorization.Demand("ManageSettings");
        var today = _clock.Today;
        var now = _clock.Now;
        var created = await _store.WriteAsync(s =>
        {
            if (s.All<Product>().Count > 0 || s.All<Customer>().Count > 0)
                throw new RuleException("البيانات التجريبية تضاف إلى قاعدة بيانات فارغة فقط.");

            var products = new List<Product>();
            void Suit(string code, string name, string category, string model, string size, string color, decimal rent, decimal sale, CareState care = CareState.None)
            {
                var p = new Product { Code = code, Name = name, Category = category, Model = model, Size = size, Color = color,
                    RentalPrice = rent, SalePrice = sale, PurchaseCost = Money.Round(sale * 0.6m), Care = care, IsSample = true, CreatedAt = now };
                products.Add(p); s.Add(p);
            }
            Suit("DEMO-101", "بدلة كلاسيك كحلي", "بدل كلاسيك", "ميلانو", "48", "كحلي", 600, 3800);
            Suit("DEMO-102", "بدلة كلاسيك كحلي", "بدل كلاسيك", "ميلانو", "50", "كحلي", 600, 3800);
            Suit("DEMO-103", "بدلة كلاسيك رمادي", "بدل كلاسيك", "ميلانو", "52", "رمادي", 550, 3500);
            Suit("DEMO-104", "بدلة كلاسيك فحمي", "بدل كلاسيك", "روما", "54", "فحمي", 550, 3500, CareState.Cleaning);
            Suit("DEMO-201", "توكسيدو أسود", "توكسيدو", "رويال", "48", "أسود", 900, 5500);
            Suit("DEMO-202", "توكسيدو أسود", "توكسيدو", "رويال", "50", "أسود", 900, 5500);
            Suit("DEMO-203", "توكسيدو نبيتي", "توكسيدو", "رويال", "52", "نبيتي", 950, 5800, CareState.Alteration);
            Suit("DEMO-301", "بدلة عريس بيج", "بدل أفراح", "فينسيا", "50", "بيج", 1200, 7000);
            Suit("DEMO-302", "بدلة عريس أبيض", "بدل أفراح", "فينسيا", "52", "أبيض عاجي", 1200, 7000);

            foreach (var (code, name, price, qty) in new[] { ("DEMO-901", "قميص أبيض رسمي", 450m, 20), ("DEMO-902", "كرافتة حرير", 180m, 35), ("DEMO-903", "حذاء جلد أسود", 950m, 8) })
                s.Add(new Product { Kind = ProductKind.Retail, Code = code, Name = name, Category = "إكسسوارات", SalePrice = price, Quantity = qty, IsSample = true, CreatedAt = now });

            var customers = new List<Customer>();
            foreach (var (name, phone, chest) in new[] { ("عميل تجريبي — أحمد سمير", "01000000001", 102m), ("عميل تجريبي — محمود فؤاد", "01000000002", 108m),
                         ("عميل تجريبي — كريم عادل", "01000000003", 98m), ("عميل تجريبي — يوسف حسام", "01000000004", 112m) })
            {
                var c = new Customer { FullName = name, Phone = phone, CreatedAt = now, IsSample = true };
                c.Measurements.Add(new Measurement { TakenAt = now, Shoulder = 45, Chest = chest, Waist = chest - 14, JacketLength = 74, SleeveLength = 63 });
                customers.Add(c); s.Add(c);
            }
            return (products, customers);
        });

        var (p, c) = created;
        async Task<int> Book(int customer, int suit, int fromDays, int toDays, decimal deposit)
        {
            return await _bookings.SaveAsync(new BookingDraft
            {
                CustomerId = c[customer].Id, PickupDate = today.AddDays(fromDays), ReturnDate = today.AddDays(toDays),
                Lines = { new BookingLine(p[suit].Id, p[suit].RentalPrice) }, Deposit = deposit
            });
        }

        // One delivery today, one return today, and a few upcoming.
        await Book(0, 0, 0, 2, 300);
        var outNow = await Book(1, 4, 0, 0, 500);
        await _bookings.MarkReadyAsync(outNow);
        await _bookings.DeliverAsync(outNow);
        await Book(2, 7, 3, 5, 400);
        await Book(3, 2, 5, 6, 0);
    }

    /// <summary>Removes sample records. A sample product or customer that real records use is kept and becomes real.</summary>
    public async Task RemoveAsync()
    {
        Authorization.Demand("ManageSettings");
        await _store.WriteAsync(s =>
        {
            foreach (var b in s.All<Booking>().Where(b => b.IsSample).ToList()) s.Remove(b);
            foreach (var x in s.All<Sale>().Where(x => x.IsSample).ToList()) s.Remove(x);
            foreach (var a in s.All<ActivityEntry>().Where(a => a.IsSample).ToList()) s.Remove(a);

            var realBookings = s.All<Booking>().Where(b => !b.IsSample).ToList();
            var realSales = s.All<Sale>().Where(x => !x.IsSample).ToList();
            var usedProducts = realBookings.SelectMany(b => b.Items.Select(i => i.ProductId))
                .Concat(realSales.SelectMany(x => x.Items.Select(i => i.ProductId))).ToHashSet();
            var usedCustomers = realBookings.Select(b => b.CustomerId)
                .Concat(realSales.Where(x => x.CustomerId != null).Select(x => x.CustomerId!.Value)).ToHashSet();

            foreach (var p in s.All<Product>().Where(p => p.IsSample).ToList())
                if (usedProducts.Contains(p.Id)) p.IsSample = false; else s.Remove(p);
            foreach (var c in s.All<Customer>().Where(c => c.IsSample).ToList())
                if (usedCustomers.Contains(c.Id)) c.IsSample = false; else s.Remove(c);
            return true;
        });
    }
}
