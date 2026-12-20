using DbxToGPhotos.Core.Models;

namespace DbxToGPhotos.Core.Services;

/// <summary>Thrown when Google's daily API quota is exhausted. The migration pauses and can be resumed later.</summary>
public sealed class QuotaExceededException(string message) : Exception(message);

/// <summary>Thrown when a stored sign-in is no longer valid and the user must sign in again.</summary>
public sealed class AuthExpiredException(string service, Exception? inner = null)
    : Exception($"{service} sign-in has expired. Please reconnect and resume.", inner)
{
    public string Service { get; } = service;
}

public sealed record AccountInfo(string DisplayName, string Email);

public sealed record ScanProgress(int FilesFound, int MediaFilesFound, int FoldersFound, ulong MediaBytes);

public interface IDropboxService
{
    Task<AccountInfo> GetAccountAsync(CancellationToken ct);

    /// <summary>Recursively lists every file under <paramref name="rootPath"/> ("" = whole Dropbox).</summary>
    Task<IReadOnlyList<DropboxFile>> ListFilesAsync(string rootPath, IProgress<ScanProgress>? progress, CancellationToken ct);

    /// <summary>Downloads a file to <paramref name="localPath"/>; returns the revision that was downloaded.</summary>
    Task<string> DownloadAsync(string path, string localPath, IProgress<long>? bytesProgress, CancellationToken ct);

    /// <summary>
    /// Deletes the file only if it is still at revision <paramref name="expectedRev"/>.
    /// Returns false (and does not delete) if the file changed or is gone.
    /// </summary>
    Task<bool> DeleteIfUnchangedAsync(string path, string expectedRev, CancellationToken ct);

    /// <summary>Gets small JPEG thumbnails for up to 25 paths. Missing entries are omitted.</summary>
    Task<IReadOnlyDictionary<string, byte[]>> GetThumbnailsAsync(IReadOnlyList<string> paths, CancellationToken ct);
}

public sealed record NewMediaItem(string UploadToken, string FileName, string? Description = null);

public sealed record CreatedMediaItem(string UploadToken, string? MediaItemId, string? FileName, string? Error);

public enum VerifyState { Ready, Processing, Failed, Missing, PermissionDenied }

public sealed record VerifiedMediaItem(string MediaItemId, VerifyState State, string? FileName, string? Detail);

public sealed record GoogleAlbum(string Id, string Title, long ItemCount);

public interface IGooglePhotosService
{
    Task<AccountInfo> GetAccountAsync(CancellationToken ct);

    /// <summary>Uploads raw bytes; returns an upload token valid for one day.</summary>
    Task<string> UploadAsync(string localPath, string fileName, string mimeType, IProgress<long>? bytesProgress, CancellationToken ct);

    /// <summary>Albums created by this app (Google no longer exposes other albums to third-party apps).</summary>
    Task<IReadOnlyList<GoogleAlbum>> ListAppAlbumsAsync(CancellationToken ct);

    Task<GoogleAlbum> CreateAlbumAsync(string title, CancellationToken ct);

    /// <summary>Creates up to 50 media items in an album. Results are in request order.</summary>
    Task<IReadOnlyList<CreatedMediaItem>> BatchCreateAsync(string albumId, IReadOnlyList<NewMediaItem> items, CancellationToken ct);

    /// <summary>Adds existing (app-created) items to another album, up to 50 at a time.</summary>
    Task AddToAlbumAsync(string albumId, IReadOnlyList<string> mediaItemIds, CancellationToken ct);

    /// <summary>Reads items back from Google to confirm they exist (up to 50 ids).</summary>
    Task<IReadOnlyList<VerifiedMediaItem>> VerifyAsync(IReadOnlyList<string> mediaItemIds, CancellationToken ct);
}
