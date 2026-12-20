using System.Text.RegularExpressions;

namespace DbxToGPhotos.Core.Naming;

/// <summary>
/// Decides which Google Photos album a Dropbox file belongs in.
/// <list type="bullet">
/// <item>File directly in the Camera Uploads folder (or the Dropbox root) → year album, e.g. "2019".</item>
/// <item>Folder name is a year → the year itself, e.g. <c>/Photos/2019/img.jpg</c> → "2019".</item>
/// <item>Parent folder is a year → "{folder} {year}", e.g. <c>/Camera Uploads/2021/Vacation</c> → "Vacation 2021".</item>
/// <item>Otherwise → the folder name as-is, e.g. <c>/Camera Uploads/Screenshots</c> → "Screenshots".</item>
/// </list>
/// </summary>
public sealed partial class AlbumNamer
{
    public const string YearToken = "{year}";
    public const int MaxAlbumTitleLength = 500;

    private readonly string _cameraUploadsPath;
    private readonly string _yearAlbumFormat;
    private readonly int _maxYear;

    /// <param name="cameraUploadsPath">Dropbox path of the camera uploads folder (default "/Camera Uploads").</param>
    /// <param name="yearAlbumFormat">Format for year albums; must contain "{year}" (e.g. "{year}" or "Camera Uploads {year}").</param>
    /// <param name="maxYear">Largest number treated as a year (defaults to next year).</param>
    public AlbumNamer(string cameraUploadsPath = "/Camera Uploads", string yearAlbumFormat = YearToken, int? maxYear = null)
    {
        _cameraUploadsPath = NormalizeFolder(cameraUploadsPath);
        _yearAlbumFormat = string.IsNullOrWhiteSpace(yearAlbumFormat) || !yearAlbumFormat.Contains(YearToken)
            ? YearToken
            : yearAlbumFormat.Trim();
        _maxYear = maxYear ?? DateTime.Now.Year + 1;
    }

    /// <summary>True if files directly in this folder are grouped by year (Camera Uploads root or Dropbox root).</summary>
    public bool UsesYearAlbums(string folderPath)
    {
        var folder = NormalizeFolder(folderPath);
        return folder.Length == 0 || string.Equals(folder, _cameraUploadsPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Album title for files whose album depends only on their folder.
    /// Returns null if the folder uses year albums (call <see cref="YearAlbum"/> instead).
    /// </summary>
    public string? FolderAlbum(string folderPath)
    {
        if (UsesYearAlbums(folderPath)) return null;

        var parts = NormalizeFolder(folderPath).Split('/', StringSplitOptions.RemoveEmptyEntries);
        var name = parts[^1].Trim();
        if (IsYear(name)) return Truncate(name);

        if (parts.Length >= 2)
        {
            var parent = parts[^2].Trim();
            if (IsYear(parent)) return Truncate($"{name} {parent}");
        }
        return Truncate(name);
    }

    /// <summary>Year album title, e.g. "2019" or "Camera Uploads 2019".</summary>
    public string YearAlbum(int year) => Truncate(_yearAlbumFormat.Replace(YearToken, year.ToString()));

    /// <summary>Album title for a file in <paramref name="folderPath"/>, taken on <paramref name="takenDate"/>.</summary>
    public string AlbumFor(string folderPath, DateTime takenDate) =>
        FolderAlbum(folderPath) ?? YearAlbum(takenDate.Year);

    /// <summary>A name is a "year" if it is exactly four digits between 1900 and next year.</summary>
    public bool IsYear(string name) =>
        YearRegex().IsMatch(name) && int.TryParse(name, out var y) && y >= 1900 && y <= _maxYear;

    /// <summary>Title for the Nth overflow album once Google's 20,000 items-per-album limit is hit.</summary>
    public static string OverflowTitle(string baseTitle, int index) =>
        index <= 1 ? baseTitle : Truncate($"{baseTitle} ({index})");

    private static string NormalizeFolder(string path)
    {
        var p = (path ?? "").Replace('\\', '/').Trim();
        return p.Trim('/').Length == 0 ? "" : "/" + p.Trim('/');
    }

    private static string Truncate(string title) =>
        title.Length <= MaxAlbumTitleLength ? title : title[..MaxAlbumTitleLength];

    [GeneratedRegex(@"^\d{4}$")]
    private static partial Regex YearRegex();
}
