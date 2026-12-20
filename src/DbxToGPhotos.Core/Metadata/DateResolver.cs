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

    [GeneratedRegex(@"(?<!\d)(?<y>(19|20)\d{2})-(?<m>0[1-9]|1[0-2])-(?<d>0[1-9]|[12]\d|3[01])(?!\d)")]
    private static partial Regex DashedDate();

    [GeneratedRegex(@"(?<!\d)(?<y>(19|20)\d{2})(?<m>0[1-9]|1[0-2])(?<d>0[1-9]|[12]\d|3[01])[_\-T ]?\d{0,6}(?!\d)")]
    private static partial Regex CompactDate();
}
