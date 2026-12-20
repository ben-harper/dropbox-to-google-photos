using System.Windows;
using System.Windows.Controls;
using DbxToGPhotos.App.ViewModels;
using DbxToGPhotos.Core.Inventory;

namespace DbxToGPhotos.App.Views;

public partial class OptionsView : Page
{
    public OptionsViewModel ViewModel { get; }

    public OptionsView(IReadOnlyList<FolderNode> selectedFolders)
    {
        ViewModel = new OptionsViewModel(selectedFolders);
        DataContext = ViewModel;
        InitializeComponent();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        var window = (MainWindow)Window.GetWindow(this)!;
        if (window.RootFrame.CanGoBack) window.RootFrame.GoBack();
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.IsCutoffValid())
        {
            MessageBox.Show(
                "Please enter a valid cutoff date in YYYY-MM-DD format (for example, 2026-07-01), or leave it blank.",
                "Invalid Cutoff Date",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (ViewModel.IsMove)
        {
            var sharedCount = ViewModel.SelectedFolders.Sum(f => f.DirectSharedCount);
            var sharedNote = sharedCount > 0
                ? $"\n\nNote: {sharedCount:N0} selected file(s) are in shared Dropbox folders and will be copied only (kept in Dropbox so other members aren't affected)."
                : "";

            var result = MessageBox.Show(
                $"You selected MOVE mode.\n\nFiles will be permanently deleted from Dropbox after they are uploaded and verified in Google Photos.{sharedNote}\n\nAre you sure?",
                "Confirm Destructive Move",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result != MessageBoxResult.Yes) return;
        }

        var window = (MainWindow)Window.GetWindow(this)!;
        window.NavigateTo(new MigrateView(ViewModel.SelectedFolders, ViewModel.BuildOptions()));
    }
}
