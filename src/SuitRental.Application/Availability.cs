using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record AvailabilityResult(bool IsAvailable, string Message, string? Warning = null);
public sealed record QuantityAvailabilityResult(int AvailableQuantity, int PeakReserved, string Message);

/// <summary>The single source of truth for "can this suit be booked?" and "what is it doing now?".</summary>
public static class Availability
{
    public const int ReservedWindowDays = 2;

    /// <summary>Last day a booking keeps a suit busy, including the cleaning buffer.
    /// A suit that is late stays busy at least until today.</summary>
    public static DateOnly BlockedUntil(Booking b, DateOnly today, int bufferDays)
    {
        var end = b.IsLateReturn(today) ? today : b.ReturnDate;
        return end.AddDays(bufferDays);
    }

    public static Booking? FindConflict(IEnumerable<Booking> bookings, int productId, DateOnly pickup, DateOnly returnDate,
        DateOnly today, int bufferDays, int? ignoreBookingId = null)
    {
        var requestedEnd = returnDate.AddDays(bufferDays);
        return bookings
            .Where(b => b.IsOpen && b.Id != ignoreBookingId && b.Items.Any(i => i.ProductId == productId))
            .OrderBy(b => b.PickupDate)
            .FirstOrDefault(b => pickup <= BlockedUntil(b, today, bufferDays) && b.PickupDate <= requestedEnd);
    }

    public static AvailabilityResult Check(Product product, IEnumerable<Booking> bookings, DateOnly pickup, DateOnly returnDate,
        DateOnly today, int bufferDays, int? ignoreBookingId = null, int requestedQuantity = 1)
    {
        if (returnDate < pickup) return new(false, "تاريخ الإرجاع يجب أن يكون في يوم الاستلام أو بعده.");
        if (product.Kind != ProductKind.Rental) return new(false, "هذا المنتج للبيع وليس للإيجار.");
        if (product.IsArchived) return new(false, "القطعة مؤرشفة.");

        if (requestedQuantity < 1) return new(false, "الكمية المطلوبة يجب أن تكون واحدة على الأقل.");
        var quantity = QuantityFor(product, bookings, pickup, returnDate, today, bufferDays, ignoreBookingId);
        if (quantity.AvailableQuantity < requestedQuantity)
        {
            return new(false, quantity.AvailableQuantity == 0
                ? $"غير متاحة: الكمية المطلوبة محجوزة خلال هذه الفترة. المتاح {quantity.AvailableQuantity}."
                : $"غير متاحة: الكمية المتاحة لا تكفي للعدد المطلوب. المتاح {quantity.AvailableQuantity}.");
        }

        if (product.Care != CareState.None)
        {
            if (pickup <= today) return new(false, $"غير متاحة اليوم: {Ar.Care(product.Care)}.");
            return new(true, "متاحة في هذه المواعيد", $"{Ar.Care(product.Care)} — تأكد من تجهيزها قبل موعد التسليم.");
        }

        return new(true, "متاحة في هذه المواعيد");
    }

    /// <summary>Counts all booking demand for a product, regardless of whether it came from an outfit or an independent line.</summary>
    public static QuantityAvailabilityResult QuantityFor(Product product, IEnumerable<Booking> bookings, DateOnly pickup,
        DateOnly returnDate, DateOnly today, int bufferDays, int? ignoreBookingId = null)
    {
        if (returnDate < pickup) return new(0, 0, "تاريخ الإرجاع يجب أن يكون في يوم الاستلام أو بعده.");
        var requestedEnd = returnDate.AddDays(bufferDays);
        var intervals = bookings.Where(b => b.IsOpen && !b.StockDeducted && b.Id != ignoreBookingId)
            .SelectMany(b => b.Items.Where(i => i.ProductId == product.Id && i.Quantity > 0)
                .Select(i => (Start: b.PickupDate, End: BlockedUntil(b, today, bufferDays), Units: i.Quantity)))
            .Where(x => pickup <= x.End && x.Start <= requestedEnd).ToList();
        var boundaries = intervals.SelectMany(x => new[] { x.Start, x.End.AddDays(1) })
            .Append(pickup).Append(requestedEnd.AddDays(1)).Distinct().OrderBy(x => x).ToList();
        var peak = 0;
        foreach (var day in boundaries.Where(d => d >= pickup && d <= requestedEnd))
            peak = Math.Max(peak, intervals.Where(x => x.Start <= day && x.End >= day).Sum(x => x.Units));
        var ownDeducted = ignoreBookingId is int ignoredId
            ? bookings.Where(b => b.Id == ignoredId && b.StockDeducted && b.IsOpen)
                .SelectMany(b => b.Items.Where(i => i.ProductId == product.Id)
                    .Select(i => Math.Max(0, i.Quantity - i.ReturnedQuantity))).Sum()
            : 0;
        var usable = product.IsArchived || product.Kind != ProductKind.Rental ? 0 : Math.Max(0, product.Quantity + ownDeducted);
        return new(Math.Max(0, usable - peak), peak, "");
    }

    public static int PeakReserved(IEnumerable<Booking> bookings, int productId, DateOnly today, int bufferDays)
    {
        var intervals = bookings.Where(b => b.IsOpen && !b.StockDeducted).SelectMany(b => b.Items.Where(i => i.ProductId == productId && i.Quantity > 0)
            .Select(i => (Start: b.PickupDate, End: BlockedUntil(b, today, bufferDays), Units: i.Quantity))).ToList();
        return intervals.SelectMany(x => new[] { x.Start, x.End })
            .Distinct().Select(day => intervals.Where(x => x.Start <= day && x.End >= day).Sum(x => x.Units)).DefaultIfEmpty(0).Max();
    }

    /// <summary>The booking that currently explains where a suit is: out with a customer first,
    /// otherwise the open booking whose period covers today or comes next.</summary>
    public static Booking? CurrentBooking(IEnumerable<Booking> bookings, int productId)
    {
        return bookings
            .Where(b => b.IsOpen && b.Items.Any(i => i.ProductId == productId))
            .OrderByDescending(b => b.Status == BookingStatus.Delivered)
            .ThenBy(b => b.PickupDate)
            .FirstOrDefault();
    }

    public static ProductStatus StatusOf(Product p, IEnumerable<Booking> bookings, DateOnly today)
    {
        if (p.IsArchived) return ProductStatus.Archived;
        if (p.Kind == ProductKind.Retail) return ProductStatus.Available;

        var current = CurrentBooking(bookings, p.Id);
        if (current?.Status == BookingStatus.Delivered)
            return current.IsLateReturn(today) ? ProductStatus.Late : ProductStatus.Rented;

        switch (p.Care)
        {
            case CareState.Cleaning: return ProductStatus.Cleaning;
            case CareState.Maintenance: return ProductStatus.Maintenance;
            case CareState.Alteration: return ProductStatus.Alteration;
        }

        var status = current?.Status switch
        {
            BookingStatus.Preparing => ProductStatus.Preparing,
            BookingStatus.Ready => ProductStatus.Ready,
            // A reservation further ahead leaves the suit free on the shelf for now.
            BookingStatus.Reserved when current.PickupDate <= today.AddDays(ReservedWindowDays) => ProductStatus.Reserved,
            _ => ProductStatus.Available
        };
        return status == ProductStatus.Available && p.Quantity < 1 ? ProductStatus.OutOfStock : status;
    }
}
