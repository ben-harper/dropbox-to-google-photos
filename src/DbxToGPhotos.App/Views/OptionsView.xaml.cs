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
        if (ViewModel.IsMove)
        {
            var result = MessageBox.Show(
                "You selected MOVE mode.\n\nFiles will be permanently deleted from Dropbox after they are uploaded to Google Photos.\n\nAre you sure?", 
                "Confirm Destructive Move", 
                MessageBoxButton.YesNo, 
                MessageBoxImage.Warning);
                
            if (result != MessageBoxResult.Yes) return;
        }

        var window = (MainWindow)Window.GetWindow(this)!;
        window.NavigateTo(new MigrateView(ViewModel.SelectedFolders, ViewModel.BuildOptions()));
    }
}
