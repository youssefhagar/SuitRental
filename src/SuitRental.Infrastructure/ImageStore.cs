using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Infrastructure;

public sealed class ImageStore : IImageStore
{
    private const long MaxBytes = 15 * 1024 * 1024;
    private readonly AppPaths _paths;

    public ImageStore(AppPaths paths) => _paths = paths;

    public string Import(string sourcePath)
    {
        var file = new FileInfo(sourcePath);
        if (!file.Exists) throw new RuleException("ملف الصورة غير موجود.");
        if (file.Length > MaxBytes) throw new RuleException("حجم الصورة أكبر من 15 ميجابايت.");

        // The content decides the type, not the file name.
        var extension = DetectExtension(sourcePath)
            ?? throw new RuleException("الملف ليس صورة صالحة. الأنواع المقبولة: JPG وPNG وWebP.");
        var name = $"{Guid.NewGuid():N}{extension}";
        File.Copy(sourcePath, Path.Combine(_paths.Images, name));
        return name;
    }

    public void Delete(string? fileName)
    {
        var path = Resolve(fileName);
        if (path is null) return;
        // A file that is still open is left behind; it is harmless.
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public string? Resolve(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        // Only bare file names are accepted, so a stored value can never point outside the folder.
        if (fileName != Path.GetFileName(fileName)) return null;
        var path = Path.Combine(_paths.Images, fileName);
        return File.Exists(path) ? path : null;
    }

    public static string? DetectExtension(string path)
    {
        Span<byte> h = stackalloc byte[12];
        using var stream = File.OpenRead(path);
        if (stream.ReadAtLeast(h, 12, throwOnEndOfStream: false) < 12) return null;
        if (h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) return ".jpg";
        if (h[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return ".png";
        if (h[..4].SequenceEqual("RIFF"u8) && h[8..12].SequenceEqual("WEBP"u8)) return ".webp";
        return null;
    }
}
