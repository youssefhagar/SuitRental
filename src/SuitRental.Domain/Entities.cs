namespace SuitRental.Domain;

public abstract class Entity
{
    public int Id { get; set; }
}

public class Product : Entity
{
    public ProductKind Kind { get; set; } = ProductKind.Rental;
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Model { get; set; } = "";
    public string Size { get; set; } = "";
    public string Color { get; set; } = "";
    public decimal RentalPrice { get; set; }
    public decimal SalePrice { get; set; }
    public decimal PurchaseCost { get; set; }
    /// <summary>Usable physical units for rental stock; retail quantities are sale stock.</summary>
    public int Quantity { get; set; } = 1;
    public ProductCondition Condition { get; set; } = ProductCondition.Excellent;
    public CareState Care { get; set; } = CareState.None;
    public string Notes { get; set; } = "";
    /// <summary>File name inside the images folder, never a full path.</summary>
    public string? ImageFile { get; set; }
    public bool IsArchived { get; set; }
    public bool IsSample { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class Customer : Entity
{
    public string FullName { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Address { get; set; } = "";
    public string Notes { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public bool IsSample { get; set; }
    public List<Measurement> Measurements { get; set; } = new();

    public Measurement? LatestMeasurement =>
        Measurements.OrderByDescending(m => m.TakenAt).ThenByDescending(m => m.Id).FirstOrDefault();
}

/// <summary>Body measurements in centimetres. A new record is kept each time they are retaken.</summary>
public class Measurement : Entity
{
    public int CustomerId { get; set; }
    public DateTime TakenAt { get; set; }
    public decimal? Shoulder { get; set; }
    public decimal? Chest { get; set; }
    public decimal? Waist { get; set; }
    public decimal? Hips { get; set; }
    public decimal? JacketLength { get; set; }
    public decimal? SleeveLength { get; set; }
    public decimal? TrouserLength { get; set; }
    public decimal? Neck { get; set; }
    public string Notes { get; set; } = "";

    public bool IsEmpty =>
        Shoulder is null && Chest is null && Waist is null && Hips is null && JacketLength is null &&
        SleeveLength is null && TrouserLength is null && Neck is null && string.IsNullOrWhiteSpace(Notes);
}

public class Booking : Entity
{
    public int CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateOnly PickupDate { get; set; }
    public DateOnly ReturnDate { get; set; }
    public BookingStatus Status { get; set; } = BookingStatus.Reserved;
    public decimal Discount { get; set; }
    public decimal ExtraCharges { get; set; }
    public string ExtraChargesNote { get; set; } = "";
    public string Notes { get; set; } = "";
    public string CancelReason { get; set; } = "";
    public DateTime? CancelledAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public DateTime? ReturnedAt { get; set; }
    public bool IsSample { get; set; }
    /// <summary>Persisted idempotency marker; false on pre-migration bookings.</summary>
    public bool StockDeducted { get; set; }
    public List<BookingItem> Items { get; set; } = new();
    public List<BookingOutfitSnapshot> OutfitSnapshots { get; set; } = new();
    public List<Payment> Payments { get; set; } = new();

    public string Number => $"B-{Id:00000}";

    public bool IsOpen => Status is not (BookingStatus.Returned or BookingStatus.Cancelled);

    public decimal Subtotal
    {
        get
        {
            // Outfit component and additional-product rows preserve item-level rental prices,
            // while the outfit snapshot carries the authoritative customized bundle total.
            var outfitIds = OutfitSnapshots.Where(x => x.OutfitIdSnapshot.HasValue)
                .Select(x => x.OutfitIdSnapshot!.Value).ToHashSet();
            return Money.Round(
                Items.Where(i => i.OutfitIdSnapshot is not int outfitId || !outfitIds.Contains(outfitId)).Sum(i => i.Price * i.Quantity) +
                OutfitSnapshots.Sum(x => x.FinalPrice));
        }
    }

    public decimal Total => Money.Round(Math.Max(0, Subtotal - Discount + ExtraCharges));

    public decimal DepositCollected => Payments.Where(p => p.Kind == PaymentKind.Deposit).Sum(p => p.Amount);

    /// <summary>Money actually kept by the shop for this booking.</summary>
    public decimal Collected => Payments.Sum(p => p.SignedAmount);

    /// <summary>What the customer still owes. A cancelled booking owes nothing.</summary>
    public decimal Remaining => Status == BookingStatus.Cancelled ? 0 : Math.Max(0, Total - Collected);

    public PaymentState PaymentState =>
        Collected <= 0 && Total > 0 ? PaymentState.Unpaid :
        Collected < Total ? PaymentState.Partial : PaymentState.Paid;

    public bool IsLatePickup(DateOnly today) =>
        Status is BookingStatus.Reserved or BookingStatus.Preparing or BookingStatus.Ready && today > PickupDate;

    public bool IsLateReturn(DateOnly today) => Status == BookingStatus.Delivered && today > ReturnDate;

    public bool IsLate(DateOnly today) => IsLatePickup(today) || IsLateReturn(today);
}

public class BookingItem : Entity
{
    public int BookingId { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public decimal Price { get; set; }
    /// <summary>Number of units reserved from the shared product stock.</summary>
    public int Quantity { get; set; } = 1;
    public int ReturnedQuantity { get; set; }
    public string Notes { get; set; } = "";
    public int? OutfitIdSnapshot { get; set; }
    public string OutfitNameSnapshot { get; set; } = "";
    public string PricingSnapshot { get; set; } = "";
    public string ProductNameSnapshot { get; set; } = "";
    public string ProductCodeSnapshot { get; set; } = "";
    public string ProductCategorySnapshot { get; set; } = "";
    public ProductKind ProductKindSnapshot { get; set; }
    public string ProductSizeSnapshot { get; set; } = "";
    public string ProductColorSnapshot { get; set; } = "";
    public decimal RentalPriceSnapshot { get; set; }
    public bool IsAdditionalProductSnapshot { get; set; }
}

public enum OutfitPricingMode { Fixed, SumOfComponents }

public enum BookingComponentSnapshotStatus { Included, Replaced, Removed }

/// <summary>Booking-time copy of an outfit. OutfitIdSnapshot intentionally has no FK.</summary>
public class BookingOutfitSnapshot : Entity
{
    public int BookingId { get; set; }
    public int? OutfitIdSnapshot { get; set; }
    public string OutfitNameSnapshot { get; set; } = "";
    public OutfitPricingMode PricingModeSnapshot { get; set; }
    public decimal OriginalConfiguredPrice { get; set; }
    public decimal FinalPrice { get; set; }
    public int Units { get; set; } = 1;
    public List<BookingOutfitComponentSnapshot> Components { get; set; } = new();
}

public enum DamagedItemStatus { AwaitingRepair, RepairedAndReturned }

/// <summary>Auditable record for one physical unit removed from usable rental stock.</summary>
public class DamagedItem : Entity
{
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public DateTime DamagedAt { get; set; }
    public string Reason { get; set; } = "";
    public string Notes { get; set; } = "";
    public DamagedItemStatus Status { get; set; }
    public DateTime? ReturnedAt { get; set; }
}

/// <summary>
/// One physical count of the shop. Every active product becomes a line holding what the system
/// recorded at that moment; the stock itself changes only when the count is posted.
/// </summary>
public class Stocktake : Entity
{
    public DateTime StartedAt { get; set; }
    /// <summary>Name of the signed-in employee, kept as text so the record outlives the account.</summary>
    public string StartedByName { get; set; } = "";
    public StocktakeStatus Status { get; set; } = StocktakeStatus.InProgress;
    public DateTime? CompletedAt { get; set; }
    public string CompletedByName { get; set; } = "";
    public DateTime? CancelledAt { get; set; }
    public string CancelReason { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool IsSample { get; set; }
    public List<StocktakeItem> Items { get; set; } = new();

    public string Number => $"J-{Id:00000}";
}

/// <summary>One product in a stocktake. The snapshots are what the system held when the line was counted.</summary>
public class StocktakeItem : Entity
{
    public int StocktakeId { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public string ProductNameSnapshot { get; set; } = "";
    public string ProductCodeSnapshot { get; set; } = "";
    public string ProductCategorySnapshot { get; set; } = "";
    public ProductKind ProductKindSnapshot { get; set; }
    /// <summary>Usable units on record, including any that are with customers.</summary>
    public int SystemQuantity { get; set; }
    /// <summary>Rental units with customers at that moment. Always zero for retail goods.</summary>
    public int OutQuantity { get; set; }
    /// <summary>Units found in the shop. Null until the line is counted.</summary>
    public int? CountedQuantity { get; set; }
    public string Note { get; set; } = "";

    /// <summary>Units that should have been in the shop: on record minus out with customers.</summary>
    public int ExpectedQuantity => SystemQuantity - OutQuantity;
    /// <summary>What the stock must change by. Null until the line is counted.</summary>
    public int? Difference => CountedQuantity is null ? null : CountedQuantity - ExpectedQuantity;
}

/// <summary>
/// One original outfit component and its booking-time state. Product IDs are scalar snapshots,
/// not foreign keys, so later inventory edits cannot rewrite or remove this history.
/// </summary>
public class BookingOutfitComponentSnapshot : Entity
{
    public int BookingOutfitSnapshotId { get; set; }
    public int? BookingItemId { get; set; }
    public BookingItem? BookingItem { get; set; }
    public int? ComponentIdSnapshot { get; set; }
    public int? OriginalProductIdSnapshot { get; set; }
    public string OriginalProductNameSnapshot { get; set; } = "";
    public string OriginalProductCodeSnapshot { get; set; } = "";
    public string OriginalProductCategorySnapshot { get; set; } = "";
    public ProductKind OriginalProductKindSnapshot { get; set; }
    public string OriginalProductSizeSnapshot { get; set; } = "";
    public string OriginalProductColorSnapshot { get; set; } = "";
    public decimal OriginalRentalPriceSnapshot { get; set; }
    public bool IsRequiredSnapshot { get; set; }
    public BookingComponentSnapshotStatus Status { get; set; }
    public int? ReplacementProductIdSnapshot { get; set; }
    public string ReplacementProductNameSnapshot { get; set; } = "";
    public string ReplacementProductCodeSnapshot { get; set; } = "";
    public string ReplacementProductCategorySnapshot { get; set; } = "";
    public ProductKind? ReplacementProductKindSnapshot { get; set; }
    public string ReplacementProductSizeSnapshot { get; set; } = "";
    public string ReplacementProductColorSnapshot { get; set; } = "";
    public decimal? ReplacementRentalPriceSnapshot { get; set; }
}

public class ReadyMadeOutfit : Entity
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string? ImageFile { get; set; }
    public OutfitPricingMode PricingMode { get; set; }
    public decimal? FixedPrice { get; set; }
    public bool IsActive { get; set; } = true;
    public List<ReadyMadeOutfitComponent> Components { get; set; } = new();
}

public class ReadyMadeOutfitComponent : Entity
{
    public int OutfitId { get; set; }
    public int ProductId { get; set; }
    public bool IsRequired { get; set; } = true;
    public int DisplayOrder { get; set; }
}

public class Payment : Entity
{
    public int BookingId { get; set; }
    public DateTime PaidAt { get; set; }
    public PaymentKind Kind { get; set; }
    public PaymentMethod Method { get; set; }
    public decimal Amount { get; set; }
    public string Note { get; set; } = "";

    public decimal SignedAmount => Kind == PaymentKind.Refund ? -Amount : Amount;
}

/// <summary>A direct sale, paid in full at the counter.</summary>
public class Sale : Entity
{
    public DateTime SoldAt { get; set; }
    public int? CustomerId { get; set; }
    public string CustomerName { get; set; } = "";
    public decimal Discount { get; set; }
    public PaymentMethod Method { get; set; }
    public string Notes { get; set; } = "";
    public bool IsVoided { get; set; }
    public DateTime? VoidedAt { get; set; }
    public bool IsSample { get; set; }
    public List<SaleItem> Items { get; set; } = new();

    public string Number => $"S-{Id:00000}";
    public decimal Subtotal => Items.Sum(i => i.UnitPrice * i.Quantity);
    public decimal Total => Money.Round(Math.Max(0, Subtotal - Discount));
}

public class SaleItem : Entity
{
    public int SaleId { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

public class ActivityEntry : Entity
{
    public DateTime At { get; set; }
    public ActivityKind Kind { get; set; }
    public string Text { get; set; } = "";
    public bool IsSample { get; set; }
}

public class ShopSettings : Entity
{
    public string ShopName { get; set; } = "محل البدل";
    public string ShopPhone { get; set; } = "";
    public bool SoundEnabled { get; set; } = true;
    /// <summary>0 to 100.</summary>
    public int SoundVolume { get; set; } = 25;
    /// <summary>Days a suit stays blocked after its return date, for cleaning.</summary>
    public int CleaningBufferDays { get; set; } = 1;
}

/// <summary>Local application account. Permission keys are stored as a JSON array for forward compatibility.</summary>
public class Employee : Entity
{
    public string FullName { get; set; } = "";
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public bool IsOwner { get; set; }
    public bool IsActive { get; set; } = true;
    public string PermissionsJson { get; set; } = "[]";
    public DateTime CreatedAt { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public string StatusLabel => IsActive ? "نشط" : "موقوف";
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public string RoleLabel => IsOwner ? "مالك" : "موظف";
}

public static class Money
{
    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

/// <summary>A broken business rule. The message is Arabic and safe to show to the user.</summary>
public class RuleException : Exception
{
    public RuleException(string message) : base(message) { }
}
