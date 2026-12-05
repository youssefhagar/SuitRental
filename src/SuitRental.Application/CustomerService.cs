using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record CustomerRow(Customer Customer, int BookingCount, decimal Outstanding, DateOnly? LastBooking);

public sealed record CustomerProfile(Customer Customer, int BookingCount, int SalesCount, decimal Outstanding, decimal Collected);

public sealed class CustomerService
{
    private const string Missing = "العميل غير موجود.";
    private readonly IDataStore _store;
    private readonly IClock _clock;

    public CustomerService(IDataStore store, IClock clock) { _store = store; _clock = clock; }

    public Task<List<CustomerRow>> ListAsync() { Authorization.Demand("ViewCustomers"); return _store.ReadAsync(s =>
    {
        var byCustomer = s.All<Booking>().ToLookup(b => b.CustomerId);
        return s.All<Customer>().OrderBy(c => c.FullName).Select(c =>
        {
            var live = byCustomer[c.Id].Where(b => b.Status != BookingStatus.Cancelled).ToList();
            var visible = Authorization.Allows("ViewMeasurements") ? c : WithoutMeasurements(c);
            return new CustomerRow(visible, live.Count, Authorization.Allows("ViewOutstandingBalances") ? live.Sum(b => b.Remaining) : 0,
                live.Count == 0 ? null : live.Max(b => b.PickupDate));
        }).ToList();
    }); }

    public async Task<PagedResult<CustomerRow>> ListPageAsync(string? search, int page, int pageSize = 25)
    {
        Authorization.Demand("ViewCustomers");
        var terms = Input.Searchable(search).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var viewMeasurements = Authorization.Allows("ViewMeasurements");
        var viewBalances = Authorization.Allows("ViewOutstandingBalances");
        var result = await _store.ReadPageAsync(s =>
        {
            var customers = s.Query<Customer>();
            var bookings = s.Query<Booking>();
            foreach (var term in terms)
                customers = customers.Where(c => Input.Searchable(c.FullName).Contains(term) || Input.Searchable(c.Phone).Contains(term));
            return customers.OrderBy(c => c.FullName).ThenBy(c => c.Id).Select(c => new CustomerRow(
                c,
                bookings.Count(b => b.CustomerId == c.Id && b.Status != BookingStatus.Cancelled),
                viewBalances ? bookings.Where(b => b.CustomerId == c.Id).Select(b => b.Status == BookingStatus.Cancelled ? 0m :
                    ((b.Items.Where(i => i.OutfitIdSnapshot == null || !b.OutfitSnapshots.Any(o => o.OutfitIdSnapshot == i.OutfitIdSnapshot))
                        .Select(i => i.Price * i.Quantity).Sum() + b.OutfitSnapshots.Select(o => o.FinalPrice).Sum()
                        - b.Discount + b.ExtraCharges)
                     - b.Payments.Select(p => p.Kind == PaymentKind.Refund ? -p.Amount : p.Amount).Sum()) > 0m
                        ? (b.Items.Where(i => i.OutfitIdSnapshot == null || !b.OutfitSnapshots.Any(o => o.OutfitIdSnapshot == i.OutfitIdSnapshot))
                            .Select(i => i.Price * i.Quantity).Sum() + b.OutfitSnapshots.Select(o => o.FinalPrice).Sum()
                            - b.Discount + b.ExtraCharges)
                          - b.Payments.Select(p => p.Kind == PaymentKind.Refund ? -p.Amount : p.Amount).Sum()
                        : 0m).Sum() : 0m,
                bookings.Where(b => b.CustomerId == c.Id && b.Status != BookingStatus.Cancelled)
                    .Select(b => (DateOnly?)b.PickupDate).Max()));
        }, page, pageSize);
        return viewMeasurements ? result : result with { Items = result.Items.Select(r => r with { Customer = WithoutMeasurements(r.Customer) }).ToArray() };
    }

    public Task<Customer?> GetPickerCustomerAsync(int id)
    {
        Authorization.Demand("ViewCustomers");
        var viewMeasurements = Authorization.Allows("ViewMeasurements");
        return _store.ReadAsync(s =>
        {
            var customer = s.QueryWithoutIncludes<Customer>().FirstOrDefault(c => c.Id == id);
            if (customer is null || !viewMeasurements) return customer is null ? null : WithoutMeasurements(customer);
            var latest = s.Query<Measurement>().Where(m => m.CustomerId == id)
                .OrderByDescending(m => m.TakenAt).ThenByDescending(m => m.Id).FirstOrDefault();
            if (latest is not null) customer.Measurements.Add(latest);
            return customer;
        });
    }

