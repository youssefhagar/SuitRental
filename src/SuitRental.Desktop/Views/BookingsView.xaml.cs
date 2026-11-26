using System.Windows;
using System.Windows.Input;
using SuitRental.Desktop.ViewModels;
using System.Windows.Controls;

namespace SuitRental.Desktop.Views;

public partial class BookingsView : UserControl
{
    public BookingsView() => InitializeComponent();

    // Double-click is a view gesture; it runs the same command as the button.
    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGridRow { Item: BookingRow item } && DataContext is BookingsViewModel vm)
            vm.OpenCommand.Execute(item);
    }
}
