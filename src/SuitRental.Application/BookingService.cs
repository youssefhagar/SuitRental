using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record BookingLine(int ProductId, decimal Price, string Notes = "");

public sealed class BookingDraft
{
    public int? Id { get; set; }
    public int CustomerId { get; set; }
    public DateOnly PickupDate { get; set; }
    public DateOnly ReturnDate { get; set; }
    public List<BookingLine> Lines { get; set; } = new();
    public decimal Discount { get; set; }
    public decimal ExtraCharges { get; set; }
    public string ExtraChargesNote { get; set; } = "";
    public string Notes { get; set; } = "";
    /// <summary>Only used when the booking is first created.</summary>
    public decimal Deposit { get; set; }
    public PaymentMethod DepositMethod { get; set; }
}

public sealed record ReturnChoice(int ProductId, CareState Care);

public sealed class BookingService
{
    private const string Missing = "الحجز غير موجود.";
    private readonly IDataStore _store;
    private readonly IClock _clock;

    public BookingService(IDataStore store, IClock clock) { _store = store; _clock = clock; }

    public Task<List<Booking>> ListAsync() { Authorization.Demand("ViewBookings"); return _store.ReadAsync(s =>
        s.All<Booking>().OrderByDescending(b => b.PickupDate).ThenByDescending(b => b.Id).ToList()); }

    public Task<Booking> GetAsync(int id) { Authorization.Demand("ViewBookings"); return _store.ReadAsync(s => s.Require<Booking>(id, Missing)); }

    public async Task<int> SaveAsync(BookingDraft d)
    {
        Authorization.Demand(d.Id is null ? "CreateBooking" : "EditBooking");
        if (d.Discount > 0) Authorization.Demand("ApplyDiscount");
        var booking = await _store.WriteAsync(s => Save(s, d));
        return booking.Id;
    }

    private Booking Save(IDataSession s, BookingDraft d)
    {
        var today = _clock.Today;
        var existing = d.Id is int id ? s.Require<Booking>(id, Missing) : null;
        if (existing is not null && existing.Status is BookingStatus.Returned or BookingStatus.Cancelled)
            throw new RuleException("لا يمكن تعديل حجز منتهٍ أو ملغى.");

        var customer = s.Require<Customer>(d.CustomerId, "اختر العميل أولًا.");
        if (d.Lines.Count == 0) throw new RuleException("أضف بدلة واحدة على الأقل إلى الحجز.");
        if (d.Lines.Select(l => l.ProductId).Distinct().Count() != d.Lines.Count)
            throw new RuleException("تمت إضافة نفس القطعة أكثر من مرة.");
        if (d.ReturnDate < d.PickupDate) throw new RuleException("تاريخ الإرجاع يجب أن يكون في يوم الاستلام أو بعده.");
        if (d.PickupDate < today && (existing is null || existing.PickupDate != d.PickupDate))
            throw new RuleException("لا يمكن أن يكون تاريخ الاستلام في الماضي.");
        if (d.Lines.Any(l => l.Price < 0) || d.Discount < 0 || d.ExtraCharges < 0 || d.Deposit < 0)
            throw new RuleException("المبالغ لا يمكن أن تكون سالبة.");

        // Suits already handed to the customer cannot be swapped on paper.
        if (existing?.Status == BookingStatus.Delivered)
        {
            if (existing.PickupDate != d.PickupDate ||
                !existing.Items.Select(i => i.ProductId).OrderBy(x => x).SequenceEqual(d.Lines.Select(l => l.ProductId).OrderBy(x => x)))
                throw new RuleException("تم تسليم البدل؛ يمكن فقط تعديل موعد الإرجاع والأسعار والملاحظات.");
        }

        var all = s.All<Booking>();
        var buffer = s.Settings().CleaningBufferDays;
        var products = new List<(Product Product, BookingLine Line)>();
        foreach (var line in d.Lines)
        {
            var product = s.Require<Product>(line.ProductId, "إحدى القطع المختارة غير موجودة.");
            var alreadyOut = existing?.Status == BookingStatus.Delivered;
            if (alreadyOut)
            {
                // Extending a return date must not run into the next customer's booking.
                var clash = Availability.FindConflict(all, product.Id, d.PickupDate, d.ReturnDate, today, buffer, existing!.Id);
                if (clash is not null && d.ReturnDate > existing.ReturnDate)
                    throw new RuleException($"لا يمكن مد الإرجاع: «{product.Name}» محجوزة في {clash.Number} من {Ar.Date(clash.PickupDate)}.");
            }
            else
            {
                var result = Availability.Check(product, all, d.PickupDate, d.ReturnDate, today, buffer, existing?.Id);
                if (!result.IsAvailable) throw new RuleException($"«{product.Name}» ({product.Code}) — {result.Message}");
            }
            products.Add((product, line));
        }

        var subtotal = d.Lines.Sum(l => Money.Round(l.Price));
        if (d.Discount > subtotal + d.ExtraCharges) throw new RuleException("الخصم أكبر من قيمة الحجز.");
        var total = Money.Round(subtotal - d.Discount + d.ExtraCharges);

        if (existing is not null && total < existing.Collected)
            throw new RuleException($"الإجمالي الجديد أقل من المبلغ المحصل ({Ar.Money(existing.Collected)}). سجّل رد المبلغ أولًا.");
        if (existing is null && d.Deposit > total)
            throw new RuleException("العربون أكبر من إجمالي الحجز.");

        var booking = existing ?? new Booking { CreatedAt = _clock.Now, Status = BookingStatus.Reserved };

        // A prepared booking whose suits change has to be prepared again.
        if (existing is { Status: BookingStatus.Preparing or BookingStatus.Ready } &&
            !existing.Items.Select(i => i.ProductId).OrderBy(x => x).SequenceEqual(d.Lines.Select(l => l.ProductId).OrderBy(x => x)))
            booking.Status = BookingStatus.Reserved;

        booking.CustomerId = customer.Id;
        booking.Customer = customer;
        booking.PickupDate = d.PickupDate;
        booking.ReturnDate = d.ReturnDate;
        booking.Discount = Money.Round(d.Discount);
        booking.ExtraCharges = Money.Round(d.ExtraCharges);
        booking.ExtraChargesNote = d.ExtraChargesNote.Trim();
        booking.Notes = d.Notes.Trim();

        foreach (var removed in booking.Items.Where(i => d.Lines.All(l => l.ProductId != i.ProductId)).ToList())
        {
            booking.Items.Remove(removed);
            s.Remove(removed);
        }
        foreach (var (product, line) in products)
        {
            var item = booking.Items.FirstOrDefault(i => i.ProductId == product.Id);
            if (item is null)
            {
                item = new BookingItem { ProductId = product.Id, Product = product };
                booking.Items.Add(item);
            }
            item.Price = Money.Round(line.Price);
            item.Notes = line.Notes.Trim();
        }

        if (existing is null)
        {
            if (d.Deposit > 0)
                booking.Payments.Add(new Payment { PaidAt = _clock.Now, Kind = PaymentKind.Deposit, Method = d.DepositMethod, Amount = Money.Round(d.Deposit) });
            booking.IsSample = customer.IsSample && products.All(p => p.Product.IsSample);
            s.Add(booking);
            s.Log(_clock, ActivityKind.Booking, $"حجز جديد باسم {customer.FullName} — استلام {Ar.Date(d.PickupDate)}", booking.IsSample);
        }
        else
        {
            s.Log(_clock, ActivityKind.Booking, $"تعديل الحجز {booking.Number} ({customer.FullName})", booking.IsSample);
        }
        return booking;
    }

