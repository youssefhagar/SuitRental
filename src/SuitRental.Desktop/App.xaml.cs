using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SuitRental.Application;
using SuitRental.Desktop.Services;
using SuitRental.Desktop.ViewModels;
using SuitRental.Desktop.Views;
using SuitRental.Infrastructure;

namespace SuitRental.Desktop;

public partial class App : System.Windows.Application
{
    private IHost? _host;
    private Mutex? _singleInstance;
    private IErrorLog? _log;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ConfigureCulture();

        _singleInstance = new Mutex(true, "Local\\SuitRental.SingleInstance", out var first);
        if (!first)
        {
            ShowMessage("البرنامج مفتوح بالفعل.", MessageBoxImage.Information);
            Shutdown();
            return;
        }

        try
        {
            var paths = new AppPaths();
            _log = new FileErrorLog(paths);
            DispatcherUnhandledException += OnUnhandled;

            var builder = Host.CreateApplicationBuilder();
            var services = builder.Services;
            services.AddSuitRentalCore(paths);

            services.AddSingleton(_log);
            services.AddSingleton(new DataLocations(paths.Database, paths.Images, paths.Backups, paths.Root));
            services.AddSingleton<ToastService>();
            services.AddSingleton<INotifier>(p => p.GetRequiredService<ToastService>());
            services.AddSingleton<IDialogService, DialogService>();
            services.AddSingleton<IUiSounds, UiSounds>();
            services.AddSingleton<IReportPrinter, ReportPrinter>();
            services.AddSingleton<INavigator, Navigator>();
            services.AddSingleton<Ui>();
            services.AddSingleton<ShellInfo>();
            services.AddSingleton<BookingWorkflow>();
            services.AddSingleton<DashboardViewModel>();
            services.AddSingleton<BookingsViewModel>();
            services.AddSingleton<CustomersViewModel>();
            services.AddSingleton<InventoryViewModel>();
            services.AddSingleton<PreparationViewModel>();
            services.AddSingleton<SalesViewModel>();
            services.AddSingleton<ReportsViewModel>();
            services.AddSingleton<AnalyticsService>();
            services.AddSingleton<AnalyticsViewModel>();
            services.AddSingleton<SettingsViewModel>();
            services.AddSingleton<ShellViewModel>();
            services.AddSingleton<MainWindow>();

            _host = builder.Build();
            await _host.StartAsync();
            var provider = _host.Services;

            await provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
            var settings = await provider.GetRequiredService<SettingsService>().GetAsync();
            var sounds = provider.GetRequiredService<IUiSounds>();
            sounds.Configure(settings.SoundEnabled, settings.SoundVolume);
            UiSounds.HookButtonClicks(sounds);
            provider.GetRequiredService<ShellInfo>().ShopName = settings.ShopName;

            var shell = provider.GetRequiredService<ShellViewModel>();
            var window = provider.GetRequiredService<MainWindow>();
            window.DataContext = shell;
            MainWindow = window;
            window.Show();
            await shell.StartAsync();
        }
        catch (Exception ex)
        {
            _log?.Write(ex);
            ShowMessage("تعذر تشغيل البرنامج. لم يتم حذف أي بيانات.\n\n" + ex.Message, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        base.OnExit(e);
        if (_host is not null)
        {
            // Nothing is buffered: every change is committed to the database when it is made.
            var host = _host;
            _host = null;
            await host.StopAsync(TimeSpan.FromSeconds(2));
            host.Dispose();
        }
        _singleInstance?.Dispose();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _log?.Write(e.Exception);
        ShowMessage("حدث خطأ غير متوقع. تم تسجيله، ويمكنك متابعة العمل.\n\n" + e.Exception.Message, MessageBoxImage.Error);
        // Before the main window exists there is nothing to return to.
        if (MainWindow is not { IsVisible: true }) Shutdown(1);
        e.Handled = true;
    }

    private static void ShowMessage(string text, MessageBoxImage icon) =>
        MessageBox.Show(text, "إدارة محل البدل", MessageBoxButton.OK, icon, MessageBoxResult.OK,
            MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

    /// <summary>Arabic (Egypt) with the Gregorian calendar and day/month/year dates.</summary>
    private static void ConfigureCulture()
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("ar-EG").Clone();
        culture.DateTimeFormat.Calendar = new GregorianCalendar();
        culture.DateTimeFormat.ShortDatePattern = "dd/MM/yyyy";
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("ar-EG")));
    }
}
