using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record AvailabilityResult(bool IsAvailable, string Message, string? Warning = null);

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
        DateOnly today, int bufferDays, int? ignoreBookingId = null)
    {
        if (returnDate < pickup) return new(false, "تاريخ الإرجاع يجب أن يكون في يوم الاستلام أو بعده.");
        if (product.Kind != ProductKind.Rental) return new(false, "هذا المنتج للبيع وليس للإيجار.");
        if (product.IsArchived) return new(false, "القطعة مؤرشفة.");
        if (product.Quantity < 1) return new(false, "القطعة مباعة.");

        var conflict = FindConflict(bookings, product.Id, pickup, returnDate, today, bufferDays, ignoreBookingId);
        if (conflict is not null)
        {
            var who = conflict.Customer?.FullName;
            var late = conflict.IsLateReturn(today) ? " ولم تُسترجع بعد" : "";
            return new(false,
                $"غير متاحة: محجوزة في {conflict.Number}{(who is null ? "" : " باسم " + who)} من {Ar.Date(conflict.PickupDate)} إلى {Ar.Date(conflict.ReturnDate)}{late}.");
        }

        if (product.Care != CareState.None)
        {
            if (pickup <= today) return new(false, $"غير متاحة اليوم: {Ar.Care(product.Care)}.");
            return new(true, "متاحة في هذه المواعيد", $"{Ar.Care(product.Care)} — تأكد من تجهيزها قبل موعد التسليم.");
        }

        return new(true, "متاحة في هذه المواعيد");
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
        if (p.Quantity < 1) return ProductStatus.OutOfStock;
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

        return current?.Status switch
        {
            BookingStatus.Preparing => ProductStatus.Preparing,
            BookingStatus.Ready => ProductStatus.Ready,
            // A reservation further ahead leaves the suit free on the shelf for now.
            BookingStatus.Reserved when current.PickupDate <= today.AddDays(ReservedWindowDays) => ProductStatus.Reserved,
            _ => ProductStatus.Available
        };
    }
}
