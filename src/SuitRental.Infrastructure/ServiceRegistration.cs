using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SuitRental.Application;

namespace SuitRental.Infrastructure;

public static class ServiceRegistration
{
    public static IServiceCollection AddSuitRentalCore(this IServiceCollection services, AppPaths paths)
    {
        services.AddSingleton(paths);
        // Pooling is off so the database file is released as soon as the app closes it.
        services.AddDbContextFactory<AppDbContext>(o => o.UseSqlite($"Data Source={paths.Database};Pooling=False"));
        services.AddSingleton<DatabaseInitializer>();
        services.AddSingleton<DatabaseBackupService>();
        services.AddSingleton<IDataStore, EfDataStore>();
        services.AddSingleton<IImageStore, ImageStore>();
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<BookingService>();
        services.AddSingleton<InventoryService>();
        services.AddSingleton<DamagedItemsService>();
        services.AddSingleton<StocktakeService>();
        services.AddSingleton<CustomerService>();
        services.AddSingleton<SalesService>();
        services.AddSingleton<DashboardService>();
        services.AddSingleton<ReportService>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<SampleDataService>();
        services.AddSingleton<EmployeeService>();
        services.AddSingleton<ReadyMadeOutfitService>();
        return services;
    }
}
