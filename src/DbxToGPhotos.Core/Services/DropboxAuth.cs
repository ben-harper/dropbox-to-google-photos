using System.Diagnostics;
using System.Net;
using System.Text;
using Dropbox.Api;

namespace DbxToGPhotos.Core.Services;

/// <summary>
/// Browser-based Dropbox sign-in using OAuth 2 PKCE with a loopback redirect (no app secret needed).
/// The redirect URI <see cref="RedirectUri"/> must be added to the Dropbox app's settings.
/// </summary>
public static class DropboxAuth
{
    public const string RedirectUri = "http://127.0.0.1:53682/dropbox-auth/";

    public static readonly string[] Scopes =
    [
        "account_info.read",
        "files.metadata.read",
        "files.content.read",
        "files.content.write",
    ];

    /// <summary>Opens the browser for sign-in and returns a long-lived refresh token.</summary>
    public static async Task<string> SignInAsync(string appKey, CancellationToken ct)
    {
        var verifier = DropboxOAuth2Helper.GeneratePKCECodeVerifier();
        var challenge = DropboxOAuth2Helper.GeneratePKCECodeChallenge(verifier);
        var state = Guid.NewGuid().ToString("N");

        var authorizeUri = DropboxOAuth2Helper.GetAuthorizeUri(
            OAuthResponseType.Code, appKey, RedirectUri, state: state,
            tokenAccessType: TokenAccessType.Offline, scopeList: Scopes,
            includeGrantedScopes: IncludeGrantedScopes.None, codeChallenge: challenge);

        using var listener = new HttpListener();
        listener.Prefixes.Add(RedirectUri);
        listener.Start();

        Process.Start(new ProcessStartInfo(authorizeUri.ToString()) { UseShellExecute = true });

        using var reg = ct.Register(() => { try { listener.Stop(); } catch { /* ignore */ } });
        HttpListenerContext context;
        try
        {
            context = await listener.GetContextAsync().ConfigureAwait(false);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }

        var query = context.Request.QueryString;
        var code = query["code"];
        var error = query["error_description"] ?? query["error"];
        var ok = code is not null && query["state"] == state;

        await RespondAsync(context.Response, ok
            ? "Dropbox connected. You can close this tab and return to the app."
            : $"Dropbox sign-in failed: {WebUtility.HtmlEncode(error ?? "unknown error")}").ConfigureAwait(false);

        if (!ok) throw new InvalidOperationException($"Dropbox sign-in failed: {error ?? "state mismatch"}");

        var response = await DropboxOAuth2Helper.ProcessCodeFlowAsync(
            code!, appKey, appSecret: null, redirectUri: RedirectUri, codeVerifier: verifier).ConfigureAwait(false);

        return response.RefreshToken ?? throw new InvalidOperationException("Dropbox did not return a refresh token.");
    }

    internal static async Task RespondAsync(HttpListenerResponse response, string message)
    {
        var html = $"<html><body style='font-family:Segoe UI;padding:40px'><h2>{message}</h2></body></html>";
        var bytes = Encoding.UTF8.GetBytes(html);
        response.ContentType = "text/html; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.OutputStream.Close();
    }
}
