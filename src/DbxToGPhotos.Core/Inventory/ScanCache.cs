using System.Text.Json;
using DbxToGPhotos.Core.Models;
using DbxToGPhotos.Core.Settings;

namespace DbxToGPhotos.Core.Inventory;

/// <summary>Persists Dropbox scan results to disk so the app does not need to rescan on every restart.</summary>
public sealed class ScanCache
{
    public DateTime ScannedAtUtc { get; init; } = DateTime.UtcNow;
    public int TotalFilesScanned { get; init; }
    public List<DropboxFile> MediaFiles { get; init; } = [];
    public List<string> SelectedFolderPaths { get; set; } = [];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public InventoryResult ToInventory()
    {
        var inv = InventoryResult.Build(MediaFiles);
        return new InventoryResult
        {
            Root = inv.Root,
            TotalFilesScanned = Math.Max(TotalFilesScanned, inv.TotalFilesScanned),
        };
    }

    public static ScanCache FromScan(IEnumerable<DropboxFile> allFiles, int totalFilesScanned, IEnumerable<string>? selectedFolderPaths = null) => new()
    {
        ScannedAtUtc = DateTime.UtcNow,
        TotalFilesScanned = totalFilesScanned,
        MediaFiles = allFiles.Where(f => f.Kind != MediaKind.NotMedia).ToList(),
        SelectedFolderPaths = selectedFolderPaths?.ToList() ?? [],
    };

    public static ScanCache? Load(string? path = null)
    {
        var file = path ?? AppPaths.ScanCacheFile;
        try
        {
            if (!File.Exists(file)) return null;
            return JsonSerializer.Deserialize<ScanCache>(File.ReadAllText(file), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void Save(string? path = null)
    {
        var file = path ?? AppPaths.ScanCacheFile;
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(temp, file, overwrite: true);
    }

    public static void Clear(string? path = null)
    {
        var file = path ?? AppPaths.ScanCacheFile;
        try
        {
            if (File.Exists(file)) File.Delete(file);
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }
}
