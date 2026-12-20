using Wpf.Ui.Controls;

namespace DbxToGPhotos.App;

public partial class MainWindow : FluentWindow
{
    public MainWindow()
    {
        InitializeComponent();
        
        // Setup simple navigation using the Frame
        RootFrame.Navigate(new Views.ConnectView());
    }
    
    public void NavigateTo(object page)
    {
        RootFrame.Navigate(page);
    }
}
