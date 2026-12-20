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

    public string StatusTitle => _report.StopReason switch
    {
        StopReason.Completed => "Migration Complete",
        StopReason.Cancelled => "Migration Cancelled",
        StopReason.QuotaExceeded => "Google Daily Quota Reached",
        StopReason.AuthExpired => "Sign-in Expired",
        StopReason.Error => "Migration Failed",
        _ => "Finished"
    };

    public string StatusMessage => _report.StopMessage ?? "All selected folders have been processed.";

    public InfoBarSeverity StatusSeverity => _report.StopReason switch
    {
        StopReason.Completed => InfoBarSeverity.Success,
        StopReason.Cancelled => InfoBarSeverity.Warning,
        StopReason.QuotaExceeded => InfoBarSeverity.Warning,
        _ => InfoBarSeverity.Error
    };

    public string MigratedCount => $"{_report.Count(FileOutcome.Migrated):N0} files";
    public string AlreadyMigratedCount => $"{_report.Count(FileOutcome.AlreadyMigrated) + _report.Count(FileOutcome.AddedToAlbum):N0} files";
    public string SkippedCount => $"{_report.Count(FileOutcome.Skipped):N0} files";
    public string FailedCount => $"{_report.Count(FileOutcome.Failed):N0} files";
    public string UploadedSize => $"{_report.BytesUploaded / 1024.0 / 1024.0 / 1024.0:N2} GB";
    public string AlbumsCreated => $"{_report.AlbumsCreated.Count:N0}";
    public string TimeTaken => _report.Duration.ToString(@"hh\:mm\:ss");

    public bool HasFailures => _report.Count(FileOutcome.Failed) > 0;
    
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
