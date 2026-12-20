using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Responses;
using Serilog;

namespace DbxToGPhotos.Core.Services;

/// <summary>
/// Google Photos Library API over REST (Google no longer ships a .NET client for it).
/// Only "app created" data is visible to this app — this is a Google restriction since March 2025.
/// </summary>
public sealed class GooglePhotosService : IGooglePhotosService, IDisposable
{
    private const string Base = "https://photoslibrary.googleapis.com/v1/";
    private readonly UserCredential _credential;
    private readonly HttpClient _http;
    private readonly ILogger _log;

    public GooglePhotosService(UserCredential credential, ILogger log)
    {
        _credential = credential;
        _log = log;
        _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task<AccountInfo> GetAccountAsync(CancellationToken ct)
    {
        var json = await SendJsonAsync("Google account", () => new HttpRequestMessage(HttpMethod.Get,
            "https://openidconnect.googleapis.com/v1/userinfo"), ct);
        return new AccountInfo(json?["name"]?.GetValue<string>() ?? "", json?["email"]?.GetValue<string>() ?? "");
    }

    public async Task<string> UploadAsync(string localPath, string fileName, string mimeType, IProgress<long>? bytesProgress, CancellationToken ct)
    {
        return await Retry.RunAsync($"Upload {fileName}", async () =>
        {
            await using var fs = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
            using var req = new HttpRequestMessage(HttpMethod.Post, Base + "uploads")
            {
                Content = new ProgressStreamContent(fs, bytesProgress),
            };
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            req.Headers.Add("X-Goog-Upload-Content-Type", mimeType);
            req.Headers.Add("X-Goog-Upload-Protocol", "raw");
            req.Headers.Add("X-Goog-Upload-File-Name", Uri.EscapeDataString(fileName));

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromHours(4));
            using var resp = await SendAuthorizedAsync(req, cts.Token);
            var body = await resp.Content.ReadAsStringAsync(cts.Token);
            ThrowIfError(resp, body);
            if (string.IsNullOrWhiteSpace(body)) throw new TransientException("Empty upload token");
            return body.Trim();
        }, ct, _log);
    }

    public async Task<IReadOnlyList<GoogleAlbum>> ListAppAlbumsAsync(CancellationToken ct)
    {
        var albums = new List<GoogleAlbum>();
        string? pageToken = null;
        do
        {
            var url = Base + "albums?pageSize=50" + (pageToken is null ? "" : "&pageToken=" + Uri.EscapeDataString(pageToken));
            var json = await SendJsonAsync("List albums", () => new HttpRequestMessage(HttpMethod.Get, url), ct);
            if (json?["albums"] is JsonArray arr)
                albums.AddRange(arr.Select(a => ParseAlbum(a!)));
            pageToken = json?["nextPageToken"]?.GetValue<string>();
        } while (!string.IsNullOrEmpty(pageToken));
        return albums;
    }

    public async Task<GoogleAlbum> CreateAlbumAsync(string title, CancellationToken ct)
    {
        var payload = new JsonObject { ["album"] = new JsonObject { ["title"] = title } };
        var json = await SendJsonAsync($"Create album '{title}'", () => JsonPost(Base + "albums", payload), ct);
        return ParseAlbum(json!);
    }

    public async Task<IReadOnlyList<CreatedMediaItem>> BatchCreateAsync(string albumId, IReadOnlyList<NewMediaItem> items, CancellationToken ct)
    {
        if (items.Count is 0 or > 50) throw new ArgumentOutOfRangeException(nameof(items), "1-50 items per batch");

        var newItems = new JsonArray();
        foreach (var i in items)
        {
            var obj = new JsonObject
            {
                ["simpleMediaItem"] = new JsonObject { ["uploadToken"] = i.UploadToken, ["fileName"] = i.FileName },
            };
            if (!string.IsNullOrEmpty(i.Description)) obj["description"] = i.Description;
            newItems.Add(obj);
        }
        var payload = new JsonObject { ["albumId"] = albumId, ["newMediaItems"] = newItems };

        var json = await SendJsonAsync("Create media items", () => JsonPost(Base + "mediaItems:batchCreate", payload), ct);

        var byToken = new Dictionary<string, CreatedMediaItem>();
        if (json?["newMediaItemResults"] is JsonArray results)
        {
            foreach (var r in results)
            {
                var token = r?["uploadToken"]?.GetValue<string>() ?? "";
                var code = r?["status"]?["code"]?.GetValue<int>() ?? 0;
                var item = r?["mediaItem"];
                var error = code != 0 || item is null ? r?["status"]?["message"]?.GetValue<string>() ?? "Unknown error" : null;
                byToken[token] = new CreatedMediaItem(token, item?["id"]?.GetValue<string>(), item?["filename"]?.GetValue<string>(), error);
            }
        }
        return items.Select(i => byToken.TryGetValue(i.UploadToken, out var r)
            ? r
            : new CreatedMediaItem(i.UploadToken, null, null, "No result returned by Google")).ToList();
    }

    public async Task AddToAlbumAsync(string albumId, IReadOnlyList<string> mediaItemIds, CancellationToken ct)
    {
        foreach (var chunk in mediaItemIds.Chunk(50))
        {
            var payload = new JsonObject { ["mediaItemIds"] = new JsonArray(chunk.Select(id => (JsonNode)id!).ToArray()) };
            await SendJsonAsync("Add to album", () => JsonPost($"{Base}albums/{albumId}:batchAddMediaItems", payload), ct);
        }
    }

