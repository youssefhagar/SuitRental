namespace SuitRental.Infrastructure;

/// <summary>Everything the shop owns lives under one folder, outside the installation folder.</summary>
public sealed class AppPaths
{
    public AppPaths(string? root = null)
    {
        Root = root
            ?? Environment.GetEnvironmentVariable("SUITRENTAL_DATA")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SuitRental");
        Directory.CreateDirectory(Images);
        Directory.CreateDirectory(Backups);
        Directory.CreateDirectory(Logs);
    }

    public string Root { get; }
    public string Database => Path.Combine(Root, "suitrental.db");
    public string Images => Path.Combine(Root, "Images");
    public string Backups => Path.Combine(Root, "Backups");
    public string Logs => Path.Combine(Root, "Logs");
}
