using System.Windows;
using System.Windows.Controls;
using SuitRental.Desktop.ViewModels;

namespace SuitRental.Desktop.Controls;

public partial class PaginationControl : UserControl
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(PaginationViewModel), typeof(PaginationControl),
        new PropertyMetadata(null, (control, args) => ((PaginationControl)control).DataContext = args.NewValue));

    public PaginationViewModel? State { get => (PaginationViewModel?)GetValue(StateProperty); set => SetValue(StateProperty, value); }

    public PaginationControl() => InitializeComponent();
}
