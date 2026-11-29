using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace SuitRental.Desktop.Controls;

/// <summary>Small on-load decoded image; frozen bitmaps release their source file immediately.</summary>
public sealed class OutfitThumbnail : Image
{
    public static readonly DependencyProperty PathProperty=DependencyProperty.Register(nameof(Path),typeof(string),typeof(OutfitThumbnail),new PropertyMetadata(null,Changed));
    public string? Path { get=> (string?)GetValue(PathProperty); set=>SetValue(PathProperty,value); }
    public OutfitThumbnail(){Width=58;Height=58;Stretch=System.Windows.Media.Stretch.UniformToFill;}
    private static void Changed(DependencyObject d,DependencyPropertyChangedEventArgs e)
    {
        var image=(OutfitThumbnail)d; image.Source=null;
        try { if(e.NewValue is string path && File.Exists(path)){var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.DecodePixelWidth=120;b.UriSource=new Uri(path,UriKind.Absolute);b.EndInit();b.Freeze();image.Source=b;} }
        catch(IOException){image.Source=null;} catch(UnauthorizedAccessException){image.Source=null;} catch(NotSupportedException){image.Source=null;} catch(InvalidOperationException){image.Source=null;}
    }
}
