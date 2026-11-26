using System.Windows.Controls;

namespace SuitRental.Desktop.Views;

public partial class CustomerEditorView : UserControl
{
    public CustomerEditorView()
    {
        InitializeComponent();
        Loaded += (_, _) => First.Focus();
    }
}
