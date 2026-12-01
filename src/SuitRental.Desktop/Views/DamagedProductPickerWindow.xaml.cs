using System.Windows;
using System.Windows.Input;
using SuitRental.Desktop.ViewModels;

namespace SuitRental.Desktop.Views;

public partial class DamagedProductPickerWindow : Window
{
    private readonly DamagedProductPickerViewModel _picker;
    private bool _closing;
    public DamagedProductPickerWindow(DamagedProductPickerViewModel picker)
    {
        InitializeComponent();
        _picker = picker;
        DataContext = picker;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(900, area.Width * .88);
        Height = Math.Min(740, area.Height * .88);
        MinWidth = Math.Min(680, Width); MinHeight = Math.Min(540, Height);
        MaxWidth = area.Width; MaxHeight = area.Height;
        picker.CloseRequested += OnCloseRequested;
        Closed += (_, _) => picker.CloseRequested -= OnCloseRequested;
    }
    private void OnLoaded(object sender, RoutedEventArgs e) { SearchBox.Focus(); Keyboard.Focus(SearchBox); }
    private void OnCloseRequested(bool result)
    {
        if (_closing || !IsVisible) return;
        _closing = true;
        DialogResult = result;
    }
}
