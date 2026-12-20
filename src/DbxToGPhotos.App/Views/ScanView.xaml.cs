using System.Windows;
using System.Windows.Controls;

namespace DbxToGPhotos.App.Views;

public partial class ScanView : Page
{
    public ScanView()
    {
        InitializeComponent();
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.StartScanAsync();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        var window = (MainWindow)Window.GetWindow(this)!;
        if (window.RootFrame.CanGoBack) window.RootFrame.GoBack();
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        var selected = ViewModel.Folders.Where(f => f.IsSelected).Select(f => f.Node).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("Please select at least one folder.", "No Folders Selected");
            return;
        }

        var window = (MainWindow)Window.GetWindow(this)!;
        window.NavigateTo(new OptionsView(selected));
    }
}
