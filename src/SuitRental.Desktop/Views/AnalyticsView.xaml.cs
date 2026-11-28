using System.Windows.Controls;

namespace SuitRental.Desktop.Views;

public partial class AnalyticsView : UserControl
{
    private bool? _stacked;
    public AnalyticsView() => InitializeComponent();

    private void OnPageSizeChanged(object sender, System.Windows.SizeChangedEventArgs e)
    {
        if (Cards is null || Cards.ActualWidth <= 0) return;
        bool stack = Cards.ActualWidth < 1000;
        if (_stacked == stack) return;
        _stacked = stack;
        Cards.ColumnDefinitions.Clear();
        if (stack)
        {
            Cards.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
            Cards.RowDefinitions.Clear();
            foreach (var h in new[] { 460d, 16d, 380d, 16d, 460d, 16d, 380d })
                Cards.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new System.Windows.GridLength(h) });
            CollectionCard.SetValue(System.Windows.Controls.Grid.RowProperty, 0); CollectionCard.SetValue(System.Windows.Controls.Grid.ColumnProperty, 0);
            StatusCard.SetValue(System.Windows.Controls.Grid.RowProperty, 2); StatusCard.SetValue(System.Windows.Controls.Grid.ColumnProperty, 0);
            SuitCard.SetValue(System.Windows.Controls.Grid.RowProperty, 4); SuitCard.SetValue(System.Windows.Controls.Grid.ColumnProperty, 0);
            CategoryCard.SetValue(System.Windows.Controls.Grid.RowProperty, 6); CategoryCard.SetValue(System.Windows.Controls.Grid.ColumnProperty, 0);
        }
        else
        {
            Cards.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(2, System.Windows.GridUnitType.Star) });
            Cards.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(16) });
            Cards.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
            Cards.RowDefinitions.Clear();
            Cards.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new System.Windows.GridLength(460) });
            Cards.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new System.Windows.GridLength(16) });
            Cards.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new System.Windows.GridLength(380) });
            CollectionCard.SetValue(System.Windows.Controls.Grid.RowProperty, 0); CollectionCard.SetValue(System.Windows.Controls.Grid.ColumnProperty, 0);
            StatusCard.SetValue(System.Windows.Controls.Grid.RowProperty, 0); StatusCard.SetValue(System.Windows.Controls.Grid.ColumnProperty, 2);
            SuitCard.SetValue(System.Windows.Controls.Grid.RowProperty, 2); SuitCard.SetValue(System.Windows.Controls.Grid.ColumnProperty, 0);
            CategoryCard.SetValue(System.Windows.Controls.Grid.RowProperty, 2); CategoryCard.SetValue(System.Windows.Controls.Grid.ColumnProperty, 2);
        }
    }
}
