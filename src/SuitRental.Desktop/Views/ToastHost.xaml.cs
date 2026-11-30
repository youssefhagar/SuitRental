using SuitRental.Desktop.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace SuitRental.Desktop.Views;

public partial class ToastHost : UserControl
{
    public ToastHost()
    {
        InitializeComponent();
        List.ItemsSource = ToastService.Current?.Items;
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnToastActionClicked), true);
    }

    private void OnToastActionClicked(object sender, RoutedEventArgs e)
    {
        if (ToastService.Current is not { } service) return;
        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source is not null)
        {
            if (source is FrameworkElement element && element.DataContext is Toast toast)
            {
                service.Dismiss(toast);
                return;
            }
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
    }
}
