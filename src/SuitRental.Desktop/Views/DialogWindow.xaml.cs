using System.ComponentModel;
using System.Windows;
using SuitRental.Desktop.ViewModels;

namespace SuitRental.Desktop.Views;

public partial class DialogWindow : Window
{
    private readonly DialogViewModel _dialog;
    private bool _closing;

    public DialogWindow(DialogViewModel dialog)
    {
        InitializeComponent();
        _dialog = dialog;
        DataContext = dialog;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(dialog.Width, area.Width - 20);
        MaxHeight = area.Height - 20;
        if (dialog.CanResize)
        {
            ResizeMode = ResizeMode.CanResize;
            SizeToContent = SizeToContent.Manual;
            MinWidth = Math.Min(1000, Width);
            MinHeight = Math.Min(620, MaxHeight);
            Height = Math.Min(dialog.PreferredHeight, MaxHeight);
        }
        dialog.CloseRequested += OnCloseRequested;
        Closed += (_, _) => dialog.CloseRequested -= OnCloseRequested;
    }

    private void OnCloseRequested(bool result)
    {
        if (_closing) return;
        _closing = true;
        DialogResult = result;
    }

    /// <summary>The window stays open while a save is still running.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_dialog.IsBusy && !_closing) e.Cancel = true;
        base.OnClosing(e);
    }
}
