using System.ComponentModel;
using System.Windows;
using DbxToGPhotos.App.Views;
using Wpf.Ui.Controls;

namespace DbxToGPhotos.App;

public partial class MainWindow : FluentWindow
{
    public MainWindow()
    {
        InitializeComponent();
        Closing += MainWindow_Closing;

        // Setup simple navigation using the Frame
        RootFrame.Navigate(new ConnectView());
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
