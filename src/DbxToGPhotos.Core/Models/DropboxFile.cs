namespace DbxToGPhotos.Core.Models;

/// <summary>Kind of media as far as Google Photos is concerned.</summary>
public enum MediaKind
{
    /// <summary>Not a photo or video; ignored entirely.</summary>
    NotMedia,
    Photo,
    Video,
    /// <summary>Image-like file Google Photos will not accept (PSD, SVG...). Reported, never uploaded.</summary>
    Unsupported,
}

/// <summary>A file discovered in Dropbox.</summary>
public sealed record DropboxFile
{
    public required string PathDisplay { get; init; }
    public required string PathLower { get; init; }
    public required string Name { get; init; }
    public required ulong Size { get; init; }
    public string? ContentHash { get; init; }
    public required string Rev { get; init; }
    public DateTime ClientModified { get; init; }
    public DateTime ServerModified { get; init; }
    /// <summary>True when the file lives in a shared folder (deleting it affects other members).</summary>
    public bool IsShared { get; init; }

    public MediaKind Kind => MediaTypes.Classify(Name);
    public string Extension => MediaTypes.NormalizedExtension(Name);
    /// <summary>Stable key used in StateStore to identify previously migrated files.</summary>
    public string MigrationKey => ContentHash ?? "path:" + PathLower;

    /// <summary>Display path of the folder containing the file ("" for the root).</summary>
    public string FolderPath
    {
        get
        {
            var idx = PathDisplay.LastIndexOf('/');
            return idx <= 0 ? "" : PathDisplay[..idx];
        }
    }
}
