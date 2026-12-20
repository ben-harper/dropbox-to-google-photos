using System.Collections.Concurrent;
using System.Diagnostics;
using DbxToGPhotos.Core.Models;

namespace DbxToGPhotos.Core.Migration;

/// <summary>
/// Thread-safe progress accounting. Each file contributes its size: half while downloading, half while uploading.
/// Reports are throttled so the UI is not flooded.
/// </summary>
internal sealed class ProgressTracker
{
    private readonly IProgress<MigrationProgress>? _sink;
    private readonly int _filesTotal;
    private readonly ulong _bytesTotal;
    private readonly int _folderCount;
    private readonly ConcurrentDictionary<string, FileBytes> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _gate = new();

    private long _completedBytes;
    private int _filesDone;
    private int _folderIndex;
    private string _folderPath = "";
    private int _folderTotal;
    private int _folderDone;
    private string _currentFile = "";
    private long _lastReportMs = -1000;

    public ProgressTracker(MigrationPlan plan, IProgress<MigrationProgress>? sink)
    {
        _sink = sink;
        _filesTotal = plan.TotalFiles;
        _bytesTotal = plan.TotalBytes;
        _folderCount = plan.Folders.Count;
    }

    public void StartFolder(int index, PlannedFolder folder)
    {
        lock (_gate)
        {
            _folderIndex = index;
            _folderPath = folder.FolderPath;
            _folderTotal = folder.Files.Count;
            _folderDone = 0;
        }
        Publish(force: true);
    }

    public FileBytes BeginFile(DropboxFile file)
    {
        var fb = new FileBytes(this, file.Size);
        _active[file.PathDisplay] = fb;
        _currentFile = file.Name;
        Publish(force: true);
        return fb;
    }

    public void CompleteFile(string path, ulong size)
    {
        _active.TryRemove(path, out _);
        Interlocked.Add(ref _completedBytes, (long)size);
        Interlocked.Increment(ref _filesDone);
        Interlocked.Increment(ref _folderDone);
        Publish(force: false);
    }

    internal void Publish(bool force)
    {
        if (_sink is null) return;
        var now = _clock.ElapsedMilliseconds;
        if (!force && now - Interlocked.Read(ref _lastReportMs) < 150) return;
        Interlocked.Exchange(ref _lastReportMs, now);

        var inFlight = _active.Values.Sum(a => a.Done);
        _sink.Report(new MigrationProgress
        {
            FolderIndex = _folderIndex,
            FolderCount = _folderCount,
            FolderPath = _folderPath,
            FolderFilesDone = Volatile.Read(ref _folderDone),
            FolderFilesTotal = _folderTotal,
            FilesDone = Volatile.Read(ref _filesDone),
            FilesTotal = _filesTotal,
            BytesDone = (ulong)Math.Min((long)_bytesTotal, Interlocked.Read(ref _completedBytes) + inFlight),
            BytesTotal = _bytesTotal,
            CurrentFile = _currentFile,
        });
    }

    internal sealed class FileBytes(ProgressTracker owner, ulong size)
    {
        private long _download;
        private long _upload;
        private readonly long _half = (long)size / 2;

        public long Done => Math.Min(Interlocked.Read(ref _download), _half) + Math.Min(Interlocked.Read(ref _upload), (long)size - _half);

        public void Download(long bytes)
        {
            Interlocked.Exchange(ref _download, bytes / 2);
            owner.Publish(force: false);
        }

        public void Upload(long bytes)
        {
            Interlocked.Exchange(ref _upload, bytes - bytes / 2);
            owner.Publish(force: false);
        }
    }
}
