using System.Windows;
using System.Collections.Specialized;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SuitRental.Desktop.Services;

namespace SuitRental.Desktop.Views;

public partial class MainWindow : Window
{
    private ToastService? _toasts;
    private NotifyCollectionChangedEventHandler? _toastItemsChanged;
    private bool _watchingClicks;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += OnClosed;
        // On small screens start maximised instead of running off the edges.
        var area = SystemParameters.WorkArea;
        if (area.Width < Width || area.Height < Height) WindowState = WindowState.Maximized;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _toasts = ToastService.Current;
        if (_toasts is null) return;
        _toastItemsChanged = (_, _) => UpdateToastClickSubscription();
        _toasts.Items.CollectionChanged += _toastItemsChanged;
        UpdateToastClickSubscription();
    }

    private void UpdateToastClickSubscription()
    {
        var shouldWatch = _toasts?.Items.Count > 0;
        if (shouldWatch == _watchingClicks) return;
        _watchingClicks = shouldWatch;
        if (_watchingClicks) PreviewMouseDown += OnPreviewMouseDown;
        else PreviewMouseDown -= OnPreviewMouseDown;
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideToast(e.OriginalSource as DependencyObject)) return;
        if (_toasts?.Items.LastOrDefault() is not { } clickedWhileVisible) return;
        // Do not mark the routed event handled: the clicked control still receives focus and runs.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_toasts?.Items.Contains(clickedWhileVisible) == true) _toasts.Dismiss(clickedWhileVisible);
        }));
    }

    private static bool IsInsideToast(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement element && Equals(element.Tag, "ToastCard")) return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : System.Windows.LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        PreviewMouseDown -= OnPreviewMouseDown;
        if (_toasts is not null && _toastItemsChanged is not null)
            _toasts.Items.CollectionChanged -= _toastItemsChanged;
    }
}
