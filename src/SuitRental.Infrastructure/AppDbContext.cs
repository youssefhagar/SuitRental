using Microsoft.EntityFrameworkCore;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Infrastructure;

public sealed class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasDbFunction(typeof(Input).GetMethod(nameof(Input.Searchable), new[] { typeof(string) })!)
            .HasName("SuitRentalSearchable");

        b.Entity<Product>(e =>
        {
            e.Property(x => x.Code).UseCollation("NOCASE");
            e.HasIndex(x => x.Code).IsUnique();
        });

        b.Entity<Customer>(e =>
        {
            e.HasIndex(x => x.Phone).IsUnique();
            e.Ignore(x => x.LatestMeasurement);
            e.HasMany(x => x.Measurements).WithOne().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Measurements).AutoInclude();
        });
        b.Entity<Measurement>().Ignore(x => x.IsEmpty);

        b.Entity<Booking>(e =>
        {
            e.Ignore(x => x.Number);
            e.Ignore(x => x.IsOpen);
            e.Ignore(x => x.Subtotal);
            e.Ignore(x => x.Total);
            e.Ignore(x => x.DepositCollected);
            e.Ignore(x => x.Collected);
            e.Ignore(x => x.Remaining);
            e.Ignore(x => x.PaymentState);
            e.Property(x => x.StockDeducted).HasDefaultValue(false);
            e.HasIndex(x => x.PickupDate);
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.OutfitSnapshots).WithOne().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Payments).WithOne().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Customer).AutoInclude();
            e.Navigation(x => x.Items).AutoInclude();
            e.Navigation(x => x.OutfitSnapshots).AutoInclude();
            e.Navigation(x => x.Payments).AutoInclude();
        });
        b.Entity<BookingItem>(e =>
        {
            e.Property(x => x.Price).HasPrecision(12, 2);
            e.Property(x => x.Quantity).HasDefaultValue(1);
            e.Property(x => x.ReturnedQuantity).HasDefaultValue(0);
            e.Property(x => x.ProductNameSnapshot).HasDefaultValue("");
            e.Property(x => x.ProductCodeSnapshot).HasDefaultValue("");
            e.Property(x => x.ProductCategorySnapshot).HasDefaultValue("");
            e.Property(x => x.ProductKindSnapshot).HasDefaultValue(ProductKind.Rental);
            e.Property(x => x.ProductSizeSnapshot).HasDefaultValue("");
            e.Property(x => x.ProductColorSnapshot).HasDefaultValue("");
            e.Property(x => x.RentalPriceSnapshot).HasPrecision(12, 2).HasDefaultValue(0m);
            e.Property(x => x.IsAdditionalProductSnapshot).HasDefaultValue(false);
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.Navigation(x => x.Product).AutoInclude();
        });
        b.Entity<BookingOutfitSnapshot>(e =>
        {
            e.Property(x => x.OriginalConfiguredPrice).HasPrecision(12, 2);
            e.Property(x => x.FinalPrice).HasPrecision(12, 2);
            e.Property(x => x.Units).HasDefaultValue(1);
            e.HasIndex(x => x.BookingId);
            e.HasMany(x => x.Components).WithOne().HasForeignKey(x => x.BookingOutfitSnapshotId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Components).AutoInclude();
        });
        b.Entity<BookingOutfitComponentSnapshot>(e =>
        {
            e.Property(x => x.OriginalRentalPriceSnapshot).HasPrecision(12, 2);
            e.Property(x => x.ReplacementRentalPriceSnapshot).HasPrecision(12, 2);
            e.HasIndex(x => new { x.BookingOutfitSnapshotId, x.ComponentIdSnapshot }).IsUnique();
            e.HasIndex(x => x.BookingItemId).IsUnique();
            e.HasOne(x => x.BookingItem).WithMany().HasForeignKey(x => x.BookingItemId).OnDelete(DeleteBehavior.SetNull);
        });
        b.Entity<ReadyMadeOutfit>(e =>
        {
            e.Property(x => x.FixedPrice).HasPrecision(12, 2);
            e.HasMany(x => x.Components).WithOne().HasForeignKey(x => x.OutfitId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Components).AutoInclude();
        });
        b.Entity<ReadyMadeOutfitComponent>(e =>
        {
            e.HasIndex(x => new { x.OutfitId, x.ProductId }).IsUnique();
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<Payment>().Ignore(x => x.SignedAmount);

        b.Entity<Sale>(e =>
        {
            e.Ignore(x => x.Number);
            e.Ignore(x => x.Subtotal);
            e.Ignore(x => x.Total);
            e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Items).AutoInclude();
        });
        b.Entity<SaleItem>(e =>
        {
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.Navigation(x => x.Product).AutoInclude();
        });

        b.Entity<ActivityEntry>().HasIndex(x => x.At);
        b.Entity<DamagedItem>(e =>
        {
            e.HasIndex(x => new { x.ProductId, x.Status });
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.Navigation(x => x.Product).AutoInclude();
        });
        b.Entity<Stocktake>(e =>
        {
            e.Ignore(x => x.Number);
            e.HasIndex(x => x.Status);
            e.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.StocktakeId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Items).AutoInclude();
        });
        b.Entity<StocktakeItem>(e =>
        {
            e.Ignore(x => x.ExpectedQuantity);
            e.Ignore(x => x.Difference);
            e.HasIndex(x => new { x.StocktakeId, x.ProductId }).IsUnique();
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.Navigation(x => x.Product).AutoInclude();
        });
        b.Entity<ShopSettings>();
        b.Entity<Employee>(e =>
        {
            // Keep this explicit: the existing upgrade SQL and persisted databases use Employees.
            e.ToTable("Employees");
            e.HasIndex(x => x.Username).IsUnique();
            e.Property(x => x.Username).UseCollation("NOCASE");
        });
    }
}
