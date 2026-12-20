using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbxToGPhotos.Core.Inventory;
using DbxToGPhotos.Core.Migration;
using DbxToGPhotos.Core.Models;
using DbxToGPhotos.Core.Services;
using DbxToGPhotos.Core.Settings;
using DbxToGPhotos.Core.State;
using Serilog;

namespace DbxToGPhotos.App.ViewModels;

public partial class ScanViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private CancellationTokenSource? _cts;
    private ScanCache? _cachedScan;
    private JobRecord? _unfinishedJob;
    private List<string> _unfinishedFolderPaths = [];
    private MigrationOptions? _unfinishedOptions;

    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _statusText = "Ready to scan";
    [ObservableProperty] private string _errorText = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ScanButtonText))] private bool _hasCachedScan;
    [ObservableProperty] private bool _hasUnfinishedJob;
    [ObservableProperty] private string _resumeSummary = "";

    [ObservableProperty] private int _filesFound;
    [ObservableProperty] private int _foldersFound;
    [ObservableProperty] private int _mediaFound;
    [ObservableProperty] private string _mediaSizeText = "0 MB";

    public string ScanButtonText => HasCachedScan ? "Rescan Dropbox" : "Start Scan";

    public ObservableCollection<FolderItemViewModel> Folders { get; } = new();

    public ScanViewModel()
    {
        _settings = AppSettings.Load();
        LoadCachedScan();
    }

    private void LoadCachedScan()
    {
        var cache = ScanCache.Load();
        if (cache is null) return;

        _cachedScan = cache;
        var inventory = cache.ToInventory();
        HasCachedScan = true;

        FilesFound = inventory.TotalFilesScanned;
        FoldersFound = inventory.MediaFolders.Count;
        MediaFound = inventory.Root.TotalMediaCount;
        MediaSizeText = $"{inventory.Root.TotalMediaBytes / 1024.0 / 1024.0:N1} MB";

        var selectedSet = cache.SelectedFolderPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        PopulateFolders(inventory.MediaFolders, selectedSet);
        StatusText = $"Loaded cached scan from {cache.ScannedAtUtc.ToLocalTime():g} ({inventory.MediaFolders.Count:N0} folders).";
        RefreshMigrationState();
    }

    /// <summary>Refreshes already-migrated counts per folder and checks for an interrupted job to resume.</summary>
    public void RefreshMigrationState()
    {
        HashSet<string> migratedHashes;
        JobRecord? job;
        try
        {
            using var store = new StateStore(AppPaths.Database);
            migratedHashes = store.GetAllMigratedHashes();
            job = store.GetUnfinishedJob();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not read migration state from StateStore");
            return;
        }

        foreach (var item in Folders)
        {
            item.UpdateMigratedCount(migratedHashes);
        }

        _unfinishedJob = job;
        _unfinishedFolderPaths = [];
        _unfinishedOptions = null;

        if (job is null || Folders.Count == 0)
        {
            HasUnfinishedJob = false;
            ResumeSummary = "";
            return;
        }

        try
        {
            var paths = JsonSerializer.Deserialize<List<string>>(job.SelectionJson) ?? [];
            var options = JsonSerializer.Deserialize<MigrationOptions>(job.OptionsJson);
            if (paths.Count == 0 || options is null)
            {
                HasUnfinishedJob = false;
                ResumeSummary = "";
                return;
            }

            var pathSet = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var matched = Folders.Where(f => pathSet.Contains(f.Node.Path)).ToList();
            if (matched.Count == 0)
            {
                HasUnfinishedJob = false;
                ResumeSummary = "";
                return;
            }

            var total = matched.Sum(f => f.Node.DirectMediaCount);
            var done = matched.Sum(f => f.MigratedCount);
            var remaining = Math.Max(0, total - done);

            if (remaining == 0)
            {
                // All files in the unfinished job have already been uploaded.
                HasUnfinishedJob = false;
                ResumeSummary = "";
                return;
            }

            _unfinishedFolderPaths = paths;
            _unfinishedOptions = options with { SkipAlreadyMigrated = true };
            var mode = options.Move ? "Move" : "Copy";
            ResumeSummary = $"Unfinished {mode} migration from {job.CreatedUtc.ToLocalTime():g}: {remaining:N0} of {total:N0} file(s) remaining ({done:N0} already uploaded will be skipped).";
            HasUnfinishedJob = true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not parse unfinished job record");
            HasUnfinishedJob = false;
            ResumeSummary = "";
        }
    }

    public (IReadOnlyList<FolderNode> Folders, MigrationOptions Options)? TryBuildResumeRequest()
    {
        if (!HasUnfinishedJob || _unfinishedOptions is null || _unfinishedFolderPaths.Count == 0)
            return null;

        var pathSet = _unfinishedFolderPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = Folders.Where(f => pathSet.Contains(f.Node.Path)).Select(f => f.Node).ToList();
        if (folders.Count == 0) return null;

        return (folders, _unfinishedOptions with { SkipAlreadyMigrated = true });
    }

    public void SaveSelection()
    {
        if (_cachedScan is null) return;
        try
        {
            _cachedScan.SelectedFolderPaths = Folders.Where(f => f.IsSelected).Select(f => f.Node.Path).ToList();
            _cachedScan.Save();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not save folder selection to scan cache");
        }
    }

    public async Task StartScanAsync()
    {
        if (IsScanning) return;

        var previouslySelected = Folders.Where(f => f.IsSelected).Select(f => f.Node.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        IsScanning = true;
        ErrorText = "";
        StatusText = "Scanning Dropbox...";
        Folders.Clear();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        try
        {
            if (string.IsNullOrWhiteSpace(_settings.DropboxRefreshToken))
                throw new AuthExpiredException("Dropbox");

            using var dbx = new DropboxService(_settings.DropboxRefreshToken, _settings.DropboxAppKey, Log.Logger);

            var progress = new Progress<ScanProgress>(p =>
            {
                FilesFound = p.FilesFound;
                FoldersFound = p.FoldersFound;
                MediaFound = p.MediaFilesFound;
                MediaSizeText = $"{p.MediaBytes / 1024.0 / 1024.0:N1} MB";
                StatusText = $"Scanning... Found {p.MediaFilesFound:N0} photos/videos so far";
            });

            var files = await dbx.ListFilesAsync("", progress, _cts.Token);
            StatusText = "Building folder tree...";

            var inventory = await Task.Run(() => InventoryResult.Build(files));

            _cachedScan = ScanCache.FromScan(files, inventory.TotalFilesScanned, previouslySelected);
            _cachedScan.Save();
            HasCachedScan = true;

            PopulateFolders(inventory.MediaFolders, previouslySelected);
            RefreshMigrationState();

            StatusText = $"Scan complete. Found {inventory.MediaFolders.Count:N0} folders containing media (saved for future restarts).";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Scan cancelled.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Scan failed");
            ErrorText = $"Scan failed: {ex.Message}";
            StatusText = "Scan failed.";
        }
        finally
        {
            IsScanning = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void PopulateFolders(IReadOnlyList<FolderNode> mediaFolders, HashSet<string> selectedPaths)
    {
        Folders.Clear();
        foreach (var f in mediaFolders)
        {
            var vm = new FolderItemViewModel(f)
            {
                IsSelected = selectedPaths.Contains(f.Path),
            };
            Folders.Add(vm);
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _cts?.Cancel();
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var f in Folders) f.IsSelected = true;
    }

    [RelayCommand]
    private void DeselectAll()
    {
        foreach (var f in Folders) f.IsSelected = false;
    }

    [RelayCommand]
    private void DismissUnfinishedJob()
    {
        try
        {
            using var store = new StateStore(AppPaths.Database);
            store.DismissUnfinishedJobs();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed dismissing unfinished job");
        }
        HasUnfinishedJob = false;
        ResumeSummary = "";
        _unfinishedJob = null;
    }
}

public partial class FolderItemViewModel : ObservableObject
{
    public FolderNode Node { get; }

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ProgressText))] private int _migratedCount;

    public string DisplayPath => Node.Path == "" ? "/" : Node.Path;
    public string FileCount => $"{Node.DirectMediaCount:N0} items";
    public string Size => $"{Node.DirectMediaBytes / 1024.0 / 1024.0:N1} MB";
    public string SharedStatus => Node.HasSharedMedia ? "Shared" : "";
    public string Details => string.Join(", ", Node.TypeBreakdown.Select(kvp => $"{kvp.Key.ToUpper()}: {kvp.Value}"));

    public string ProgressText
    {
        get
        {
            var total = Node.DirectMediaCount;
            if (MigratedCount <= 0) return $"{total:N0} left";
            var remaining = Math.Max(0, total - MigratedCount);
            return remaining == 0 ? "All done" : $"{remaining:N0} left ({MigratedCount:N0} done)";
        }
    }

    public FolderItemViewModel(FolderNode node)
    {
        Node = node;
    }

    public void UpdateMigratedCount(HashSet<string> migratedHashes)
    {
        MigratedCount = Node.Files.Count(f =>
            f.Kind is MediaKind.Photo or MediaKind.Video &&
            migratedHashes.Contains(f.MigrationKey));
    }
}