    public Task AddPaymentAsync(int bookingId, decimal amount, PaymentKind kind, PaymentMethod method, string note = "")
    { Authorization.Demand("ManagePayments"); return
        _store.WriteAsync(s =>
        {
            var b = s.Require<Booking>(bookingId, Missing);
            amount = Money.Round(amount);
            if (amount <= 0) throw new RuleException("اكتب مبلغًا أكبر من صفر.");
            if (kind == PaymentKind.Refund)
            {
                if (amount > b.Collected) throw new RuleException($"لا يمكن رد أكثر من المبلغ المحصل ({Ar.Money(b.Collected)}).");
            }
            else
            {
                if (b.Status == BookingStatus.Cancelled) throw new RuleException("الحجز ملغى؛ لا يمكن تحصيل مبالغ عليه.");
                if (amount > b.Remaining) throw new RuleException($"المبلغ أكبر من المتبقي على العميل ({Ar.Money(b.Remaining)}).");
            }
            b.Payments.Add(new Payment { BookingId = b.Id, PaidAt = _clock.Now, Kind = kind, Method = method, Amount = amount, Note = note.Trim() });
            s.Log(_clock, ActivityKind.Payment, $"{Ar.Kind(kind)} {Ar.Money(amount)} — {b.Number} ({b.Customer?.FullName})", b.IsSample);
            return true;
        }); }

    public Task StartPreparingAsync(int id) { Authorization.Demand("ManageDelivery"); return MoveAsync(id, BookingStatus.Preparing, BookingStatus.Reserved); }

    public Task MarkReadyAsync(int id) { Authorization.Demand("ManageDelivery"); return _store.WriteAsync(s =>
    {
        var b = s.Require<Booking>(id, Missing);
        Expect(b, BookingStatus.Reserved, BookingStatus.Preparing);
        EnsureSuitsOnShelf(s, b, "تجهيز");
        // "Ready" is the owner confirming that cleaning and alterations on these suits are done.
        foreach (var item in b.Items)
            if (item.Product is { Care: not CareState.None } p) p.Care = CareState.None;
        b.Status = BookingStatus.Ready;
        s.Log(_clock, ActivityKind.Booking, $"{b.Number} جاهز للاستلام ({b.Customer?.FullName})", b.IsSample);
        return true;
    }); }