    public Task<CustomerProfile> GetProfileAsync(int id) { Authorization.Demand("ViewCustomers"); return _store.ReadAsync(s =>
    {
        var c = s.QueryWithoutIncludes<Customer>().FirstOrDefault(x => x.Id == id) ?? throw new RuleException(Missing);
        if (Authorization.Allows("ViewMeasurements"))
        {
            var latest = s.Query<Measurement>().Where(m => m.CustomerId == id).OrderByDescending(m => m.TakenAt).ThenByDescending(m => m.Id).FirstOrDefault();
            if (latest is not null) c.Measurements.Add(latest);
        }
        var bookings = s.Query<Booking>().Where(b => b.CustomerId == id);
        var sales = s.Query<Sale>().Where(x => x.CustomerId == id);
        var bookingCount = Authorization.Allows("ViewBookings") && Authorization.Allows("ViewFinancialInformation")
            ? bookings.Count() : 0;
        var salesCount = Authorization.Allows("ViewSalesHistory") && Authorization.Allows("ViewFinancialInformation")
            ? sales.Count() : 0;
        var outstanding = Authorization.Allows("ViewOutstandingBalances")
            ? bookings.Select(b => b.Status == BookingStatus.Cancelled ? 0m :
                ((b.Items.Where(i => i.OutfitIdSnapshot == null || !b.OutfitSnapshots.Any(o => o.OutfitIdSnapshot == i.OutfitIdSnapshot))
                    .Select(i => i.Price * i.Quantity).Sum() + b.OutfitSnapshots.Select(o => o.FinalPrice).Sum()
                    - b.Discount + b.ExtraCharges)
                 - b.Payments.Select(p => p.Kind == PaymentKind.Refund ? -p.Amount : p.Amount).Sum()) > 0m
                    ? (b.Items.Where(i => i.OutfitIdSnapshot == null || !b.OutfitSnapshots.Any(o => o.OutfitIdSnapshot == i.OutfitIdSnapshot))
                        .Select(i => i.Price * i.Quantity).Sum() + b.OutfitSnapshots.Select(o => o.FinalPrice).Sum()
                        - b.Discount + b.ExtraCharges)
                      - b.Payments.Select(p => p.Kind == PaymentKind.Refund ? -p.Amount : p.Amount).Sum()
                    : 0m).Sum() : 0m;
        var collected = Authorization.Allows("ViewFinancialInformation")
            ? bookings.Select(b => b.Payments.Select(p => p.Kind == PaymentKind.Refund ? -p.Amount : p.Amount).Sum()).Sum() : 0m;
        var visibleCustomer = Authorization.Allows("ViewMeasurements") ? c : WithoutMeasurements(c);
        return new CustomerProfile(visibleCustomer, bookingCount, salesCount, outstanding, collected);
    }); }

    public Task<PagedResult<Booking>> BookingHistoryPageAsync(int customerId, int page, int pageSize = 25)
    {
        Authorization.Demand("ViewCustomers"); Authorization.Demand("ViewBookings"); Authorization.Demand("ViewFinancialInformation");
        return _store.ReadPageAsync(s => s.Query<Booking>().Where(b => b.CustomerId == customerId)
            .OrderByDescending(b => b.PickupDate).ThenByDescending(b => b.Id), page, pageSize);
    }

    public Task<PagedResult<Sale>> SalesHistoryPageAsync(int customerId, int page, int pageSize = 25)
    {
        Authorization.Demand("ViewCustomers"); Authorization.Demand("ViewSalesHistory"); Authorization.Demand("ViewFinancialInformation");
        return _store.ReadPageAsync(s => s.Query<Sale>().Where(x => x.CustomerId == customerId)
            .OrderByDescending(x => x.SoldAt).ThenByDescending(x => x.Id), page, pageSize);
    }

    public Task<PagedResult<Measurement>> MeasurementHistoryPageAsync(int customerId, int page, int pageSize = 25)
    {
        Authorization.Demand("ViewCustomers"); Authorization.Demand("ViewMeasurements");
        return _store.ReadPageAsync(s => s.Query<Measurement>().Where(m => m.CustomerId == customerId)
            .OrderByDescending(m => m.TakenAt).ThenByDescending(m => m.Id).Skip(1), page, pageSize);
    }

