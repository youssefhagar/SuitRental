using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using SuitRental.Desktop.ViewModels;

namespace SuitRental.Desktop.Views;

public partial class OutfitComponentPickerWindow : Window
{
    private readonly OutfitComponentPickerViewModel _picker;
    private bool _closing;

    public OutfitComponentPickerWindow(OutfitComponentPickerViewModel picker)
    {
        InitializeComponent();
        _picker = picker;
        DataContext = picker;

        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(1180, workArea.Width * 0.94);
        Height = Math.Min(840, workArea.Height * 0.92);
        MinWidth = Math.Min(760, Width);
        MinHeight = Math.Min(560, Height);
        MaxWidth = workArea.Width;
        MaxHeight = workArea.Height;

        picker.CloseRequested += OnCloseRequested;
        Closed += (_, _) => picker.CloseRequested -= OnCloseRequested;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
    }

    private void OnCloseRequested(bool result)
    {
        if (_closing) return;
        _closing = true;
        DialogResult = result;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_picker.IsBusy && !_closing) e.Cancel = true;
        base.OnClosing(e);
    }
}
