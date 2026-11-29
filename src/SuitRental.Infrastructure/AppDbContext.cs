using Microsoft.EntityFrameworkCore;
using SuitRental.Domain;

namespace SuitRental.Infrastructure;

public sealed class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder b)
    {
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
            e.HasIndex(x => x.PickupDate);
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Payments).WithOne().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Customer).AutoInclude();
            e.Navigation(x => x.Items).AutoInclude();
            e.Navigation(x => x.Payments).AutoInclude();
        });
        b.Entity<BookingItem>(e =>
        {
            e.Property(x => x.Price).HasPrecision(12, 2);
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.Navigation(x => x.Product).AutoInclude();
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
