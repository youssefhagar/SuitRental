using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record CustomerRow(Customer Customer, int BookingCount, decimal Outstanding, DateOnly? LastBooking);

public sealed record CustomerProfile(Customer Customer, List<Booking> Bookings, List<Sale> Sales, decimal Outstanding, decimal Collected);

public sealed class CustomerService
{
    private const string Missing = "العميل غير موجود.";
    private readonly IDataStore _store;
    private readonly IClock _clock;

    public CustomerService(IDataStore store, IClock clock) { _store = store; _clock = clock; }

    public Task<List<CustomerRow>> ListAsync() => _store.ReadAsync(s =>
    {
        var byCustomer = s.All<Booking>().ToLookup(b => b.CustomerId);
        return s.All<Customer>().OrderBy(c => c.FullName).Select(c =>
        {
            var live = byCustomer[c.Id].Where(b => b.Status != BookingStatus.Cancelled).ToList();
            return new CustomerRow(c, live.Count, live.Sum(b => b.Remaining),
                live.Count == 0 ? null : live.Max(b => b.PickupDate));
        }).ToList();
    });

    public Task<CustomerProfile> GetProfileAsync(int id) => _store.ReadAsync(s =>
    {
        var c = s.Require<Customer>(id, Missing);
        var bookings = s.All<Booking>().Where(b => b.CustomerId == id).OrderByDescending(b => b.PickupDate).ThenByDescending(b => b.Id).ToList();
        var sales = s.All<Sale>().Where(x => x.CustomerId == id).OrderByDescending(x => x.SoldAt).ToList();
        return new CustomerProfile(c, bookings, sales, bookings.Sum(b => b.Remaining), bookings.Sum(b => b.Collected));
    });

    /// <param name="measurement">Saved as a new record only when it differs from the latest one.</param>
    public async Task<int> SaveAsync(Customer input, Measurement? measurement = null)
    {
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

    public Task DeleteAsync(int id) => _store.WriteAsync(s =>
    {
        var c = s.Require<Customer>(id, Missing);
        if (s.All<Booking>().Any(b => b.CustomerId == id) || s.All<Sale>().Any(x => x.CustomerId == id))
            throw new RuleException("لا يمكن حذف عميل له حجوزات أو مشتريات مسجلة.");
        s.Remove(c);
        s.Log(_clock, ActivityKind.Customer, $"حذف العميل: {c.FullName}", c.IsSample);
        return true;
    });

    public static string NormalizePhone(string? phone) =>
        new(Input.NormalizeDigits(phone).Where(ch => char.IsDigit(ch) || ch == '+').ToArray());

    private static bool Same(Measurement? a, Measurement b) =>
        a is not null && a.Shoulder == b.Shoulder && a.Chest == b.Chest && a.Waist == b.Waist && a.Hips == b.Hips &&
        a.JacketLength == b.JacketLength && a.SleeveLength == b.SleeveLength && a.TrouserLength == b.TrouserLength &&
        a.Neck == b.Neck && a.Notes == b.Notes.Trim();

    private static void ValidateMeasurement(Measurement m)
    {
        var values = new[] { m.Shoulder, m.Chest, m.Waist, m.Hips, m.JacketLength, m.SleeveLength, m.TrouserLength, m.Neck };
        if (values.Any(v => v is <= 0 or > 300)) throw new RuleException("المقاسات تكون بالسنتيمتر بين 1 و300.");
    }
}