    public async Task<IReadOnlyList<VerifiedMediaItem>> VerifyAsync(IReadOnlyList<string> mediaItemIds, CancellationToken ct)
    {
        var list = new List<VerifiedMediaItem>();
        foreach (var chunk in mediaItemIds.Chunk(50))
        {
            var url = Base + "mediaItems:batchGet?" + string.Join("&", chunk.Select(id => "mediaItemIds=" + Uri.EscapeDataString(id)));
            var json = await SendJsonAsync("Verify media items", () => new HttpRequestMessage(HttpMethod.Get, url), ct);
            var results = json?["mediaItemResults"] as JsonArray ?? [];
            for (var i = 0; i < chunk.Length; i++)
            {
                var r = i < results.Count ? results[i] : null;
                var item = r?["mediaItem"];
                if (item is null)
                {
                    var statusCode = r?["status"]?["code"]?.GetValue<int>();
                    var statusMsg = r?["status"]?["message"]?.GetValue<string>();
                    var isPermissionDenied = statusCode == 7 ||
                        (statusMsg?.Contains("permission", StringComparison.OrdinalIgnoreCase) ?? false);
                    list.Add(new VerifiedMediaItem(
                        chunk[i],
                        isPermissionDenied ? VerifyState.PermissionDenied : VerifyState.Missing,
                        null,
                        statusMsg));
                    continue;
                }
                var videoStatus = item["mediaMetadata"]?["video"]?["status"]?.GetValue<string>();
                var state = videoStatus switch
                {
                    "PROCESSING" or "UNSPECIFIED" => VerifyState.Processing,
                    "FAILED" => VerifyState.Failed,
                    _ => VerifyState.Ready,
                };
                list.Add(new VerifiedMediaItem(item["id"]!.GetValue<string>(), state, item["filename"]?.GetValue<string>(), videoStatus));
            }
        }
        return list;
    }

    // ---- HTTP plumbing ----------------------------------------------------------------

    private static HttpRequestMessage JsonPost(string url, JsonNode payload) => new(HttpMethod.Post, url)
    {
        Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
    };

    private static GoogleAlbum ParseAlbum(JsonNode a) => new(
        a["id"]!.GetValue<string>(),
        a["title"]?.GetValue<string>() ?? "",
        long.TryParse(a["mediaItemsCount"]?.ToString(), out var n) ? n : 0);

    private Task<JsonNode?> SendJsonAsync(string operation, Func<HttpRequestMessage> makeRequest, CancellationToken ct) =>
        Retry.RunAsync(operation, async () =>
        {
            using var req = makeRequest();
            using var resp = await SendAuthorizedAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            ThrowIfError(resp, body);
            return string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body);
        }, ct, _log);

    private async Task<HttpResponseMessage> SendAuthorizedAsync(HttpRequestMessage req, CancellationToken ct)
    {
        string token;
        try
        {
            token = await _credential.GetAccessTokenForRequestAsync(cancellationToken: ct);
        }
        catch (TokenResponseException ex) when (ex.Error?.Error is "invalid_grant" or "unauthorized_client")
        {
            throw new AuthExpiredException("Google Photos", ex);
        }
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Token revoked/expired early: force a refresh and let Retry re-issue the request.
            try { await _credential.RefreshTokenAsync(ct); }
            catch (TokenResponseException ex) { throw new AuthExpiredException("Google Photos", ex); }
            resp.Dispose();
            throw new TransientException("Access token refreshed");
        }
        return resp;
    }

    private static void ThrowIfError(HttpResponseMessage resp, string body)
    {
        if (resp.IsSuccessStatusCode) return;

        string message = body;
        try
        {
            var err = JsonNode.Parse(body)?["error"];
            message = err?["message"]?.GetValue<string>() ?? body;
        }
        catch (JsonException) { /* not JSON */ }

        if (resp.StatusCode == HttpStatusCode.TooManyRequests)
        {
            if (message.Contains("per day", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("daily", StringComparison.OrdinalIgnoreCase))
                throw new QuotaExceededException($"Google Photos daily quota reached: {message}");
            throw new TransientException($"Rate limited: {message}", resp.Headers.RetryAfter?.Delta, isRateLimit: true);
        }
        if (Retry.IsTransientStatus(resp.StatusCode))
            throw new TransientException($"HTTP {(int)resp.StatusCode}: {message}", resp.Headers.RetryAfter?.Delta);

        throw new HttpRequestFailedException((int)resp.StatusCode, message);
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>Non-retryable HTTP failure from Google.</summary>
public sealed class HttpRequestFailedException(int status, string message) : Exception($"HTTP {status}: {message}")
{
    public int Status { get; } = status;
}

/// <summary>Streams file content while reporting bytes sent.</summary>
internal sealed class ProgressStreamContent(Stream stream, IProgress<long>? progress) : HttpContent
{
    protected override async Task SerializeToStreamAsync(Stream target, TransportContext? context)
    {
        var buffer = new byte[1 << 16];
        long sent = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read));
            sent += read;
            progress?.Report(sent);
        }
    }

    protected override bool TryComputeLength(out long length)
    {
        length = stream.Length;
        return true;
    }
}
