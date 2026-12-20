using System.Globalization;
using System.Text.RegularExpressions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.QuickTime;
using DbxToGPhotos.Core.Models;

namespace DbxToGPhotos.Core.Metadata;

/// <summary>Reads the "date taken" embedded in a photo/video file.</summary>
public interface IMediaDateReader
{
    /// <summary>Returns the embedded capture date, or null if none could be read.</summary>
    DateTime? ReadTakenDate(string localFilePath);
}

/// <summary>EXIF / QuickTime date reader using MetadataExtractor (JPEG, HEIC, PNG, TIFF, RAW, MOV, MP4...).</summary>
public sealed class ExifDateReader : IMediaDateReader
{
    public DateTime? ReadTakenDate(string localFilePath)
    {
        try
        {
            var dirs = ImageMetadataReader.ReadMetadata(localFilePath);

            foreach (var d in dirs.OfType<ExifSubIfdDirectory>())
            {
                if (d.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var dt) && DateResolver.IsPlausible(dt)) return dt;
                if (d.TryGetDateTime(ExifDirectoryBase.TagDateTimeDigitized, out dt) && DateResolver.IsPlausible(dt)) return dt;
            }
            foreach (var d in dirs.OfType<ExifIfd0Directory>())
            {
                if (d.TryGetDateTime(ExifDirectoryBase.TagDateTime, out var dt) && DateResolver.IsPlausible(dt)) return dt;
            }
            foreach (var d in dirs.OfType<QuickTimeMovieHeaderDirectory>())
            {
                if (d.TryGetDateTime(QuickTimeMovieHeaderDirectory.TagCreated, out var dt) && DateResolver.IsPlausible(dt)) return dt;
            }
        }
        catch
        {
            // Unreadable or unknown format: fall back to other date sources.
        }
        return null;
    }
}

/// <summary>Works out the date a photo was taken: EXIF, then the date in the filename, then Dropbox's modified date.</summary>
public static partial class DateResolver
{
    public static bool IsPlausible(DateTime dt) => dt.Year >= 1971 && dt <= DateTime.Now.AddDays(2);

    /// <summary>
    /// Resolve the capture date. <paramref name="exifDate"/> may be null (e.g. dry-run, where the file is not downloaded).
    /// </summary>
    public static (DateTime Date, string Source) Resolve(DropboxFile file, DateTime? exifDate)
    {
        if (exifDate is { } e && IsPlausible(e)) return (e, "EXIF");
        if (FromFileName(file.Name) is { } f) return (f, "file name");
        if (IsPlausible(file.ClientModified)) return (file.ClientModified, "modified date");
        return (file.ServerModified, "Dropbox upload date");
    }

