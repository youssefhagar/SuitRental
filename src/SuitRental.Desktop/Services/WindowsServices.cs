using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SuitRental.Application;
using SuitRental.Desktop.Controls;
using SuitRental.Desktop.ViewModels;
using SuitRental.Desktop.Views;
using SuitRental.Domain;
using SuitRental.Infrastructure;

namespace SuitRental.Desktop.Services;

public sealed record Toast(string Message, Tone Tone, string IconKey, bool IsBookingCreated = false,
    string CustomerName = "", string CustomerPhone = "", string Paid = "", string Remaining = "");

/// <summary>Short messages shown at the bottom of whichever window is in front.</summary>
public sealed class ToastService : INotifier
{
    private readonly Dictionary<Toast, DispatcherTimer> _timers = new();
    public ObservableCollection<Toast> Items { get; } = new();

    /// <summary>Lets the toast control in every window show the same list.</summary>
    public static ToastService? Current { get; private set; }

    public ToastService() => Current = this;

    public void Clear() => DismissAll();

    public void Dismiss(Toast toast)
    {
        if (_timers.Remove(toast, out var timer))
        {
            timer.Stop();
            timer.Tick -= OnTimerTick;
        }
        Items.Remove(toast);
    }

    public void DismissAll()
    {
        foreach (var toast in Items.ToArray()) Dismiss(toast);
    }

    public void Show(ToastKind kind, string message)
    {
        var toast = kind switch
        {
            ToastKind.Success => new Toast(message, Tone.Success, "Icon.CircleCheck"),
            ToastKind.Warning => new Toast(message, Tone.Warning, "Icon.TriangleAlert"),
            ToastKind.Error => new Toast(message, Tone.Danger, "Icon.TriangleAlert"),
            _ => new Toast(message, Tone.Info, "Icon.Info")
        };
        Add(toast, TimeSpan.FromSeconds(kind == ToastKind.Success ? 3.5 : 7));
    }

    public void BookingCreated(BookingCreatedNotification notification)
    {
        var toast = new Toast("", Tone.Success, "Icon.CircleCheck", true,
            notification.CustomerName, notification.CustomerPhone, notification.Paid, notification.Remaining);
        Add(toast, TimeSpan.FromSeconds(7));
    }

    private void Add(Toast toast, TimeSpan duration)
    {
        DismissAll();
        Items.Add(toast);
        var timer = new DispatcherTimer { Interval = duration };
        timer.Tick += OnTimerTick;
        _timers.Add(toast, timer);
        timer.Start();
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (sender is not DispatcherTimer timer) return;
        var toast = _timers.FirstOrDefault(pair => ReferenceEquals(pair.Value, timer)).Key;
        if (toast is not null) Dismiss(toast);
    }
}

public sealed class DialogService : IDialogService
{
    private readonly Func<Ui> _ui;
    private readonly IImageStore _images;

    public DialogService(IServiceProvider services) =>
        // Resolved on demand because Ui itself depends on this service.
        (_ui, _images) = (() => (Ui)services.GetService(typeof(Ui))!, (IImageStore)services.GetService(typeof(IImageStore))!);

    private static Window? ActiveWindow =>
        System.Windows.Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
        ?? System.Windows.Application.Current.MainWindow;

    public Task<bool> ShowAsync(DialogViewModel dialog)
    {
        var window = new DialogWindow(dialog) { Owner = ActiveWindow };
        return Task.FromResult(window.ShowDialog() == true);
    }

    public Task<bool> ShowOutfitComponentPickerAsync(OutfitComponentPickerViewModel picker)
    {
        var window = new OutfitComponentPickerWindow(picker) { Owner = ActiveWindow };
        return Task.FromResult(window.ShowDialog() == true);
    }

    public Task<Product?> ShowDamagedProductPickerAsync(IEnumerable<Product> products, int? selectedProductId)
    {
        var picker = new DamagedProductPickerViewModel(_images, products, selectedProductId);
        var window = new DamagedProductPickerWindow(picker) { Owner = ActiveWindow };
        return Task.FromResult(window.ShowDialog() == true ? picker.SelectedProduct : null);
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirmText, bool destructive = false) =>
        ShowAsync(new ConfirmViewModel(_ui(), title, message, confirmText, destructive));

    public string? PickImage()
    {
        var picker = new OpenFileDialog
        {
            Title = "اختر صورة القطعة",
            Filter = "الصور (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp",
            CheckFileExists = true
        };
        return picker.ShowDialog(ActiveWindow) == true ? picker.FileName : null;
    }

    public bool CanDecodeImage(string path)
    {
        try { return ImageLoader.Decode(path, 64) is not null; }
        catch (Exception) { return false; }
    }