    public Task DeliverAsync(int id) { Authorization.Demand("ConfirmDelivery"); return _store.WriteAsync(s =>
    {
        var b = s.Require<Booking>(id, Missing);
        Expect(b, BookingStatus.Ready);
        if (_clock.Today > b.ReturnDate)
            throw new RuleException("انتهت فترة هذا الحجز. عدّل موعد الإرجاع قبل التسليم.");
        if (_clock.Today < b.PickupDate)
        {
            // Early hand-over is fine only if nobody else has the suit in between.
            var buffer = s.Settings().CleaningBufferDays;
            var all = s.All<Booking>();
            foreach (var item in b.Items)
            {
                var clash = Availability.FindConflict(all, item.ProductId, _clock.Today, b.ReturnDate, _clock.Today, buffer, b.Id);
                if (clash is not null)
                    throw new RuleException($"لا يمكن التسليم مبكرًا: «{item.Product?.Name}» مرتبطة بالحجز {clash.Number}.");
            }
        }
        EnsureSuitsOnShelf(s, b, "تسليم");
        var dirty = b.Items.Select(i => i.Product).FirstOrDefault(p => p is { Care: not CareState.None });
        if (dirty is not null) throw new RuleException($"«{dirty.Name}» {Ar.Care(dirty.Care)}. أنهِ تجهيزها قبل التسليم.");
        b.Status = BookingStatus.Delivered;
        b.DeliveredAt = _clock.Now;
        s.Log(_clock, ActivityKind.Delivery, $"تسليم {b.Number} إلى {b.Customer?.FullName}", b.IsSample);
        return true;
    }); }

    /// <summary>Receives the suits back. Suits not listed in <paramref name="choices"/> go to cleaning.</summary>
    public Task ReturnAsync(int id, IReadOnlyCollection<ReturnChoice> choices, decimal extraCharge = 0, string extraNote = "")
    { Authorization.Demand("ConfirmReturn"); return
        _store.WriteAsync(s =>
        {
            var b = s.Require<Booking>(id, Missing);
            Expect(b, BookingStatus.Delivered);
            if (extraCharge < 0) throw new RuleException("المبلغ الإضافي لا يمكن أن يكون سالبًا.");
            foreach (var item in b.Items)
                if (item.Product is { } p)
                    p.Care = choices.FirstOrDefault(c => c.ProductId == p.Id)?.Care ?? CareState.Cleaning;
            if (extraCharge > 0)
            {
                b.ExtraCharges = Money.Round(b.ExtraCharges + extraCharge);
                b.ExtraChargesNote = string.Join("، ", new[] { b.ExtraChargesNote, extraNote.Trim() }.Where(x => x.Length > 0));
            }
            b.Status = BookingStatus.Returned;
            b.ReturnedAt = _clock.Now;
            s.Log(_clock, ActivityKind.Return, $"استرجاع {b.Number} من {b.Customer?.FullName}", b.IsSample);
            return true;
        }); }

    public Task CancelAsync(int id, string reason, decimal refund = 0, PaymentMethod refundMethod = PaymentMethod.Cash)
    { Authorization.Demand("CancelBooking"); return
        _store.WriteAsync(s =>
        {
            var b = s.Require<Booking>(id, Missing);
            Expect(b, BookingStatus.Reserved, BookingStatus.Preparing, BookingStatus.Ready);
            if (string.IsNullOrWhiteSpace(reason)) throw new RuleException("اكتب سبب الإلغاء.");
            refund = Money.Round(refund);
            if (refund < 0 || refund > b.Collected)
                throw new RuleException($"المبلغ المردود يجب أن يكون بين صفر و{Ar.Money(b.Collected)}.");
            if (refund > 0)
                b.Payments.Add(new Payment { BookingId = b.Id, PaidAt = _clock.Now, Kind = PaymentKind.Refund, Method = refundMethod, Amount = refund, Note = "رد عند الإلغاء" });
            b.Status = BookingStatus.Cancelled;
            b.CancelReason = reason.Trim();
            b.CancelledAt = _clock.Now;
            s.Log(_clock, ActivityKind.Cancellation, $"إلغاء {b.Number} ({b.Customer?.FullName}): {b.CancelReason}", b.IsSample);
            return true;
        }); }

    private Task MoveAsync(int id, BookingStatus to, params BookingStatus[] from) => _store.WriteAsync(s =>
    {
        var b = s.Require<Booking>(id, Missing);
        Expect(b, from);
        b.Status = to;
        s.Log(_clock, ActivityKind.Booking, $"{b.Number}: {Ar.Status(to)} ({b.Customer?.FullName})", b.IsSample);
        return true;
    });

    private static void Expect(Booking b, params BookingStatus[] allowed)
    {
        if (!allowed.Contains(b.Status))
            throw new RuleException($"لا يمكن تنفيذ هذه الخطوة والحجز في حالة «{Ar.Status(b.Status)}».");
    }

    private static void EnsureSuitsOnShelf(IDataSession s, Booking b, string action)
    {
        var all = s.All<Booking>();
        foreach (var item in b.Items)
        {
            var holder = all.FirstOrDefault(o => o.Id != b.Id && o.Status == BookingStatus.Delivered && o.Items.Any(i => i.ProductId == item.ProductId));
            if (holder is not null)
                throw new RuleException($"لا يمكن {action} الحجز: «{item.Product?.Name}» ما زالت مع {holder.Customer?.FullName} ({holder.Number}).");
        }
    }
}
