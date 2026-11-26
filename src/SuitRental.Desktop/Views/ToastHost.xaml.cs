using SuitRental.Desktop.Services;
using System.Windows.Controls;

namespace SuitRental.Desktop.Views;

public partial class ToastHost : UserControl
{
    public ToastHost()
    {
        InitializeComponent();
        List.ItemsSource = ToastService.Current?.Items;
    }
}
