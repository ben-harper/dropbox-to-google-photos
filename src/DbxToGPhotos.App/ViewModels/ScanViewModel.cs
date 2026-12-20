using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbxToGPhotos.Core.Inventory;
using DbxToGPhotos.Core.Models;
using DbxToGPhotos.Core.Services;
using DbxToGPhotos.Core.Settings;
using Serilog;

namespace DbxToGPhotos.App.ViewModels;

public partial class ScanViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private CancellationTokenSource? _cts;

    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _statusText = "Ready to scan";
    [ObservableProperty] private string _errorText = "";
    
    [ObservableProperty] private int _filesFound;
    [ObservableProperty] private int _foldersFound;
    [ObservableProperty] private int _mediaFound;
    [ObservableProperty] private string _mediaSizeText = "0 MB";

    public ObservableCollection<FolderItemViewModel> Folders { get; } = new();

    public ScanViewModel()
    {
        _settings = AppSettings.Load();
    }

    public async Task StartScanAsync()
    {
        if (IsScanning) return;
        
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
            
            foreach (var f in inventory.MediaFolders)
            {
                Folders.Add(new FolderItemViewModel(f));
            }

            StatusText = $"Scan complete. Found {inventory.MediaFolders.Count} folders containing media.";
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
}

public partial class FolderItemViewModel : ObservableObject
{
    public FolderNode Node { get; }
    
    [ObservableProperty] private bool _isSelected;
    
    public string DisplayPath => Node.Path == "" ? "/" : Node.Path;
    public string FileCount => $"{Node.DirectMediaCount} items";
    public string Size => $"{Node.DirectMediaBytes / 1024.0 / 1024.0:N1} MB";
    public string SharedStatus => Node.HasSharedMedia ? "Shared" : "";
    public string Details => string.Join(", ", Node.TypeBreakdown.Select(kvp => $"{kvp.Key.ToUpper()}: {kvp.Value}"));

    public FolderItemViewModel(FolderNode node)
    {
        Node = node;
    }
}
