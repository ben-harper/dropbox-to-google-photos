using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbxToGPhotos.Core.Inventory;
using DbxToGPhotos.Core.Metadata;
using DbxToGPhotos.Core.Migration;
using DbxToGPhotos.Core.Services;
using DbxToGPhotos.Core.Settings;
using DbxToGPhotos.Core.State;
using Serilog;

namespace DbxToGPhotos.App.ViewModels;

public partial class MigrateViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly IReadOnlyList<FolderNode> _folders;
    private readonly MigrationOptions _options;
    private MigrationEngine? _engine;
    private CancellationTokenSource? _hardCancel;
    private bool _started;

    [ObservableProperty] private int _folderIndex;
    [ObservableProperty] private int _folderCount;
    [ObservableProperty] private string _folderPath = "";
    [ObservableProperty] private int _folderFilesDone;
    [ObservableProperty] private int _folderFilesTotal;
    
    [ObservableProperty] private int _filesDone;
    [ObservableProperty] private int _filesTotal;
    [ObservableProperty] private ulong _bytesDone;
    [ObservableProperty] private ulong _bytesTotal;
    [ObservableProperty] private string _currentFile = "";

    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private bool _isFinished;
    
    public ObservableCollection<string> LogMessages { get; } = new();

    public MigrationReport? Report { get; private set; }

    public MigrateViewModel(IReadOnlyList<FolderNode> folders, MigrationOptions options)
    {
        _folders = folders;
        _options = options;
        _settings = AppSettings.Load();
    }

    public async Task StartAsync()
    {
        if (_started) return;
        _started = true;

        _hardCancel = new CancellationTokenSource();
        var plan = new MigrationPlan(_folders.Select(f => new PlannedFolder(f.Path, f.Files)).ToList());
        
        FilesTotal = plan.TotalFiles;
        BytesTotal = plan.TotalBytes;
        FolderCount = plan.Folders.Count;

        StateStore? store = null;
        long? jobId = null;

        try
        {
            if (string.IsNullOrWhiteSpace(_settings.DropboxRefreshToken))
                throw new AuthExpiredException("Dropbox");

            var gCreds = await GoogleAuth.TryLoadAsync(_settings.GoogleClientId, _settings.GoogleClientSecret ?? "", _hardCancel.Token);
            if (gCreds is null)
                throw new AuthExpiredException("Google Photos");

            using var gp = new GooglePhotosService(gCreds, Log.Logger);
            using var dbx = new DropboxService(_settings.DropboxRefreshToken, _settings.DropboxAppKey, Log.Logger);
            store = new StateStore(AppPaths.Database);
            var dateReader = new ExifDateReader();

            _engine = new MigrationEngine(dbx, gp, store, dateReader, Log.Logger, AppPaths.Temp);
            _engine.Log += OnLog;

            var progress = new Progress<MigrationProgress>(p =>
            {
                FolderIndex = p.FolderIndex + 1;
                FolderPath = string.IsNullOrEmpty(p.FolderPath) ? "/" : p.FolderPath;
                FolderFilesDone = p.FolderFilesDone;
                FolderFilesTotal = p.FolderFilesTotal;
                FilesDone = p.FilesDone;
                BytesDone = p.BytesDone;
                CurrentFile = p.CurrentFile;
            });

            // If not dry-run, create a job record so it can be tracked/resumed
            if (!_options.DryRun)
            {
                var selectionJson = JsonSerializer.Serialize(_folders.Select(f => f.Path).ToList());
                var optionsJson = JsonSerializer.Serialize(_options);
                jobId = store.CreateJob(selectionJson, optionsJson);
            }

            Report = await _engine.RunAsync(plan, _options, progress, _hardCancel.Token);

            if (jobId.HasValue)
            {
                var status = Report.StopReason == StopReason.Completed ? "Completed" : "Paused";
                store.SetJobStatus(jobId.Value, status);
            }
        }
        catch (AuthExpiredException ex)
        {
            Log.Warning(ex, "Credentials missing or expired before migration start");
            OnLog($"⏸ {ex.Message}");
            Report = new MigrationReport
            {
                Options = _options,
                Finished = DateTime.Now,
                StopReason = StopReason.AuthExpired,
                StopMessage = ex.Message,
            };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Migration failed completely");
            OnLog($"CRITICAL ERROR: {ex.Message}");
            if (jobId.HasValue && store is not null)
                store.SetJobStatus(jobId.Value, "Paused");
            Report ??= new MigrationReport
            {
                Options = _options,
                Finished = DateTime.Now,
                StopReason = StopReason.Error,
                StopMessage = ex.Message,
            };
        }
        finally
        {
            IsFinished = true;
            if (_engine != null) _engine.Log -= OnLog;
            store?.Dispose();
            _hardCancel?.Dispose();
            _hardCancel = null;
        }
    }

    /// <summary>Aborts an active migration cleanly when the application window is closing.</summary>
    public void AbortForShutdown()
    {
        _engine?.RequestStop();
        try { _hardCancel?.Cancel(); }
        catch (ObjectDisposedException) { /* already finished */ }
    }

    private void OnLog(string msg)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;

        _ = dispatcher.InvokeAsync(() =>
        {
            LogMessages.Add(msg);
            if (LogMessages.Count > 100) LogMessages.RemoveAt(0);
        });
    }

    [RelayCommand]
    private void Pause()
    {
        if (_engine is null) return;
        if (_engine.Pause.IsPaused)
        {
            _engine.Pause.Resume();
            IsPaused = false;
            OnLog("▶️ Resumed");
        }
        else
        {
            _engine.Pause.Pause();
            IsPaused = true;
            OnLog("⏸ Pausing after current files finish...");
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (_engine is null || _engine.StopRequested) return;
        _engine.RequestStop();
        OnLog("⏹ Cancelling... waiting for current uploads to finish.");
    }
}
