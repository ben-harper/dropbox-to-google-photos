using System.Collections.Concurrent;
using System.Diagnostics;
using DbxToGPhotos.Core.Metadata;
using DbxToGPhotos.Core.Models;
using DbxToGPhotos.Core.Naming;
using DbxToGPhotos.Core.Services;
using DbxToGPhotos.Core.State;
using Serilog;

namespace DbxToGPhotos.Core.Migration;

/// <summary>
/// Migrates folders one at a time. For each chunk of files:
/// download → read date → upload bytes → create items in album → read back from Google → record → (Move) delete original.
/// An original is only ever deleted after its own Google item has been verified, and only if it is unchanged in Dropbox.
/// </summary>
public sealed class MigrationEngine
{
    public const int AlbumItemLimit = 20_000;
    internal int ChunkSize { get; set; } = 20;
    internal TimeSpan VideoProcessingWait { get; set; } = TimeSpan.FromMinutes(2);
    internal TimeSpan VideoPollInterval { get; set; } = TimeSpan.FromSeconds(10);
    internal TimeSpan MissingPollInterval { get; set; } = TimeSpan.FromSeconds(2);
    internal int MaxMissingPolls { get; set; } = 1;

    private readonly IDropboxService _dropbox;
    private readonly IGooglePhotosService _photos;
    private readonly StateStore _store;
    private readonly IMediaDateReader _dateReader;
    private readonly IMediaDateWriter _dateWriter;
    private readonly ILogger _log;
    private readonly string _tempDir;

    private CancellationTokenSource _stopCts = new();
    private Dictionary<string, GoogleAlbum> _appAlbums = new();
    private Dictionary<string, GoogleAlbum> _appAlbumsById = new();

    /// <summary>Human-readable activity log for the UI.</summary>
    public event Action<string>? Log;

    public PauseController Pause { get; } = new();

    public MigrationEngine(IDropboxService dropbox, IGooglePhotosService photos, StateStore store,
        IMediaDateReader dateReader, ILogger log, string tempDir, IMediaDateWriter? dateWriter = null)
    {
        _dropbox = dropbox;
        _photos = photos;
        _store = store;
        _dateReader = dateReader;
        _dateWriter = dateWriter ?? new ExifDateWriter();
        _log = log;
        _tempDir = tempDir;
    }

    /// <summary>Soft cancel: files already in flight are finished (and verified); no new files are started.</summary>
    public void RequestStop()
    {
        _stopCts.Cancel();
        Pause.Resume();
    }

    public bool StopRequested => _stopCts.IsCancellationRequested;

