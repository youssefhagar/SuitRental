using System.Windows;
using System.Windows.Input;
using SuitRental.Desktop.ViewModels;
using System.Windows.Controls;

namespace SuitRental.Desktop.Views;

public partial class InventoryView : UserControl
{
    public InventoryView() => InitializeComponent();

    // Double-click is a view gesture; it runs the same command as the button.
    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGridRow { Item: ProductListRow item } && DataContext is InventoryViewModel vm)
            vm.EditCommand.Execute(null);
    }
}
