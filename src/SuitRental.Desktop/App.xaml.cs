using System.Globalization;
using System.Diagnostics;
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
    private int _fatalUiErrorShown;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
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
            // Page and shell state belongs to one authenticated session. Resolve a fresh set after logout.
            services.AddTransient<DashboardViewModel>();
            services.AddTransient<BookingsViewModel>();
            services.AddTransient<CustomersViewModel>();
            services.AddTransient<InventoryViewModel>();
            services.AddTransient<DamagedItemsViewModel>();
            services.AddTransient<StocktakeViewModel>();
            services.AddTransient<ReadyMadeOutfitsViewModel>();
            services.AddTransient<PreparationViewModel>();
            services.AddTransient<SalesViewModel>();
            services.AddTransient<ReportsViewModel>();
            services.AddSingleton<AnalyticsService>();
            services.AddTransient<AnalyticsViewModel>();
            services.AddTransient<SettingsViewModel>();
            services.AddTransient<EmployeesViewModel>();
            services.AddTransient<ShellViewModel>();
            services.AddTransient<MainWindow>();

            _host = builder.Build();
            await _host.StartAsync();
            var provider = _host.Services;

            await provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
            var employeeService = provider.GetRequiredService<EmployeeService>();
            var login = new LoginWindow(employeeService, !await employeeService.HasOwnerAsync());
            login.AuthenticationSucceeded += employee => StartMainWindowAsync(login);
            if (login.ShowDialog() != true) { Shutdown(); return; }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            _log?.Write(ex);
            ShowMessage("تعذر تشغيل البرنامج. لم يتم حذف أي بيانات.\n\n" + ex.Message, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private async Task StartMainWindowAsync(LoginWindow login)
    {
        MainWindow? window = null;
        try
        {
            var provider = _host?.Services ?? throw new InvalidOperationException("خدمات التطبيق غير جاهزة.");
            var settings = await provider.GetRequiredService<SettingsService>().GetAsync();
            var sounds = provider.GetRequiredService<IUiSounds>();
            sounds.Configure(settings.SoundEnabled, settings.SoundVolume);
            UiSounds.HookButtonClicks(sounds);
            provider.GetRequiredService<ShellInfo>().ShopName = settings.ShopName;

            var shell = provider.GetRequiredService<ShellViewModel>();
            window = provider.GetRequiredService<MainWindow>();
            shell.LogoutRequested = () => ReturnToLoginAsync(window, shell);
            window.DataContext = shell;
            // Keep the login window open and shutdown explicit until the replacement is live.
            MainWindow = window;
            window.Show();
            await shell.StartAsync();
            if (!window.IsVisible) throw new InvalidOperationException("لم تظهر النافذة الرئيسية بعد تسجيل الدخول.");
            ShutdownMode = ShutdownMode.OnMainWindowClose;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            _log?.Write(ex);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (window is not null)
            {
                try { window.Close(); }
                catch (Exception closeError) { Debug.WriteLine(closeError); }
            }
            MainWindow = login;
            Authorization.SignOut();
            throw new InvalidOperationException("تم التحقق من الحساب، لكن تعذر فتح النافذة الرئيسية. يمكنك المحاولة مرة أخرى.", ex);
        }
    }

    private Task ReturnToLoginAsync(MainWindow currentWindow, ShellViewModel shell)
    {
        var provider = _host?.Services ?? throw new InvalidOperationException("خدمات التطبيق غير جاهزة.");
        var employeeService = provider.GetRequiredService<EmployeeService>();

        // Remove the principal and the session's cached page state before another login can begin.
        Authorization.SignOut();
        shell.Dispose();
        provider.GetRequiredService<ToastService>().Clear();
        currentWindow.DataContext = null;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var login = new LoginWindow(employeeService, setup: false);
        login.AuthenticationSucceeded += employee => StartMainWindowAsync(login);
        MainWindow = login;
        currentWindow.Hide();

        bool? result;
        try
        {
            result = login.ShowDialog();
        }
        catch
        {
            currentWindow.Close();
            Shutdown();
            throw;
        }

        currentWindow.Close();
        if (result != true && ReferenceEquals(MainWindow, login)) Shutdown();
        return Task.CompletedTask;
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
        e.Handled = true;
        var contextual = new InvalidOperationException("Unhandled WPF dispatcher exception; the application remains open for recovery.", e.Exception);
        Debug.WriteLine(contextual);
        _log?.Write(contextual);
        // A dispatcher exception is logged with its full stack, but a recoverable page or dialog
        // failure must not close the employee's whole session.
        if (Interlocked.Exchange(ref _fatalUiErrorShown, 1) == 0)
            ShowMessage("حدث خطأ غير متوقع. تم تسجيل التفاصيل، ويمكنك متابعة العمل أو إعادة المحاولة.", MessageBoxImage.Error);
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
