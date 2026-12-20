using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using DbxToGPhotos.App.ViewModels;
using DbxToGPhotos.Core.Inventory;
using DbxToGPhotos.Core.Migration;

namespace DbxToGPhotos.App.Views;

public partial class MigrateView : Page
{
    public MigrateViewModel ViewModel { get; }

    public MigrateView(IReadOnlyList<FolderNode> selectedFolders, MigrationOptions options)
    {
        ViewModel = new MigrateViewModel(selectedFolders, options);
        DataContext = ViewModel;
        InitializeComponent();
        
        // Auto-scroll log
        ViewModel.LogMessages.CollectionChanged += (s, e) =>
        {
            if (LogList.Items.Count > 0)
                LogList.ScrollIntoView(LogList.Items[^1]);
        };
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        await ViewModel.StartAsync();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        var window = (MainWindow)Window.GetWindow(this)!;
        if (window.RootFrame.CanGoBack) window.RootFrame.GoBack();
    }

    private void Summary_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Report == null) return;
        var window = (MainWindow)Window.GetWindow(this)!;
        window.NavigateTo(new SummaryView(ViewModel.Report));
    }
}

public class PauseTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => 
        value is bool b && b ? "Resume" : "Pause";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => 
        throw new NotImplementedException();
}
