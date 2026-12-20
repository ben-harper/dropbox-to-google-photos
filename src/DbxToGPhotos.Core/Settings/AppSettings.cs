using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbxToGPhotos.Core.Settings;

/// <summary>Well-known local folders.</summary>
public static class AppPaths
{
    public static string Root { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DbxToGPhotos");

    public static string Logs => Ensure(Path.Combine(Root, "logs"));
    public static string Temp => Ensure(Path.Combine(Root, "temp"));
    public static string Database => Path.Combine(Ensure(Root), "state.db");
    public static string SettingsFile => Path.Combine(Ensure(Root), "settings.json");
    public static string ScanCacheFile => Path.Combine(Ensure(Root), "scan-cache.json");
    public static string GoogleTokenFolder => Ensure(Path.Combine(Root, "google-token"));

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}

/// <summary>Encrypts small secrets with Windows DPAPI (current user only).</summary>
public static class Secrets
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DbxToGPhotos.v1");

    public static string? Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return null;
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(bytes);
    }

    public static string? Unprotect(string? cipher)
    {
        if (string.IsNullOrEmpty(cipher)) return null;
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(cipher), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>User settings, persisted to %LOCALAPPDATA%\DbxToGPhotos\settings.json. Secrets are DPAPI-encrypted.</summary>
public sealed class AppSettings
{
    public string DropboxAppKey { get; set; } = "";
    public string GoogleClientId { get; set; } = "";

    [JsonPropertyName("GoogleClientSecret")]
    public string? GoogleClientSecretProtected { get; set; }

    [JsonPropertyName("DropboxRefreshToken")]
    public string? DropboxRefreshTokenProtected { get; set; }

    public string CameraUploadsPath { get; set; } = "/Camera Uploads";
    public string YearAlbumFormat { get; set; } = "{year}";
    public int Parallelism { get; set; } = 3;
    public bool SkipAlreadyMigrated { get; set; } = true;
    public bool SetFallbackDateFromFolderYear { get; set; } = true;
    public string FallbackDateCutoff { get; set; } = "";

    [JsonIgnore]
    public string? GoogleClientSecret
    {
        get => Secrets.Unprotect(GoogleClientSecretProtected);
        set => GoogleClientSecretProtected = Secrets.Protect(value);
    }

    [JsonIgnore]
    public string? DropboxRefreshToken
    {
        get => Secrets.Unprotect(DropboxRefreshTokenProtected);
        set => DropboxRefreshTokenProtected = Secrets.Protect(value);
    }

    [JsonIgnore]
    public bool HasApiKeys =>
        !string.IsNullOrWhiteSpace(DropboxAppKey) &&
        !string.IsNullOrWhiteSpace(GoogleClientId) &&
        !string.IsNullOrWhiteSpace(GoogleClientSecret);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), JsonOptions) ?? new();
        }
        catch
        {
            // Corrupt settings: start fresh rather than crash.
        }
        return new AppSettings();
    }

    public void Save() => File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this, JsonOptions));
}
