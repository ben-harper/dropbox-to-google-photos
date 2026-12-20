using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbxToGPhotos.Core.Services;
using DbxToGPhotos.Core.Settings;
using Serilog;

namespace DbxToGPhotos.App.ViewModels;

public partial class ConnectViewModel : ObservableObject
{
    private readonly AppSettings _settings;

    [ObservableProperty] private string _dropboxAppKey = "";
    [ObservableProperty] private string _googleClientId = "";
    [ObservableProperty] private string _googleClientSecret = "";
    
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsFullyConnected)), NotifyPropertyChangedFor(nameof(IsDropboxConnected))] private string _dropboxStatus = "Not connected";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsFullyConnected)), NotifyPropertyChangedFor(nameof(IsGoogleConnected))] private string _googleStatus = "Not connected";
    
    [ObservableProperty] private bool _isConnecting;
    [ObservableProperty] private string _errorMessage = "";

    public ConnectViewModel()
    {
        _settings = AppSettings.Load();
        DropboxAppKey = _settings.DropboxAppKey;
        GoogleClientId = _settings.GoogleClientId;
        GoogleClientSecret = _settings.GoogleClientSecret ?? "";
        
        CheckExistingConnectionAsync();
    }

    private async void CheckExistingConnectionAsync()
    {
        if (!_settings.HasApiKeys) return;

        IsConnecting = true;
        try
        {
            if (_settings.DropboxRefreshToken != null)
            {
                using var dbx = new DropboxService(_settings.DropboxRefreshToken, _settings.DropboxAppKey, Log.Logger);
                var act = await dbx.GetAccountAsync(CancellationToken.None);
                DropboxStatus = $"Connected: {act.Email}";
            }

            var gCreds = await GoogleAuth.TryLoadAsync(_settings.GoogleClientId, _settings.GoogleClientSecret!, CancellationToken.None);
            if (gCreds != null)
            {
                using var gp = new GooglePhotosService(gCreds, Log.Logger);
                var act = await gp.GetAccountAsync(CancellationToken.None);
                GoogleStatus = $"Connected: {act.Email}";
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to verify existing connections");
            ErrorMessage = "Could not verify existing connections. You may need to reconnect.";
        }
        finally
        {
            IsConnecting = false;
        }
    }

    [RelayCommand]
    private async Task ConnectDropboxAsync()
    {
        if (string.IsNullOrWhiteSpace(DropboxAppKey))
        {
            ErrorMessage = "Please enter your Dropbox App Key.";
            return;
        }

        IsConnecting = true;
        ErrorMessage = "";
        try
        {
            var token = await DropboxAuth.SignInAsync(DropboxAppKey, CancellationToken.None);
            _settings.DropboxAppKey = DropboxAppKey;
            _settings.DropboxRefreshToken = token;
            _settings.Save();

            using var dbx = new DropboxService(token, DropboxAppKey, Log.Logger);
            var act = await dbx.GetAccountAsync(CancellationToken.None);
            DropboxStatus = $"Connected: {act.Email}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Dropbox connect failed");
            ErrorMessage = $"Dropbox connect failed: {ex.Message}";
        }
        finally
        {
            IsConnecting = false;
        }
    }

    [RelayCommand]
    private async Task ConnectGoogleAsync()
    {
        if (string.IsNullOrWhiteSpace(GoogleClientId) || string.IsNullOrWhiteSpace(GoogleClientSecret))
        {
            ErrorMessage = "Please enter your Google Client ID and Secret.";
            return;
        }

        IsConnecting = true;
        ErrorMessage = "";
        try
        {
            // Clear any cached/expired token so clicking Connect always runs a fresh OAuth sign-in.
            await GoogleAuth.SignOutAsync();
            var creds = await GoogleAuth.SignInAsync(GoogleClientId, GoogleClientSecret, CancellationToken.None);
            _settings.GoogleClientId = GoogleClientId;
            _settings.GoogleClientSecret = GoogleClientSecret;
            _settings.Save();

            using var gp = new GooglePhotosService(creds, Log.Logger);
            var act = await gp.GetAccountAsync(CancellationToken.None);
            GoogleStatus = $"Connected: {act.Email}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Google connect failed");
            ErrorMessage = $"Google connect failed: {ex.Message}";
        }
        finally
        {
            IsConnecting = false;
        }
    }

    [RelayCommand]
    private void DisconnectDropbox()
    {
        _settings.DropboxRefreshToken = null;
        _settings.Save();
        Core.Inventory.ScanCache.Clear();
        DropboxStatus = "Not connected";
        ErrorMessage = "";
    }

    [RelayCommand]
    private async Task DisconnectGoogleAsync()
    {
        await GoogleAuth.SignOutAsync();
        GoogleStatus = "Not connected";
        ErrorMessage = "";
    }

    public bool IsDropboxConnected => DropboxStatus.StartsWith("Connected");
    public bool IsGoogleConnected => GoogleStatus.StartsWith("Connected");
    public bool IsFullyConnected => IsDropboxConnected && IsGoogleConnected;
}