    /// <param name="measurement">Saved as a new record only when it differs from the latest one.</param>
    public async Task<int> SaveAsync(Customer input, Measurement? measurement = null)
    {
        Authorization.Demand(input.Id == 0 ? "AddCustomer" : "EditCustomer");
        if (measurement is not null && !measurement.IsEmpty) Authorization.Demand("EditMeasurements");
        var saved = await _store.WriteAsync(s =>
        {
            var name = input.FullName.Trim();
            var phone = NormalizePhone(input.Phone);
            if (name.Length < 2) throw new RuleException("اكتب اسم العميل.");
            if (phone.Count(char.IsDigit) < 8) throw new RuleException("اكتب رقم هاتف صحيحًا (8 أرقام على الأقل).");
            var duplicate = s.All<Customer>().FirstOrDefault(c => c.Id != input.Id && NormalizePhone(c.Phone) == phone);
            if (duplicate is not null) throw new RuleException($"رقم الهاتف مسجل باسم «{duplicate.FullName}».");

            var isNew = input.Id == 0;
            var c = isNew ? new Customer { CreatedAt = _clock.Now } : s.Require<Customer>(input.Id, Missing);
            c.FullName = name;
            c.Phone = phone;
            c.Address = input.Address.Trim();
            c.Notes = input.Notes.Trim();

            if (measurement is not null && !measurement.IsEmpty && !Same(c.LatestMeasurement, measurement))
            {
                ValidateMeasurement(measurement);
                c.Measurements.Add(new Measurement
                {
                    CustomerId = c.Id, TakenAt = _clock.Now,
                    Shoulder = measurement.Shoulder, Chest = measurement.Chest, Waist = measurement.Waist, Hips = measurement.Hips,
                    JacketLength = measurement.JacketLength, SleeveLength = measurement.SleeveLength,
                    TrouserLength = measurement.TrouserLength, Neck = measurement.Neck, Notes = measurement.Notes.Trim()
                });
            }
            if (isNew) s.Add(c);
            s.Log(_clock, ActivityKind.Customer, $"{(isNew ? "عميل جديد" : "تحديث بيانات")}: {c.FullName}", c.IsSample);
            return c;
        });
        return saved.Id;
    }

    /// <summary>Creates a customer inside the caller's data session so the customer and booking commit together.</summary>
    internal static Customer CreateForBooking(IDataSession session, IClock clock, BookingCustomerDraft input)
    {
        var valid = ValidateBookingCustomer(input.FullName, input.Phone, input.Address);
        var name = valid.FullName;
        var phone = valid.Phone;
        var duplicate = session.All<Customer>().FirstOrDefault(c => NormalizePhone(c.Phone) == phone);
        if (duplicate is not null) throw new RuleException($"رقم الهاتف مسجل باسم «{duplicate.FullName}».");

        var customer = new Customer { FullName = name, Phone = phone, Address = valid.Address, CreatedAt = clock.Now };
        session.Add(customer);
        session.Log(clock, ActivityKind.Customer, $"عميل جديد: {customer.FullName}");
        return customer;
    }

    public Task DeleteAsync(int id) { Authorization.Demand("DeleteCustomer"); return _store.WriteAsync(s =>
    {
        var c = s.Require<Customer>(id, Missing);
        if (s.All<Booking>().Any(b => b.CustomerId == id) || s.All<Sale>().Any(x => x.CustomerId == id))
            throw new RuleException("لا يمكن حذف عميل له حجوزات أو مشتريات مسجلة.");
        s.Remove(c);
        s.Log(_clock, ActivityKind.Customer, $"حذف العميل: {c.FullName}", c.IsSample);
        return true;
    }); }

    public static string NormalizePhone(string? phone) =>
        new(Input.NormalizeDigits(phone).Where(ch => char.IsDigit(ch) || ch == '+').ToArray());

    public static BookingCustomerDraft ValidateBookingCustomer(string fullName, string phone, string address)
    {
        Authorization.Demand("AddCustomer");
        var name = fullName.Trim();
        var normalizedPhone = NormalizePhone(phone);
        if (name.Length < 2) throw new RuleException("اكتب اسم العميل.");
        if (normalizedPhone.Count(char.IsDigit) < 8) throw new RuleException("اكتب رقم هاتف صحيحًا (8 أرقام على الأقل).");
        return new BookingCustomerDraft(name, normalizedPhone, address.Trim());
    }

    private static bool Same(Measurement? a, Measurement b) =>
        a is not null && a.Shoulder == b.Shoulder && a.Chest == b.Chest && a.Waist == b.Waist && a.Hips == b.Hips &&
        a.JacketLength == b.JacketLength && a.SleeveLength == b.SleeveLength && a.TrouserLength == b.TrouserLength &&
        a.Neck == b.Neck && a.Notes == b.Notes.Trim();

    private static void ValidateMeasurement(Measurement m)
    {
        var values = new[] { m.Shoulder, m.Chest, m.Waist, m.Hips, m.JacketLength, m.SleeveLength, m.TrouserLength, m.Neck };
        if (values.Any(v => v is <= 0 or > 300)) throw new RuleException("المقاسات تكون بالسنتيمتر بين 1 و300.");
    }

    private static Customer WithoutMeasurements(Customer c) => new()
    { Id=c.Id, FullName=c.FullName, Phone=c.Phone, Address=c.Address, Notes=c.Notes, CreatedAt=c.CreatedAt, IsSample=c.IsSample };
}
