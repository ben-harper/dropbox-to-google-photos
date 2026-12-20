using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbxToGPhotos.Core.Migration;
using DbxToGPhotos.Core.Settings;
using Wpf.Ui.Controls;

namespace DbxToGPhotos.App.Views;

public partial class SummaryView : Page
{
    public SummaryViewModel ViewModel { get; }

    public SummaryView(MigrationReport report)
    {
        ViewModel = new SummaryViewModel(report);
        DataContext = ViewModel;
        InitializeComponent();
    }

    private void Finish_Click(object sender, RoutedEventArgs e)
    {
        Application.Current.Shutdown();
    }
}

public partial class SummaryViewModel : ObservableObject
{
    private readonly MigrationReport _report;

    public bool IsDryRun => _report.Options.DryRun;

    public string StatusTitle => _report.StopReason switch
    {
        StopReason.Completed => IsDryRun ? "Dry Run Complete" : "Migration Complete",
        StopReason.Cancelled => "Migration Cancelled",
        StopReason.QuotaExceeded => "Google Daily Quota Reached",
        StopReason.AuthExpired => "Sign-in Expired",
        StopReason.Error => "Migration Failed",
        _ => "Finished"
    };

    public string StatusMessage => _report.StopMessage ?? (IsDryRun
        ? "Dry run finished. No files were downloaded, uploaded, or deleted."
        : "All selected folders have been processed.");

    public InfoBarSeverity StatusSeverity => _report.StopReason switch
    {
        StopReason.Completed => InfoBarSeverity.Success,
        StopReason.Cancelled => InfoBarSeverity.Warning,
        StopReason.QuotaExceeded => InfoBarSeverity.Warning,
        _ => InfoBarSeverity.Error
    };

    public string MigratedLabel => IsDryRun ? "Planned to upload:" : "Migrated:";
    public string MigratedCount => IsDryRun
        ? $"{_report.Count(FileOutcome.Planned):N0} files"
        : $"{_report.Count(FileOutcome.Migrated):N0} files";
    public string DeduplicatedCount => $"{_report.Count(FileOutcome.Deduplicated):N0} files";
    public bool HasDeduplicated => _report.Count(FileOutcome.Deduplicated) > 0;
    public string AlreadyMigratedCount => $"{_report.Count(FileOutcome.AlreadyMigrated) + _report.Count(FileOutcome.AddedToAlbum):N0} files";
    public string SkippedCount => $"{_report.Count(FileOutcome.Skipped):N0} files";
    public string NotStartedCount => $"{_report.Count(FileOutcome.NotStarted):N0} files";
    public bool HasNotStarted => _report.Count(FileOutcome.NotStarted) > 0;
    public string FailedCount => $"{_report.Count(FileOutcome.Failed):N0} files";
    public string DeletedCount => $"{_report.Deleted:N0} files";
    public bool ShowDeleted => _report.Options.Move && !IsDryRun;
    public string UploadedSizeLabel => IsDryRun ? "Planned Data:" : "Data Uploaded:";
    public string UploadedSize => $"{_report.BytesUploaded / 1024.0 / 1024.0 / 1024.0:N2} GB";
    public string AlbumsCreated => $"{_report.AlbumsCreated.Count:N0}";
    public string TimeTaken => _report.Duration.ToString(@"hh\:mm\:ss");

    public bool HasFailures => _report.Count(FileOutcome.Failed) > 0;

    public string NoFailuresMessage => IsDryRun
        ? "Dry run finished with no errors."
        : (_report.StopReason != StopReason.Completed || HasNotStarted
            ? "No files failed, though the migration stopped before finishing all files."
            : "All files migrated successfully!");

    public IReadOnlyList<FileResult> FailedFiles =>
        _report.AllFiles.Where(f => f.Outcome == FileOutcome.Failed).ToList();

    public SummaryViewModel(MigrationReport report)
    {
        _report = report;
    }

    [RelayCommand]
    private void OpenLogs()
    {
        Process.Start(new ProcessStartInfo(AppPaths.Logs) { UseShellExecute = true });
    }
}