    /// <param name="hardCancel">Aborts immediately (e.g. app closing). Prefer <see cref="RequestStop"/>.</param>
    public async Task<MigrationReport> RunAsync(MigrationPlan plan, MigrationOptions options,
        IProgress<MigrationProgress>? progress, CancellationToken hardCancel)
    {
        _stopCts = new CancellationTokenSource();
        var report = new MigrationReport { Options = options };
        var tracker = new ProgressTracker(plan, progress);
        var namer = new AlbumNamer(options.CameraUploadsPath, options.YearAlbumFormat);

        Emit($"Starting {(options.DryRun ? "DRY RUN" : options.Move ? "MOVE" : "COPY")} of {plan.TotalFiles:N0} files in {plan.Folders.Count:N0} folders");

        try
        {
            if (!options.DryRun)
            {
                var albums = await _photos.ListAppAlbumsAsync(hardCancel);
                _appAlbums = albums.GroupBy(a => a.Title).ToDictionary(g => g.Key, g => g.First());
                _appAlbumsById = albums.ToDictionary(a => a.Id);
            }

            for (var i = 0; i < plan.Folders.Count; i++)
            {
                var folder = plan.Folders[i];
                var folderReport = new FolderReport { FolderPath = folder.FolderPath };
                report.Folders.Add(folderReport);

                if (StopRequested)
                {
                    MarkNotStarted(folder.Files, folderReport, tracker, "Migration was cancelled");
                    continue;
                }

                tracker.StartFolder(i, folder);
                Emit($"📁 Folder {i + 1}/{plan.Folders.Count}: {DisplayFolder(folder.FolderPath)} ({folder.Files.Count} files)");
                await MigrateFolderAsync(folder, folderReport, namer, options, report, tracker, hardCancel);
                Emit($"   Done: {folderReport.Succeeded} ok, {folderReport.Skipped} skipped, {folderReport.Failed} failed");
            }

            report.StopReason = StopRequested ? StopReason.Cancelled : StopReason.Completed;
        }
        catch (QuotaExceededException ex)
        {
            report.StopReason = StopReason.QuotaExceeded;
            report.StopMessage = ex.Message + " Resume the migration tomorrow — files already migrated will be skipped.";
            Emit("⏸ " + report.StopMessage);
        }
        catch (AuthExpiredException ex)
        {
            report.StopReason = StopReason.AuthExpired;
            report.StopMessage = ex.Message;
            Emit("⏸ " + ex.Message);
        }
        catch (OperationCanceledException) when (hardCancel.IsCancellationRequested)
        {
            report.StopReason = StopReason.Cancelled;
            report.StopMessage = "Aborted.";
        }
        catch (Exception ex)
        {
            report.StopReason = StopReason.Error;
            report.StopMessage = ex.Message;
            _log.Error(ex, "Migration failed");
            Emit("❌ Unexpected error: " + ex.Message);
        }
        finally
        {
            report.Finished = DateTime.Now;
            // Anything in the plan that never got a result is "not started".
            foreach (var (folder, fr) in plan.Folders.Zip(report.Folders))
            {
                var done = fr.Files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                MarkNotStarted(folder.Files.Where(f => !done.Contains(f.PathDisplay)), fr, tracker,
                    report.StopMessage ?? "Migration was cancelled");
            }
        }

        tracker.Publish(force: true);

        var successCount = options.DryRun ? report.Count(FileOutcome.Planned) : 
            (report.Count(FileOutcome.Migrated) + report.Count(FileOutcome.AlreadyMigrated) + report.Count(FileOutcome.AddedToAlbum));
            
        Emit($"Finished: {report.StopReason}. {successCount:N0} {(options.DryRun ? "planned" : "migrated/skipped (already done)")}, " +
             $"{report.Count(FileOutcome.Failed):N0} failed, {report.Count(FileOutcome.Skipped):N0} un-uploadable.");
        return report;
    }

    // ------------------------------------------------------------------------------------

    private async Task MigrateFolderAsync(PlannedFolder folder, FolderReport fr, AlbumNamer namer,
        MigrationOptions options, MigrationReport report, ProgressTracker tracker, CancellationToken ct)
    {
        var pending = new List<DropboxFile>();
        var alreadyMigratedCount = 0;

        foreach (var file in folder.Files)
        {
            var skip = MediaTypes.SkipReason(file);
            if (skip is not null)
            {
                Complete(fr, tracker, new FileResult(file.PathDisplay, folder.FolderPath, null, FileOutcome.Skipped, skip, file.Size));
                continue;
            }

            if (options.SkipAlreadyMigrated && await HandleAlreadyMigratedAsync(file, folder, fr, namer, options, report, tracker, ct))
            {
                alreadyMigratedCount++;
                continue;
            }

            pending.Add(file);
        }

        if (alreadyMigratedCount > 0)
        {
            Emit($"   ⏭ Skipped {alreadyMigratedCount:N0} already-migrated file(s)");
            tracker.Publish(force: true);
        }

        if (options.DryRun)
        {
            var byAlbum = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var file in pending)
            {
                var album = folder.AlbumOverride ?? namer.AlbumFor(folder.FolderPath, DateResolver.Resolve(file, null).Date);
                fr.Albums.Add(album);
                byAlbum[album] = byAlbum.TryGetValue(album, out var count) ? count + 1 : 1;
                var exists = _store.GetAlbum(album) is not null;
                var moveNote = options.Move
                    ? (file.IsShared && !options.DeleteSharedFiles ? " (shared; would keep in Dropbox)" : " then delete from Dropbox")
                    : "";
                Complete(fr, tracker, new FileResult(file.PathDisplay, folder.FolderPath, album, FileOutcome.Planned,
                    $"Would upload to {(exists ? "" : "new ")}album '{album}'{moveNote}", file.Size));
            }
            foreach (var (album, count) in byAlbum.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                var exists = _store.GetAlbum(album) is not null;
                Emit($"   📋 Would upload {count:N0} file(s) → {(exists ? "" : "new ")}album '{album}'");
            }
            tracker.Publish(force: true);
            return;
        }