    public string? PickSaveFile(string suggestedName, string filter)
    {
        var picker = new SaveFileDialog { FileName = suggestedName, Filter = filter, AddExtension = true };
        return picker.ShowDialog(ActiveWindow) == true ? picker.FileName : null;
    }

    public void OpenFolder(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
}

/// <summary>Plays the synthesized sounds. A new sound replaces the previous one, so they never pile up.</summary>
public sealed class UiSounds : IUiSounds
{
    private const string ClickSoundFile = "Assets/Sounds/denielcz-immersivecontrol-button-click-sound-463065.mp3";
    private readonly Dictionary<UiSound, SoundPlayer> _players = new();
    private readonly IErrorLog _log;
    private MediaPlayer? _newClickPlayer;
    private bool _newClickReady;
    private bool _newClickPending;
    private bool _enabled = true;
    private DateTime _last = DateTime.MinValue;
    private static bool _clickHandlerRegistered;

    public UiSounds(IErrorLog log) => _log = log;

    public void Configure(bool enabled, int volume)
    {
        _enabled = enabled && volume > 0;
        _newClickPlayer?.Close();
        _newClickPlayer = null;
        _newClickReady = false;
        _newClickPending = false;
        foreach (var player in _players.Values) player.Dispose();
        _players.Clear();
        if (!_enabled) return;
        try
        {
            foreach (var sound in Enum.GetValues<UiSound>())
            {
                var player = new SoundPlayer(new MemoryStream(SoundSynth.Render(sound, volume)));
                player.Load();
                _players[sound] = player;
            }

            var clickPath = Path.Combine(AppContext.BaseDirectory, ClickSoundFile);
            if (File.Exists(clickPath))
            {
                _newClickPlayer = new MediaPlayer { Volume = Math.Clamp(volume / 100d, 0d, 1d) };
                _newClickPlayer.MediaOpened += (_, _) =>
                {
                    _newClickReady = true;
                    if (_newClickPending) PlayNewClickNow();
                };
                _newClickPlayer.MediaFailed += (_, e) => _log.Write(e.ErrorException);
                _newClickPlayer.Open(new Uri(clickPath, UriKind.Absolute));
            }
        }
        catch (Exception ex) { _log.Write(ex); _enabled = false; }
    }

    private void PlayNewClick()
    {
        if (!_enabled || _newClickPlayer is null) return;
        var now = DateTime.UtcNow;
        if (now - _last < TimeSpan.FromMilliseconds(250)) return;
        _last = now;
        if (!_newClickReady) { _newClickPending = true; return; }
        PlayNewClickNow();
    }

    private void PlayNewClickNow()
    {
        if (_newClickPlayer is null) return;
        _newClickPending = false;
        try
        {
            _newClickPlayer.Stop();
            _newClickPlayer.Position = TimeSpan.Zero;
            _newClickPlayer.Play();
        }
        catch (Exception ex) { _log.Write(ex); }
    }

    public void Play(UiSound sound)
    {
        if (!_enabled || !_players.TryGetValue(sound, out var player)) return;
        var now = DateTime.UtcNow;
        // Clicks yield to anything that just played; outcomes are always heard.
        if (sound == UiSound.Click && now - _last < TimeSpan.FromMilliseconds(250)) return;
        _last = now;
        // A machine without an audio device must not break the action that triggered the sound.
        try { player.Play(); }
        catch (Exception ex) { _log.Write(ex); _enabled = false; }
    }

    /// <summary>Gives a click sound to the buttons whose style asks for it.</summary>
    public static void HookButtonClicks(IUiSounds sounds)
    {
        if (_clickHandlerRegistered) return;
        _clickHandlerRegistered = true;
        EventManager.RegisterClassHandler(typeof(ButtonBase), ButtonBase.ClickEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is ButtonBase b)
            {
                if (Ux.GetClickSound(b)) sounds.Play(UiSound.Click);
                else if (b is Button && sounds is UiSounds uiSounds) uiSounds.PlayNewClick();
            }
        }));
    }
}

public sealed class FileErrorLog : IErrorLog
{
    private readonly AppPaths _paths;
    private readonly object _lock = new();

    public FileErrorLog(AppPaths paths) => _paths = paths;

    public void Write(Exception exception)
    {
        try
        {
            lock (_lock)
                File.AppendAllText(Path.Combine(_paths.Logs, $"errors-{DateTime.Now:yyyy-MM}.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {exception}{Environment.NewLine}{Environment.NewLine}");
        }
        // Logging is best effort; a full disk must not cause a second failure.
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
