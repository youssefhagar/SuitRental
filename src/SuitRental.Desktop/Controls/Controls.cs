using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SuitRental.Application;
using SuitRental.Desktop.ViewModels;

namespace SuitRental.Desktop.Controls;

/// <summary>A Lucide icon drawn with the current text colour.</summary>
public sealed class Icon : Control
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(Icon));
    public static readonly DependencyProperty KeyProperty =
        DependencyProperty.Register(nameof(Key), typeof(string), typeof(Icon), new PropertyMetadata(null, (d, e) =>
        {
            if (e.NewValue is string key) ((Icon)d).SetResourceReference(DataProperty, key);
        }));

    public Geometry? Data { get => (Geometry?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
    /// <summary>Resource name, for icons chosen by data.</summary>
    public string? Key { get => (string?)GetValue(KeyProperty); set => SetValue(KeyProperty, value); }
}

/// <summary>A small status label whose colour follows its meaning.</summary>
public sealed class StatusChip : Control
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(StatusChip));
    public static readonly DependencyProperty ToneProperty =
        DependencyProperty.Register(nameof(Tone), typeof(Tone), typeof(StatusChip));

    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public Tone Tone { get => (Tone)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }
}

/// <summary>A product picture, with a suit placeholder when there is none or it cannot be read.</summary>
public sealed class ProductImage : Control
{
    public static readonly DependencyProperty PathProperty =
        DependencyProperty.Register(nameof(Path), typeof(string), typeof(ProductImage), new PropertyMetadata(null, (d, _) => ((ProductImage)d).Load()));
    public static readonly DependencyProperty DecodeWidthProperty =
        DependencyProperty.Register(nameof(DecodeWidth), typeof(int), typeof(ProductImage), new PropertyMetadata(120, (d, _) => ((ProductImage)d).Load()));
    private static readonly DependencyPropertyKey SourceKey =
        DependencyProperty.RegisterReadOnly(nameof(Source), typeof(ImageSource), typeof(ProductImage), new PropertyMetadata(null));
    public static readonly DependencyProperty SourceProperty = SourceKey.DependencyProperty;

    public string? Path { get => (string?)GetValue(PathProperty); set => SetValue(PathProperty, value); }
    public int DecodeWidth { get => (int)GetValue(DecodeWidthProperty); set => SetValue(DecodeWidthProperty, value); }
    public ImageSource? Source => (ImageSource?)GetValue(SourceProperty);

    private void Load() => SetValue(SourceKey, ImageLoader.Decode(Path, DecodeWidth));
}

public static class ImageLoader
{
    private static readonly Dictionary<(string, int), BitmapSource> Cache = new();

    /// <summary>Reads the whole file at once so it is never left locked. Returns null if unreadable.
    /// Stored images get a new name whenever they change, so caching by path is safe.</summary>
    public static BitmapSource? Decode(string? path, int width)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (Cache.TryGetValue((path, width), out var cached)) return cached;
        try
        {
            if (!File.Exists(path)) return null;
            var image = new BitmapImage();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = width;
                image.StreamSource = stream;
                image.EndInit();
            }
            image.Freeze();
            if (Cache.Count > 600) Cache.Clear();
            return Cache[(path, width)] = image;
        }
        // Damaged files and missing codecs surface as various exception types.
        catch (Exception) { return null; }
    }
}

public static class Ux
{
    /// <summary>Placeholder text shown inside an empty text box.</summary>
    public static readonly DependencyProperty HintProperty =
        DependencyProperty.RegisterAttached("Hint", typeof(string), typeof(Ux), new PropertyMetadata(""));
    public static string GetHint(DependencyObject o) => (string)o.GetValue(HintProperty);
    public static void SetHint(DependencyObject o, string value) => o.SetValue(HintProperty, value);

    public static readonly DependencyProperty ClickSoundProperty =
        DependencyProperty.RegisterAttached("ClickSound", typeof(bool), typeof(Ux), new PropertyMetadata(false));
    public static bool GetClickSound(DependencyObject o) => (bool)o.GetValue(ClickSoundProperty);
    public static void SetClickSound(DependencyObject o, bool value) => o.SetValue(ClickSoundProperty, value);

    /// <summary>Builds the columns of a report grid from the report table.</summary>
    public static readonly DependencyProperty ReportProperty =
        DependencyProperty.RegisterAttached("Report", typeof(ReportTable), typeof(Ux), new PropertyMetadata(null, OnReportChanged));
    public static ReportTable? GetReport(DependencyObject o) => (ReportTable?)o.GetValue(ReportProperty);
    public static void SetReport(DependencyObject o, ReportTable? value) => o.SetValue(ReportProperty, value);

    private static void OnReportChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid) return;
        grid.ItemsSource = null;
        grid.Columns.Clear();
        if (e.NewValue is not ReportTable table) return;
        for (int i = 0; i < table.Headers.Count; i++)
        {
            var numeric = table.Rows.Count > 0 && table.Rows.All(r => r[i].Number is not null);
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = table.Headers[i],
                Binding = new Binding($"[{i}].Text"),
                SortMemberPath = numeric ? $"[{i}].Number" : $"[{i}].Text",
                Width = new DataGridLength(1, DataGridLengthUnitType.Auto),
                MinWidth = 90,
                MaxWidth = 320,
                ElementStyle = (Style)grid.FindResource("CellText")
            });
        }
        grid.ItemsSource = table.Rows;
    }
}

/// <summary>Visible when the value is true, non-empty or non-null. Parameter "not" reverses it.</summary>
public sealed class ShowConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var on = value switch { null => false, bool b => b, string s => s.Length > 0, int n => n != 0, _ => true };
        if (parameter as string == "not") on = !on;
        return on ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
