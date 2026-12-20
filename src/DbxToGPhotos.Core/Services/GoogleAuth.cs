using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Json;
using Google.Apis.Util.Store;
using DbxToGPhotos.Core.Settings;

namespace DbxToGPhotos.Core.Services;

/// <summary>Google sign-in via the system browser (loopback redirect), with tokens cached encrypted on disk.</summary>
public static class GoogleAuth
{
    public static readonly string[] Scopes =
    [
        "https://www.googleapis.com/auth/photoslibrary.appendonly",
        "https://www.googleapis.com/auth/photoslibrary.readonly.appcreateddata",
        "https://www.googleapis.com/auth/photoslibrary.edit.appcreateddata",
        "openid",
        "email",
        "profile",
    ];

    private const string UserKey = "user";

    /// <summary>Signs in (opening the browser only if no valid cached token exists).</summary>
    public static Task<UserCredential> SignInAsync(string clientId, string clientSecret, CancellationToken ct) =>
        GoogleWebAuthorizationBroker.AuthorizeAsync(
            new ClientSecrets { ClientId = clientId, ClientSecret = clientSecret },
            Scopes, UserKey, ct, new ProtectedFileDataStore(AppPaths.GoogleTokenFolder), new LocalServerCodeReceiver());

    /// <summary>Returns the cached credential without opening a browser, or null if not signed in.</summary>
    public static async Task<UserCredential?> TryLoadAsync(string clientId, string clientSecret, CancellationToken ct)
    {
        var store = new ProtectedFileDataStore(AppPaths.GoogleTokenFolder);
        var flow = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = new ClientSecrets { ClientId = clientId, ClientSecret = clientSecret },
            Scopes = Scopes,
            DataStore = store,
        });
        var token = await flow.LoadTokenAsync(UserKey, ct);
        if (token?.RefreshToken is null) return null;
        return new UserCredential(flow, UserKey, token);
    }

    public static Task SignOutAsync() => new ProtectedFileDataStore(AppPaths.GoogleTokenFolder).ClearAsync();
}

/// <summary>Google token store that encrypts each entry with DPAPI.</summary>
internal sealed class ProtectedFileDataStore(string folder) : IDataStore
{
    private string PathFor<T>(string key) => System.IO.Path.Combine(folder, $"{typeof(T).Name}-{key}.bin");

    public Task StoreAsync<T>(string key, T value)
    {
        var json = NewtonsoftJsonSerializer.Instance.Serialize(value);
        File.WriteAllText(PathFor<T>(key), Secrets.Protect(json));
        return Task.CompletedTask;
    }

    public Task DeleteAsync<T>(string key)
    {
        var p = PathFor<T>(key);
        if (File.Exists(p)) File.Delete(p);
        return Task.CompletedTask;
    }

    public Task<T> GetAsync<T>(string key)
    {
        var p = PathFor<T>(key);
        if (!File.Exists(p)) return Task.FromResult(default(T)!);
        var json = Secrets.Unprotect(File.ReadAllText(p));
        return Task.FromResult(json is null ? default! : NewtonsoftJsonSerializer.Instance.Deserialize<T>(json));
    }

    public Task ClearAsync()
    {
        foreach (var f in Directory.GetFiles(folder, "*.bin")) File.Delete(f);
        return Task.CompletedTask;
    }
}
