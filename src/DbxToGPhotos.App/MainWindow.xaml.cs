using System.ComponentModel;
using System.Windows;
using DbxToGPhotos.App.Views;
using DbxToGPhotos.Core.Services;
using DbxToGPhotos.Core.Settings;
using Serilog;
using Wpf.Ui.Controls;

namespace DbxToGPhotos.App;

public partial class MainWindow : FluentWindow
{
    private bool _initialized;

    public MainWindow()
    {
        InitializeComponent();
        Closing += MainWindow_Closing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;

        var settings = AppSettings.Load();
        if (!settings.HasApiKeys || string.IsNullOrWhiteSpace(settings.DropboxRefreshToken))
        {
            RootFrame.Navigate(new ConnectView());
            return;
        }

        StartupOverlay.Visibility = Visibility.Visible;
        try
        {
            var gCreds = await GoogleAuth.TryLoadAsync(settings.GoogleClientId, settings.GoogleClientSecret!, CancellationToken.None);
            if (gCreds is null)
            {
                RootFrame.Navigate(new ConnectView());
                return;
            }

            using var dbx = new DropboxService(settings.DropboxRefreshToken, settings.DropboxAppKey, Log.Logger);
            using var gp = new GooglePhotosService(gCreds, Log.Logger);

            var dbxTask = dbx.GetAccountAsync(CancellationToken.None);
            var gpTask = gp.GetAccountAsync(CancellationToken.None);
            await Task.WhenAll(dbxTask, gpTask);

            Log.Information("Auto-connected to Dropbox ({DropboxEmail}) and Google Photos ({GoogleEmail}); skipping Connect screen",
                dbxTask.Result.Email, gpTask.Result.Email);
            RootFrame.Navigate(new ScanView());
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Saved account verification failed on startup; showing Connect screen");
            RootFrame.Navigate(new ConnectView("Could not verify saved connections. Please reconnect."));
        }
        finally
        {
            StartupOverlay.Visibility = Visibility.Collapsed;
        }
    }

    public void NavigateTo(object page)
    {
        RootFrame.Navigate(page);
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (RootFrame.Content is MigrateView migrateView && !migrateView.ViewModel.IsFinished)
        {
            var result = System.Windows.MessageBox.Show(
                "A migration is currently in progress. Closing now will abort in-flight uploads.\n\nAre you sure you want to exit?",
                "Migration In Progress",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);

            if (result != System.Windows.MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }

            migrateView.ViewModel.AbortForShutdown();
        }
    }
}
