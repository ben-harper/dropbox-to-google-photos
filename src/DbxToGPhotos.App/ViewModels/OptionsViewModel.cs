using CommunityToolkit.Mvvm.ComponentModel;
using DbxToGPhotos.Core.Inventory;
using DbxToGPhotos.Core.Migration;
using DbxToGPhotos.Core.Settings;

namespace DbxToGPhotos.App.ViewModels;

public partial class OptionsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    public IReadOnlyList<FolderNode> SelectedFolders { get; }

    [ObservableProperty] private bool _isCopy = true;
    [ObservableProperty] private bool _isMove;
    [ObservableProperty] private bool _isDryRun;
    
    [ObservableProperty] private int _parallelism;
    [ObservableProperty] private string _yearAlbumFormat = "";
    [ObservableProperty] private bool _skipAlreadyMigrated;

    public string TotalSummary { get; }

    public OptionsViewModel(IReadOnlyList<FolderNode> selectedFolders)
    {
        SelectedFolders = selectedFolders;
        _settings = AppSettings.Load();

        Parallelism = _settings.Parallelism;
        YearAlbumFormat = _settings.YearAlbumFormat;
        SkipAlreadyMigrated = _settings.SkipAlreadyMigrated;

        var totalFiles = selectedFolders.Sum(f => f.DirectMediaCount);
        var totalBytes = selectedFolders.Sum(f => (decimal)f.DirectMediaBytes) / 1024 / 1024 / 1024;
        TotalSummary = $"{totalFiles:N0} files ({totalBytes:N2} GB) across {selectedFolders.Count:N0} folder(s) selected for migration.";
    }

    public MigrationOptions BuildOptions()
    {
        _settings.Parallelism = Parallelism;
        _settings.YearAlbumFormat = YearAlbumFormat;
        _settings.SkipAlreadyMigrated = SkipAlreadyMigrated;
        _settings.Save();

        return new MigrationOptions
        {
            Move = IsMove,
            DryRun = IsDryRun,
            Parallelism = Parallelism,
            YearAlbumFormat = YearAlbumFormat,
            SkipAlreadyMigrated = SkipAlreadyMigrated,
            CameraUploadsPath = _settings.CameraUploadsPath,
        };
    }
}
