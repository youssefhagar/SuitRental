using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SuitRental.Desktop.Views;

/// <summary>The booking review, and the confirmation of the booking once it is saved, shown as a modal.</summary>
public partial class BookingReviewPageView : UserControl
{
    private IInputElement? _focusBeforeDialog;

    public BookingReviewPageView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        CopyButton.IsVisibleChanged += OnConfirmationShown;
    }

    // The dimmer stops the mouse, but the page underneath would still take the keyboard. So focus moves into
    // the dialog while it is open and goes back to where it was once the dialog closes.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _focusBeforeDialog = Keyboard.FocusedElement;
        MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_focusBeforeDialog is not FrameworkElement previous) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (previous.IsLoaded) previous.Focus();
        }));
    }

    // Saving replaces the buttons, so whatever had focus is gone: focus follows the new primary button.
    private void OnConfirmationShown(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => CopyButton.Focus()));
    }
}
