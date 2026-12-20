using System.Windows;
using System.Windows.Controls;

namespace DbxToGPhotos.App.Views;

public partial class ConnectView : Page
{
    public ConnectView()
    {
        InitializeComponent();
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        var window = (MainWindow)Window.GetWindow(this)!;
        window.NavigateTo(new ScanView());
    }
}
