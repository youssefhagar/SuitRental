using System.Windows;

namespace SuitRental.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // On small screens start maximised instead of running off the edges.
        var area = SystemParameters.WorkArea;
        if (area.Width < Width || area.Height < Height) WindowState = WindowState.Maximized;
    }
}
