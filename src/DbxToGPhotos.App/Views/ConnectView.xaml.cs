using System.Windows;
using System.Windows.Controls;

namespace DbxToGPhotos.App.Views;

public partial class ConnectView : Page
{
    public ConnectView(string? initialError = null)
    {
        InitializeComponent();
        if (!string.IsNullOrWhiteSpace(initialError))
            ViewModel.ErrorMessage = initialError;
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        var window = (MainWindow)Window.GetWindow(this)!;
        window.NavigateTo(new ScanView());
    }
}
