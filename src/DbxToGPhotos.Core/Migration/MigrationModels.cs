using DbxToGPhotos.Core.Models;

namespace DbxToGPhotos.Core.Migration;

public sealed record MigrationOptions
{
    /// <summary>Delete each Dropbox original after its upload is verified.</summary>
    public bool Move { get; init; }
    /// <summary>Allow Move mode to delete files in shared Dropbox folders (default false to protect other members).</summary>
    public bool DeleteSharedFiles { get; init; }
    /// <summary>Plan only: nothing is downloaded, uploaded or deleted.</summary>
    public bool DryRun { get; init; }
    public int Parallelism { get; init; } = 3;
    public string YearAlbumFormat { get; init; } = "{year}";
    public string CameraUploadsPath { get; init; } = "/Camera Uploads";
    public bool SkipAlreadyMigrated { get; init; } = true;
    /// <summary>Losslessly inject EXIF DateTimeOriginal into EXIF-less photos using organic modified date or folder/album year.</summary>
    public bool SetFallbackDateFromFolderYear { get; init; } = true;
    /// <summary>Optional cutoff date: EXIF-less photos with modified dates on/before this date preserve their file date; files after it fall back to folder/album year.</summary>
    public DateTime? FallbackDateCutoff { get; init; }
}

/// <summary>A folder to migrate, with its direct files (subfolders are separate entries).</summary>
public sealed record PlannedFolder(string FolderPath, IReadOnlyList<DropboxFile> Files, string? AlbumOverride = null);

public sealed record MigrationPlan(IReadOnlyList<PlannedFolder> Folders)
{
    public int TotalFiles => Folders.Sum(f => f.Files.Count);
    public ulong TotalBytes => (ulong)Folders.Sum(f => f.Files.Sum(x => (decimal)x.Size));
}

public enum FileOutcome
{
    /// <summary>Uploaded and verified (and deleted from Dropbox in Move mode, unless noted).</summary>
    Migrated,
    /// <summary>Already in the target album from a previous run.</summary>
    AlreadyMigrated,
    /// <summary>Same content was uploaded earlier; the existing Google item was added to this album.</summary>
    AddedToAlbum,
    /// <summary>Not uploadable (unsupported type, too large, empty).</summary>
    Skipped,
    Failed,
    /// <summary>Not attempted because the run was cancelled or stopped.</summary>
    NotStarted,
    /// <summary>Dry run: would be uploaded.</summary>
    Planned,
    /// <summary>Uploaded, but Google Photos reported it as a duplicate.</summary>
    Deduplicated,
}

public sealed record FileResult(
    string Path,
    string FolderPath,
    string? Album,
    FileOutcome Outcome,
    string? Detail,
    ulong Size,
    bool DeletedFromDropbox = false);

public enum StopReason { Completed, Cancelled, QuotaExceeded, AuthExpired, Error }

public sealed class FolderReport
{
    public required string FolderPath { get; init; }
    public HashSet<string> Albums { get; } = [];
    public List<FileResult> Files { get; } = [];
    internal HashSet<string> SeenPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int Count(FileOutcome o) => Files.Count(f => f.Outcome == o);
    public int Succeeded => Files.Count(f => f.Outcome is FileOutcome.Migrated or FileOutcome.AddedToAlbum or FileOutcome.AlreadyMigrated or FileOutcome.Planned or FileOutcome.Deduplicated);
    public int Failed => Count(FileOutcome.Failed);
    public int Skipped => Count(FileOutcome.Skipped);
    public int NotStarted => Count(FileOutcome.NotStarted);
    public ulong Bytes => (ulong)Files.Where(f => f.Outcome is FileOutcome.Migrated or FileOutcome.Planned or FileOutcome.Deduplicated).Sum(f => (decimal)f.Size);
    public bool FullySucceeded => Failed == 0 && NotStarted == 0;
}

public sealed class MigrationReport
{
    public required MigrationOptions Options { get; init; }
    public DateTime Started { get; init; } = DateTime.Now;
    public DateTime Finished { get; set; }
    public List<FolderReport> Folders { get; } = [];
    public List<string> AlbumsCreated { get; } = [];
    public StopReason StopReason { get; set; } = StopReason.Completed;
    public string? StopMessage { get; set; }

    public IEnumerable<FileResult> AllFiles => Folders.SelectMany(f => f.Files);
    public int TotalFiles => AllFiles.Count();
    public int Count(FileOutcome o) => AllFiles.Count(f => f.Outcome == o);
    public int Deleted => AllFiles.Count(f => f.DeletedFromDropbox);
    public ulong BytesUploaded => (ulong)Folders.Sum(f => (decimal)f.Bytes);
    public int FoldersCompleted => Folders.Count(f => f.FullySucceeded && f.Files.Count > 0);
    public TimeSpan Duration => Finished - Started;
}

public sealed record MigrationProgress
{
    public int FolderIndex { get; init; }
    public int FolderCount { get; init; }
    public string FolderPath { get; init; } = "";
    public int FolderFilesDone { get; init; }
    public int FolderFilesTotal { get; init; }
    public int FilesDone { get; init; }
    public int FilesTotal { get; init; }
    public ulong BytesDone { get; init; }
    public ulong BytesTotal { get; init; }
    public string CurrentFile { get; init; } = "";
    public string Phase { get; init; } = "";
}

/// <summary>Cooperative pause/resume.</summary>
public sealed class PauseController
{
    private TaskCompletionSource? _paused;

    public bool IsPaused => Volatile.Read(ref _paused) is not null;

    public void Pause() => Interlocked.CompareExchange(ref _paused, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), null);

    public void Resume() => Interlocked.Exchange(ref _paused, null)?.TrySetResult();

    public Task WaitIfPausedAsync(CancellationToken ct) => Volatile.Read(ref _paused)?.Task.WaitAsync(ct) ?? Task.CompletedTask;
}
