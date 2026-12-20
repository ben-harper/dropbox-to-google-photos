using Dropbox.Api;
using Dropbox.Api.Files;
using DbxToGPhotos.Core.Models;
using Serilog;

namespace DbxToGPhotos.Core.Services;

/// <summary>Dropbox API wrapper. The SDK refreshes short-lived access tokens automatically from the refresh token.</summary>
public sealed class DropboxService : IDropboxService, IDisposable
{
    private readonly DropboxClient _client;
    private readonly ILogger _log;

    public DropboxService(string refreshToken, string appKey, ILogger log)
    {
        _log = log;
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        var config = new DropboxClientConfig("DbxToGPhotos") { HttpClient = http, MaxRetriesOnError = 3 };
        _client = new DropboxClient(refreshToken, appKey, config);
    }

    public async Task<AccountInfo> GetAccountAsync(CancellationToken ct)
    {
        try
        {
            var acct = await Retry.RunAsync("Dropbox account", () => _client.Users.GetCurrentAccountAsync(), ct, _log);
            return new AccountInfo(acct.Name.DisplayName, acct.Email);
        }
        catch (AuthException ex)
        {
            throw new AuthExpiredException("Dropbox", ex);
        }
    }

    public async Task<IReadOnlyList<DropboxFile>> ListFilesAsync(string rootPath, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var files = new List<DropboxFile>();
        var folders = 0;
        var media = 0;
        ulong mediaBytes = 0;

        var path = rootPath is "/" ? "" : rootPath;
        var result = await Retry.RunAsync("Dropbox list folder",
            () => _client.Files.ListFolderAsync(path, recursive: true, includeNonDownloadableFiles: false, limit: 2000), ct, _log);

        while (true)
        {
            foreach (var entry in result.Entries)
            {
                if (entry.IsFolder) { folders++; continue; }
                if (!entry.IsFile) continue;

                var f = entry.AsFile;
                var file = new DropboxFile
                {
                    PathDisplay = f.PathDisplay,
                    PathLower = f.PathLower,
                    Name = f.Name,
                    Size = f.Size,
                    ContentHash = f.ContentHash,
                    Rev = f.Rev,
                    ClientModified = DateTime.SpecifyKind(f.ClientModified, DateTimeKind.Utc).ToLocalTime(),
                    ServerModified = DateTime.SpecifyKind(f.ServerModified, DateTimeKind.Utc).ToLocalTime(),
                    IsShared = f.SharingInfo is not null,
                };
                files.Add(file);
                if (file.Kind is MediaKind.Photo or MediaKind.Video)
                {
                    media++;
                    mediaBytes += file.Size;
                }
            }

            progress?.Report(new ScanProgress(files.Count, media, folders, mediaBytes));
            if (!result.HasMore) break;
            ct.ThrowIfCancellationRequested();
            var cursor = result.Cursor;
            result = await Retry.RunAsync("Dropbox list folder (continue)", () => _client.Files.ListFolderContinueAsync(cursor), ct, _log);
        }
        return files;
    }

    public async Task<string> DownloadAsync(string path, string localPath, IProgress<long>? bytesProgress, CancellationToken ct)
    {
        return await Retry.RunAsync($"Download {path}", async () =>
        {
            using var response = await _client.Files.DownloadAsync(path);
            await using var src = await response.GetContentAsStreamAsync();
            await using var dst = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            var buffer = new byte[1 << 16];
            long total = 0;
            int read;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                total += read;
                bytesProgress?.Report(total);
            }
            if ((ulong)total != response.Response.Size)
                throw new TransientException($"Incomplete download ({total} of {response.Response.Size} bytes)");
            return response.Response.Rev;
        }, ct, _log);
    }

    public async Task<bool> DeleteIfUnchangedAsync(string path, string expectedRev, CancellationToken ct)
    {
        try
        {
            // parent_rev makes Dropbox refuse the delete if the file has been modified since we downloaded it.
            await Retry.RunAsync($"Delete {path}", () => _client.Files.DeleteV2Async(path, expectedRev), ct, _log);
            return true;
        }
        catch (ApiException<DeleteError> ex)
        {
            _log.Warning("Not deleting {Path}: {Error}", path, ex.ErrorResponse.ToString());
            return false;
        }
    }

    public async Task<IReadOnlyDictionary<string, byte[]>> GetThumbnailsAsync(IReadOnlyList<string> paths, CancellationToken ct)
    {
        var map = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (paths.Count == 0) return map;

        var args = paths.Take(25)
            .Select(p => new ThumbnailArg(p, ThumbnailFormat.Jpeg.Instance, ThumbnailSize.W128h128.Instance, ThumbnailMode.FitoneBestfit.Instance))
            .ToList();
        var result = await Retry.RunAsync("Dropbox thumbnails", () => _client.Files.GetThumbnailBatchAsync(args), ct, _log);
        foreach (var entry in result.Entries)
        {
            if (entry.IsSuccess)
            {
                var s = entry.AsSuccess.Value;
                map[s.Metadata.PathLower] = Convert.FromBase64String(s.Thumbnail);
            }
        }
        return map;
    }

    public void Dispose() => _client.Dispose();
}