        foreach (var chunk in pending.Chunk(ChunkSize))
        {
            await Pause.WaitIfPausedAsync(ct);
            if (StopRequested)
            {
                MarkNotStarted(chunk, fr, tracker, "Migration was cancelled");
                continue;
            }
            await ProcessChunkAsync(chunk, folder, fr, namer, options, report, tracker, ct);
        }
    }

    private static bool IsNonFatal(Exception ex, CancellationToken ct) =>
        ex is not QuotaExceededException
        and not AuthExpiredException
        && (ex is not OperationCanceledException || !ct.IsCancellationRequested);

    /// <summary>Returns true if the file was already migrated by an earlier run and needs no upload.</summary>
    private async Task<bool> HandleAlreadyMigratedAsync(DropboxFile file, PlannedFolder folder, FolderReport fr, AlbumNamer namer,
        MigrationOptions options, MigrationReport report, ProgressTracker tracker, CancellationToken ct)
    {
        var records = _store.FindByHash(Key(file));
        if (records.Count == 0) return false;

        var samePath = records.FirstOrDefault(r => string.Equals(r.DropboxPath, file.PathLower, StringComparison.Ordinal));
        var album = folder.AlbumOverride
                    ?? namer.FolderAlbum(folder.FolderPath)
                    ?? samePath?.AlbumTitle
                    ?? namer.YearAlbum(DateResolver.Resolve(file, null).Date.Year);
        fr.Albums.Add(album);

        var inAlbum = records.FirstOrDefault(r => r.AlbumTitle == album);
        var outcome = FileOutcome.AlreadyMigrated;
        var detail = $"Already in '{album}' from an earlier run";
        var record = inAlbum ?? records[0];

        if (inAlbum is null)
        {
            // Non-app-owned deduplicated items cannot be added to another album via batchAddMediaItems; fall back to normal upload.
            if (record.State == MigratedState.Unverifiable) return false;

            if (options.DryRun)
            {
                outcome = FileOutcome.Planned;
                detail = $"Identical file already uploaded; would add it to album '{album}'";
            }
            else
            {
                try
                {
                    // Same bytes already in Google Photos (e.g. a duplicate in another folder): reuse it, don't upload twice.
                    var target = await EnsureAlbumAsync(album, 1, report, ct);
                    await _photos.AddToAlbumAsync(target.AlbumId, [record.MediaItemId], ct);
                    _store.AddToAlbumCount(target.Title, 1);
                    _store.RecordMigrated(record with { DropboxPath = file.PathLower, AlbumTitle = album, DeletedFromDropbox = false });
                    outcome = FileOutcome.AddedToAlbum;
                    detail = $"Identical file already uploaded; added to album '{album}'";
                    Emit($"   ➕ {file.Name} → {album} (duplicate content, reused)");
                }
                catch (HttpRequestFailedException ex) when (ex.Status is 400 or 403)
                {
                    // Existing Google Photos item isn't owned by this app; fall back to uploading it to the target album.
                    _log.Warning(ex, "Could not reuse existing item {MediaItemId} for {Path}; falling back to upload", record.MediaItemId, file.PathDisplay);
                    return false;
                }
                catch (Exception ex) when (IsNonFatal(ex, ct))
                {
                    _log.Warning(ex, "Failed adding already-migrated file {Path} to album {Album}", file.PathDisplay, album);
                    Emit($"   ❌ {file.Name}: {ex.Message}");
                    Complete(fr, tracker, new FileResult(file.PathDisplay, folder.FolderPath, album, FileOutcome.Failed, ex.Message, file.Size));
                    return true;
                }
            }
        }

        var deleted = false;
        if (options.Move && !options.DryRun)
        {
            if (samePath?.DeletedFromDropbox == true)
            {
                detail += "; already deleted from Dropbox in an earlier run";
            }
            else if (file.IsShared && !options.DeleteSharedFiles)
            {
                detail += "; original kept (file is in a shared Dropbox folder)";
            }
            else
            {
                try
                {
                    var state = record.State;
                    if (state == MigratedState.Processing)
                    {
                        var check = await _photos.VerifyAsync([record.MediaItemId], ct);
                        if (check.Count == 1)
                        {
                            if (check[0].State == VerifyState.Ready)
                            {
                                _store.MarkVerified(record.MediaItemId);
                                state = MigratedState.Verified;
                            }
                            else if (IsDeduplicatedVerification(check[0]))
                            {
                                _store.UpdateState(record.MediaItemId, MigratedState.Unverifiable);
                                state = MigratedState.Unverifiable;
                            }
                        }
                    }
                    if (state == MigratedState.Verified)
                    {
                        deleted = await _dropbox.DeleteIfUnchangedAsync(file.PathDisplay, file.Rev, ct);
                        if (deleted) _store.MarkDeleted(file.PathLower);
                        else detail += "; NOT deleted (file changed in Dropbox)";
                    }
                    else if (state == MigratedState.Unverifiable)
                    {
                        detail += "; original kept (cannot verify pre-existing Google Photos item)";
                    }
                    else
                    {
                        detail += "; original kept (Google is still processing the video)";
                    }
                }
                catch (Exception ex) when (IsNonFatal(ex, ct))
                {
                    _log.Warning(ex, "Post-migration verification/delete failed for {Path}", file.PathDisplay);
                    detail += $"; original kept ({ex.Message})";
                }
            }
        }

        Complete(fr, tracker, new FileResult(file.PathDisplay, folder.FolderPath, album, outcome, detail, file.Size, deleted));
        return true;
    }

    private sealed record Uploaded(DropboxFile File, string Rev, string Album, string Token);

    private async Task ProcessChunkAsync(DropboxFile[] chunk, PlannedFolder folder, FolderReport fr, AlbumNamer namer,
        MigrationOptions options, MigrationReport report, ProgressTracker tracker, CancellationToken ct)
    {
        var uploaded = new ConcurrentBag<Uploaded>();
        Exception? fatal = null;

        // Phase 1: download + upload bytes, several files at a time.
        await Parallel.ForEachAsync(chunk, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(options.Parallelism, 1, 8), CancellationToken = ct },
            async (file, token) =>
            {
                await Pause.WaitIfPausedAsync(token);
                if (StopRequested || fatal is not null)
                {
                    Complete(fr, tracker, new FileResult(file.PathDisplay, folder.FolderPath, null, FileOutcome.NotStarted, "Migration was stopped", file.Size));
                    return;
                }

                var temp = Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + Path.GetExtension(file.Name));
                var bytes = tracker.BeginFile(file);
                try
                {
                    var rev = await _dropbox.DownloadAsync(file.PathDisplay, temp, new SyncProgress<long>(b => bytes.Download(b)), token);
                    var exifDate = _dateReader.ReadTakenDate(temp);
                    var (date, source) = DateResolver.Resolve(file, exifDate);
                    var album = folder.AlbumOverride ?? namer.AlbumFor(folder.FolderPath, date);

                    if (exifDate is null && options.SetFallbackDateFromFolderYear && file.Kind == MediaKind.Photo)
                    {
                        var fallback = DateResolver.ResolveFallbackExifDate(file, folder.FolderPath, folder.AlbumOverride, options.FallbackDateCutoff);
                        if (fallback is { } fb && _dateWriter.TryWriteTakenDate(temp, fb.Date))
                        {
                            date = fb.Date;
                            source = $"{fb.Source} (EXIF injected)";
                            Emit($"   📅 {file.Name}: no EXIF date; set taken date to {fb.Date:yyyy-MM-dd} ({fb.Source})");
                        }
                    }

                    var uploadToken = await _photos.UploadAsync(temp, file.Name, MediaTypes.MimeType(file.Name),
                        new SyncProgress<long>(b => bytes.Upload(b)), token);
                    uploaded.Add(new Uploaded(file, rev, album, uploadToken));
                    _log.Debug("Uploaded {Path} (date {Date:d} from {Source}) for album {Album}", file.PathDisplay, date, source, album);
                }
                catch (Exception ex) when (ex is QuotaExceededException or AuthExpiredException)
                {
                    Interlocked.CompareExchange(ref fatal, ex, null);
                    Complete(fr, tracker, new FileResult(file.PathDisplay, folder.FolderPath, null, FileOutcome.NotStarted, ex.Message, file.Size));
                }
                catch (Exception ex) when (IsNonFatal(ex, token))
                {
                    _log.Warning(ex, "Failed {Path}", file.PathDisplay);
                    Emit($"   ❌ {file.Name}: {ex.Message}");
                    Complete(fr, tracker, new FileResult(file.PathDisplay, folder.FolderPath, null, FileOutcome.Failed, ex.Message, file.Size));
                }
                finally
                {
                    TryDelete(temp);
                }
            });

        // Phase 2: create the media items in their albums (still done after a stop so finished uploads aren't wasted).
        var created = new List<(Uploaded Item, string MediaItemId, string AlbumTitle)>();
        foreach (var group in uploaded.GroupBy(u => u.Album))
        {
            var items = group.ToList();
            AlbumRecord album;
            try
            {
                album = await EnsureAlbumAsync(group.Key, items.Count, report, ct);
            }
            catch (Exception ex) when (IsNonFatal(ex, ct))
            {
                _log.Warning(ex, "Failed ensuring album '{Album}' for {Count} item(s)", group.Key, items.Count);
                Emit($"   ❌ Album '{group.Key}': {ex.Message}");
                foreach (var u in items)
                    Complete(fr, tracker, new FileResult(u.File.PathDisplay, folder.FolderPath, group.Key,
                        FileOutcome.Failed, $"Failed creating/loading album '{group.Key}': {ex.Message}", u.File.Size));
                continue;
            }
            fr.Albums.Add(album.Title);

            foreach (var batch in items.Chunk(50))
            {
                IReadOnlyList<CreatedMediaItem> results;
                try
                {
                    results = await _photos.BatchCreateAsync(album.AlbumId,
                        batch.Select(u => new NewMediaItem(u.Token, u.File.Name)).ToList(), ct);
                }
                catch (Exception ex) when (IsNonFatal(ex, ct))
                {
                    _log.Warning(ex, "BatchCreate failed for {Count} item(s) in album '{Album}'", batch.Length, album.Title);
                    Emit($"   ❌ Failed creating {batch.Length} item(s) in '{album.Title}': {ex.Message}");
                    foreach (var u in batch)
                        Complete(fr, tracker, new FileResult(u.File.PathDisplay, folder.FolderPath, album.Title,
                            FileOutcome.Failed, $"Batch create failed: {ex.Message}", u.File.Size));
                    continue;
                }

                var ok = 0;
                for (var i = 0; i < batch.Length; i++)
                {
                    var r = results[i];
                    if (r.Error is null && r.MediaItemId is not null)
                    {
                        // Persist immediately as Processing so even a crash before Phase 3 won't re-upload on resume.
                        _store.RecordMigrated(new MigratedRecord(Key(batch[i].File), batch[i].File.PathLower, r.MediaItemId, album.Title, MigratedState.Processing, false));
                        created.Add((batch[i], r.MediaItemId, album.Title));
                        ok++;
                    }
                    else
                    {
                        Emit($"   ❌ {batch[i].File.Name}: Google rejected the file: {r.Error}");
                        Complete(fr, tracker, new FileResult(batch[i].File.PathDisplay, folder.FolderPath, album.Title,
                            FileOutcome.Failed, $"Google rejected the file: {r.Error}", batch[i].File.Size));
                    }
                }
                _store.AddToAlbumCount(album.Title, ok);
            }
        }

        // Phase 3: read every item back from Google before counting it as migrated / deleting the original.
        if (created.Count > 0)
            await VerifyAndFinishAsync(created, folder, fr, options, tracker, ct);

        if (fatal is not null) throw fatal;
    }

    private async Task VerifyAndFinishAsync(List<(Uploaded Item, string MediaItemId, string AlbumTitle)> created,
        PlannedFolder folder, FolderReport fr, MigrationOptions options, ProgressTracker tracker, CancellationToken ct)
    {
        Dictionary<string, VerifiedMediaItem> results;
        try
        {
            results = (await _photos.VerifyAsync(created.Select(c => c.MediaItemId).ToList(), ct))
                .ToDictionary(v => v.MediaItemId);

            // Brief retry for newly-created items not yet visible in batchGet (PermissionDenied is permanent and never polled).
            var missingIds = results.Values.Where(v => v.State == VerifyState.Missing).Select(v => v.MediaItemId).ToList();
            for (var attempt = 0; attempt < MaxMissingPolls && missingIds.Count > 0; attempt++)
            {
                await Task.Delay(MissingPollInterval, ct);
                var again = await _photos.VerifyAsync(missingIds, ct);
                foreach (var v in again) results[v.MediaItemId] = v;
                missingIds = results.Values.Where(v => v.State == VerifyState.Missing).Select(v => v.MediaItemId).ToList();
            }

            // Videos take longer to transcode; poll Processing items up to VideoProcessingWait.
            var sw = Stopwatch.StartNew();
            var processingIds = results.Values.Where(v => v.State == VerifyState.Processing).Select(v => v.MediaItemId).ToList();
            if (processingIds.Count > 0)
            {
                Emit($"   ⏳ Waiting for Google to finish processing {processingIds.Count} item(s) (this can take a minute)...");
                while (processingIds.Count > 0 && sw.Elapsed < VideoProcessingWait)
                {
                    await Task.Delay(VideoPollInterval, ct);
                    var again = await _photos.VerifyAsync(processingIds, ct);
                    foreach (var v in again) results[v.MediaItemId] = v;
                    processingIds = results.Values.Where(v => v.State == VerifyState.Processing).Select(v => v.MediaItemId).ToList();
                }
            }
        }
        catch (Exception ex) when (IsNonFatal(ex, ct))
        {
            _log.Warning(ex, "Verification failed for {Count} created item(s)", created.Count);
            Emit($"   ❌ Verification failed for {created.Count} item(s): {ex.Message}");
            foreach (var (item, _, albumTitle) in created)
                Complete(fr, tracker, new FileResult(item.File.PathDisplay, folder.FolderPath, albumTitle,
                    FileOutcome.Failed, $"Verification failed (original preserved): {ex.Message}", item.File.Size));
            return;
        }

        foreach (var (item, mediaId, albumTitle) in created)
        {
            var file = item.File;
            results.TryGetValue(mediaId, out var v);

            if (v is null || v.State == VerifyState.Failed)
            {
                _store.DeleteByMediaItemId(mediaId);
                var why = "Google failed to process the video";
                Emit($"   ❌ {file.Name}: {why}");
                Complete(fr, tracker, new FileResult(file.PathDisplay, folder.FolderPath, albumTitle, FileOutcome.Failed, why, file.Size));
                continue;
            }
            var isDeduplicated = IsDeduplicatedVerification(v);

            if (v.State == VerifyState.Missing && !isDeduplicated)
            {
                _store.DeleteByMediaItemId(mediaId);
                var why = string.IsNullOrWhiteSpace(v.Detail)
                    ? "Google Photos could not verify the uploaded item; original preserved"
                    : $"Google Photos could not verify the uploaded item ({v.Detail}); original preserved";
                Emit($"   ❌ {file.Name}: {why}");
                Complete(fr, tracker, new FileResult(file.PathDisplay, folder.FolderPath, albumTitle, FileOutcome.Failed, why, file.Size));
                continue;
            }
            if (v.FileName is not null && !string.Equals(v.FileName, file.Name, StringComparison.OrdinalIgnoreCase))
            {
                _store.DeleteByMediaItemId(mediaId);
                var why = $"Verification mismatch: Google has '{v.FileName}'";
                Emit($"   ❌ {file.Name}: {why}");
                Complete(fr, tracker, new FileResult(file.PathDisplay, folder.FolderPath, albumTitle, FileOutcome.Failed, why, file.Size));
                continue;
            }

            var isReady = v.State == VerifyState.Ready;
            var migratedState = isReady
                ? MigratedState.Verified
                : isDeduplicated
                    ? MigratedState.Unverifiable
                    : MigratedState.Processing;

            if (migratedState != MigratedState.Processing)
                _store.UpdateState(mediaId, migratedState);

            var detail = isDeduplicated
                ? $"Already in Google Photos (deduplicated; outside app-created scope)"
                : $"Uploaded to '{albumTitle}'";
            var deleted = false;
            var keptShared = false;
            if (options.Move)
            {
                if (file.IsShared && !options.DeleteSharedFiles)
                {
                    keptShared = true;
                    detail += "; original kept (file is in a shared Dropbox folder)";
                }
                else if (isDeduplicated)
                {
                    detail += "; original kept (cannot verify pre-existing Google Photos item)";
                }
                else if (!isReady)
                {
                    detail += "; original kept until Google finishes processing the video (run again later to remove it)";
                }
                else
                {
                    try
                    {
                        if (await _dropbox.DeleteIfUnchangedAsync(file.PathDisplay, item.Rev, ct))
                        {
                            deleted = true;
                            _store.MarkDeleted(file.PathLower);
                            detail += "; deleted from Dropbox";
                        }
                        else
                        {
                            detail += "; NOT deleted from Dropbox because the file changed after it was downloaded";
                        }
                    }
                    catch (Exception ex) when (IsNonFatal(ex, ct))
                    {
                        _log.Warning(ex, "Failed deleting original {Path} from Dropbox", file.PathDisplay);
                        detail += $"; NOT deleted from Dropbox ({ex.Message})";
                    }
                }
            }

            var suffix = deleted
                ? " (moved)"
                : keptShared
                    ? " (shared, original kept)"
                    : isDeduplicated
                        ? (options.Move ? " (already in Google Photos; deduplicated, original kept)" : " (already in Google Photos; deduplicated)")
                        : "";
            Emit($"   {(isDeduplicated ? "⚠️" : "✅")} {file.Name} → {albumTitle}{suffix}");
            Complete(fr, tracker, new FileResult(file.PathDisplay, folder.FolderPath, albumTitle, isDeduplicated ? FileOutcome.Deduplicated : FileOutcome.Migrated, detail, file.Size, deleted));
        }
    }

    /// <summary>
    /// Under Google Photos' March 2025 appcreateddata scope, batchGet hides pre-existing (non-app-created)
    /// items that batchCreate deduplicated against by returning either PERMISSION_DENIED or
    /// "The provided ID does not match any media items.".
    /// </summary>
    private static bool IsDeduplicatedVerification(VerifiedMediaItem v) =>
        v.State == VerifyState.PermissionDenied ||
        (v.State == VerifyState.Missing &&
         (v.Detail?.Contains("does not match any media items", StringComparison.OrdinalIgnoreCase) ?? false));

    /// <summary>Finds or creates an album with room for <paramref name="incoming"/> more items (splitting at 20,000).</summary>
    private async Task<AlbumRecord> EnsureAlbumAsync(string baseTitle, int incoming, MigrationReport report, CancellationToken ct)
    {
        for (var index = 1; ; index++)
        {
            var title = AlbumNamer.OverflowTitle(baseTitle, index);
            var rec = _store.GetAlbum(title);
            if (rec is not null)
            {
                if (_appAlbumsById.TryGetValue(rec.AlbumId, out var live))
                {
                    var syncedCount = Math.Max(rec.ItemCount, live.ItemCount);
                    if (syncedCount != rec.ItemCount)
                    {
                        rec = rec with { ItemCount = syncedCount };
                        _store.SaveAlbum(rec);
                    }
                }
                else
                {
                    _log.Warning("Cached album '{Title}' ({AlbumId}) no longer exists in Google Photos; reconciling", title, rec.AlbumId);
                    rec = null;
                }
            }

            if (rec is null)
            {
                if (_appAlbums.TryGetValue(title, out var existing))
                {
                    rec = new AlbumRecord(title, existing.Id, existing.ItemCount);
                }
                else
                {
                    var album = await _photos.CreateAlbumAsync(title, ct);
                    rec = new AlbumRecord(title, album.Id, 0);
                    _appAlbums[title] = album;
                    _appAlbumsById[album.Id] = album;
                    lock (report.AlbumsCreated) report.AlbumsCreated.Add(title);
                    Emit($"   🆕 Created album '{title}'");
                }
                _store.SaveAlbum(rec);
            }
            if (rec.ItemCount + incoming <= AlbumItemLimit) return rec;
        }
    }

    // ------------------------------------------------------------------------------------

    private static string Key(DropboxFile f) => f.MigrationKey;

    private static string DisplayFolder(string path) => path.Length == 0 ? "/ (Dropbox root)" : path;

    private void MarkNotStarted(IEnumerable<DropboxFile> files, FolderReport fr, ProgressTracker tracker, string why)
    {
        foreach (var f in files)
            Complete(fr, tracker, new FileResult(f.PathDisplay, fr.FolderPath, null, FileOutcome.NotStarted, why, f.Size));
    }

    private static void Complete(FolderReport fr, ProgressTracker tracker, FileResult result)
    {
        lock (fr.Files)
        {
            if (!fr.SeenPaths.Add(result.Path)) return;
            fr.Files.Add(result);
        }
        tracker.CompleteFile(result.Path, result.Size);
    }

    private void Emit(string message)
    {
        _log.Information(message);
        Log?.Invoke(message);
    }

    private void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { _log.Warning(ex, "Could not delete temp file {Path}", path); }
    }

    /// <summary>IProgress that invokes synchronously (avoids flooding the thread pool for byte counters).</summary>
    private sealed class SyncProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }
}
