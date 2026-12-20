using CommunityToolkit.Mvvm.ComponentModel;
using DbxToGPhotos.Core.Inventory;
using DbxToGPhotos.Core.Metadata;
using DbxToGPhotos.Core.Migration;
using DbxToGPhotos.Core.Models;
using DbxToGPhotos.Core.Settings;
using DbxToGPhotos.Core.State;

namespace DbxToGPhotos.App.ViewModels;

public partial class OptionsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly int _totalFiles;
    private readonly ulong _totalBytes;
    private readonly int _alreadyMigratedFiles;
    private readonly ulong _alreadyMigratedBytes;

    public IReadOnlyList<FolderNode> SelectedFolders { get; }

    [ObservableProperty] private bool _isCopy = true;
    [ObservableProperty] private bool _isMove;
    [ObservableProperty] private bool _isDryRun;

    [ObservableProperty] private int _parallelism;
    [ObservableProperty] private string _yearAlbumFormat = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TotalSummary))] private bool _skipAlreadyMigrated;
    [ObservableProperty] private bool _setFallbackDateFromFolderYear;
    [ObservableProperty] private string _fallbackDateCutoff = "";

    public string TotalSummary
    {
        get
        {
            if (SkipAlreadyMigrated && _alreadyMigratedFiles > 0)
            {
                var remainingFiles = Math.Max(0, _totalFiles - _alreadyMigratedFiles);
                var remainingBytes = _totalBytes >= _alreadyMigratedBytes ? _totalBytes - _alreadyMigratedBytes : 0UL;
                var remainingGb = (decimal)remainingBytes / 1024 / 1024 / 1024;
                return $"{remainingFiles:N0} remaining file(s) ({remainingGb:N2} GB) across {SelectedFolders.Count:N0} folder(s) — {_alreadyMigratedFiles:N0} already uploaded will be skipped.";
            }

            var totalGb = (decimal)_totalBytes / 1024 / 1024 / 1024;
            return $"{_totalFiles:N0} file(s) ({totalGb:N2} GB) across {SelectedFolders.Count:N0} folder(s) selected for migration.";
        }
    }

    public OptionsViewModel(IReadOnlyList<FolderNode> selectedFolders)
    {
        SelectedFolders = selectedFolders;
        _settings = AppSettings.Load();

        Parallelism = _settings.Parallelism;
        YearAlbumFormat = _settings.YearAlbumFormat;
        SkipAlreadyMigrated = _settings.SkipAlreadyMigrated;
        SetFallbackDateFromFolderYear = _settings.SetFallbackDateFromFolderYear;
        FallbackDateCutoff = _settings.FallbackDateCutoff;

        _totalFiles = selectedFolders.Sum(f => f.DirectMediaCount);
        _totalBytes = (ulong)selectedFolders.Sum(f => (decimal)f.DirectMediaBytes);

        try
        {
            using var store = new StateStore(AppPaths.Database);
            var migratedHashes = store.GetAllMigratedHashes();
            if (migratedHashes.Count > 0)
            {
                foreach (var folder in selectedFolders)
                {
                    foreach (var file in folder.Files)
                    {
                        if (file.Kind is not (MediaKind.Photo or MediaKind.Video)) continue;
                        if (migratedHashes.Contains(file.MigrationKey))
                        {
                            _alreadyMigratedFiles++;
                            _alreadyMigratedBytes += file.Size;
                        }
                    }
                }
            }
        }
        catch
        {
            // If state.db cannot be opened, fall back to showing total selected counts.
        }
    }

    public bool IsCutoffValid() =>
        !SetFallbackDateFromFolderYear
        || string.IsNullOrWhiteSpace(FallbackDateCutoff)
        || DateResolver.TryParseCutoffDate(FallbackDateCutoff) is not null;

    public MigrationOptions BuildOptions()
    {
        var parsedCutoff = DateResolver.TryParseCutoffDate(FallbackDateCutoff);
        var normalizedCutoff = parsedCutoff?.ToString("yyyy-MM-dd") ?? "";

        _settings.Parallelism = Parallelism;
        _settings.YearAlbumFormat = YearAlbumFormat;
        _settings.SkipAlreadyMigrated = SkipAlreadyMigrated;
        _settings.SetFallbackDateFromFolderYear = SetFallbackDateFromFolderYear;
        _settings.FallbackDateCutoff = normalizedCutoff;
        _settings.Save();

        return new MigrationOptions
        {
            Move = IsMove,
            DryRun = IsDryRun,
            Parallelism = Parallelism,
            YearAlbumFormat = YearAlbumFormat,
            SkipAlreadyMigrated = SkipAlreadyMigrated,
            SetFallbackDateFromFolderYear = SetFallbackDateFromFolderYear,
            FallbackDateCutoff = parsedCutoff,
            CameraUploadsPath = _settings.CameraUploadsPath,
        };
    }
}