    /// <summary>
    /// Parses dates from common camera file names:
    /// Dropbox Camera Uploads ("2019-05-03 12.34.56.jpg"), Android/iOS ("IMG_20190503_123456.jpg", "PXL_20190503...").
    /// </summary>
    public static DateTime? FromFileName(string name)
    {
        var m = DashedDate().Match(name);
        if (!m.Success) m = CompactDate().Match(name);
        if (!m.Success) return null;

        var text = $"{m.Groups["y"].Value}-{m.Groups["m"].Value}-{m.Groups["d"].Value}";
        if (DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) && IsPlausible(dt))
            return dt;
        return null;
    }

    /// <summary>
    /// Extracts a plausible 4-digit year from an album title or Dropbox folder path (walking innermost folder outward),
    /// e.g. "/Photos/2017/Birthday" → 2017, "/Vacation 2017" → 2017.
    /// </summary>
    public static int? YearFromPath(string? folderPath, string? albumTitle = null)
    {
        if (!string.IsNullOrWhiteSpace(albumTitle) && TryExtractYear(albumTitle) is { } albumYear)
            return albumYear;

        if (string.IsNullOrWhiteSpace(folderPath)) return null;
        var segments = folderPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = segments.Length - 1; i >= 0; i--)
        {
            if (TryExtractYear(segments[i]) is { } segYear)
                return segYear;
        }
        return null;
    }

    /// <summary>Parses an optional user-configured cutoff date string (e.g. "2026-07-01").</summary>
    public static DateTime? TryParseCutoffDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.Trim();
        if (DateTime.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso))
            return iso.Date;
        if (DateTime.TryParse(trimmed, CultureInfo.CurrentCulture, DateTimeStyles.None, out var local))
            return local.Date;
        return null;
    }

    /// <summary>
    /// Computes a fallback EXIF capture date for a photo that has no embedded EXIF date:
    /// <list type="bullet">
    /// <item>When <paramref name="cutoffDate"/> is set and Dropbox's <c>ClientModified</c> is on or before the cutoff,
    /// the organic file date (or earlier filename date) is preserved.</item>
    /// <item>When <c>ClientModified</c> is after the cutoff (untrusted copy/upload date), falls back to a matching filename date
    /// or Jan 1 (12:00:00) of the year found in the folder/album path.</item>
    /// <item>When <paramref name="cutoffDate"/> is not set, uses filename date or <c>ClientModified</c> if its year matches
    /// the folder year, otherwise Jan 1 (12:00:00) of the folder year.</item>
    /// </list>
    /// </summary>
    public static (DateTime Date, string Source)? ResolveFallbackExifDate(
        DropboxFile file, string? folderPath, string? albumTitle = null, DateTime? cutoffDate = null)
    {
        var folderYear = YearFromPath(folderPath, albumTitle);
        var fnDate = FromFileName(file.Name);
        var hasPlausibleModified = IsPlausible(file.ClientModified);

        if (cutoffDate is { } cutoff)
        {
            var modifiedTrusted = hasPlausibleModified && file.ClientModified.Date <= cutoff.Date;
            if (modifiedTrusted)
            {
                if (fnDate is { } f && f.Date <= cutoff.Date)
                    return (new DateTime(f.Year, f.Month, f.Day, 12, 0, 0), "file name");
                return (file.ClientModified, "file modified date");
            }

            // File modified date is after the cutoff (untrusted): prefer filename date or folder/album year.
            if (fnDate is { } fAfter && (folderYear is null ? fAfter.Date <= cutoff.Date : fAfter.Year == folderYear.Value))
                return (new DateTime(fAfter.Year, fAfter.Month, fAfter.Day, 12, 0, 0), "file name");

            if (folderYear is { } y)
                return (new DateTime(y, 1, 1, 12, 0, 0), "folder year");

            return null;
        }

        // No cutoff configured.
        if (folderYear is null)
        {
            if (fnDate is { } fNoFolder)
                return (new DateTime(fNoFolder.Year, fNoFolder.Month, fNoFolder.Day, 12, 0, 0), "file name");
            return null;
        }

        if (fnDate is { } fInYear && fInYear.Year == folderYear.Value)
            return (new DateTime(fInYear.Year, fInYear.Month, fInYear.Day, 12, 0, 0), "file name");

        if (hasPlausibleModified && file.ClientModified.Year == folderYear.Value)
            return (file.ClientModified, "file modified date");

        return (new DateTime(folderYear.Value, 1, 1, 12, 0, 0), "folder year");
    }

    private static int? TryExtractYear(string text)
    {
        var maxYear = DateTime.Now.Year + 1;
        // Prefer the last plausible year in the segment (e.g. "2017-2018" or "Trip 2017").
        int? found = null;
        foreach (Match m in FolderYearRegex().Matches(text))
        {
            if (int.TryParse(m.Groups["y"].Value, out var y) && y >= 1971 && y <= maxYear)
                found = y;
        }
        return found;
    }

    [GeneratedRegex(@"(?<!\d)(?<y>(19|20)\d{2})-(?<m>0[1-9]|1[0-2])-(?<d>0[1-9]|[12]\d|3[01])(?!\d)")]
    private static partial Regex DashedDate();

    [GeneratedRegex(@"(?<!\d)(?<y>(19|20)\d{2})(?<m>0[1-9]|1[0-2])(?<d>0[1-9]|[12]\d|3[01])[_\-T ]?\d{0,6}(?!\d)")]
    private static partial Regex CompactDate();

    [GeneratedRegex(@"(?<!\d)(?<y>(19|20)\d{2})(?!\d)")]
    private static partial Regex FolderYearRegex();
}
