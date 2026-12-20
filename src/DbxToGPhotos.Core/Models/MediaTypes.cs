namespace DbxToGPhotos.Core.Models;

/// <summary>File-type rules for Google Photos uploads.</summary>
public static class MediaTypes
{
    /// <summary>Google Photos photo size limit (200 MB).</summary>
    public const ulong MaxPhotoBytes = 200UL * 1024 * 1024;

    /// <summary>Google Photos video size limit (20 GB).</summary>
    public const ulong MaxVideoBytes = 20UL * 1024 * 1024 * 1024;

    private static readonly Dictionary<string, string> PhotoMime = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jpg"] = "image/jpeg", ["jpeg"] = "image/jpeg", ["jpe"] = "image/jpeg",
        ["png"] = "image/png", ["gif"] = "image/gif", ["bmp"] = "image/bmp",
        ["heic"] = "image/heic", ["heif"] = "image/heif", ["avif"] = "image/avif",
        ["webp"] = "image/webp", ["tif"] = "image/tiff", ["tiff"] = "image/tiff",
        ["ico"] = "image/x-icon",
        // RAW formats: Google Photos accepts many of these. If one is rejected it is reported as failed.
        ["dng"] = "image/x-adobe-dng", ["cr2"] = "image/x-canon-cr2", ["cr3"] = "image/x-canon-cr3",
        ["nef"] = "image/x-nikon-nef", ["arw"] = "image/x-sony-arw", ["orf"] = "image/x-olympus-orf",
        ["rw2"] = "image/x-panasonic-rw2", ["raf"] = "image/x-fuji-raf", ["srw"] = "image/x-samsung-srw",
        ["pef"] = "image/x-pentax-pef",
    };

    private static readonly Dictionary<string, string> VideoMime = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mp4"] = "video/mp4", ["m4v"] = "video/x-m4v", ["mov"] = "video/quicktime",
        ["avi"] = "video/x-msvideo", ["wmv"] = "video/x-ms-wmv", ["asf"] = "video/x-ms-asf",
        ["mkv"] = "video/x-matroska", ["3gp"] = "video/3gpp", ["3g2"] = "video/3gpp2",
        ["mpg"] = "video/mpeg", ["mpeg"] = "video/mpeg", ["mts"] = "video/mp2t",
        ["m2ts"] = "video/mp2t", ["m2t"] = "video/mp2t", ["mod"] = "video/mpeg",
        ["tod"] = "video/mpeg", ["divx"] = "video/divx", ["mmv"] = "video/mmv",
    };

    private static readonly HashSet<string> RawExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "dng", "cr2", "cr3", "nef", "arw", "orf", "rw2", "raf", "srw", "pef",
    };

    /// <summary>Image-ish formats that Google Photos will refuse; listed so users know they were left behind.</summary>
    private static readonly HashSet<string> UnsupportedImage = new(StringComparer.OrdinalIgnoreCase)
    {
        "psd", "svg", "xcf", "ai", "eps", "jxl", "jp2", "pcx", "tga", "exr", "hdr", "x3f", "webm", "flv", "ogv",
    };

    public static string NormalizedExtension(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return string.IsNullOrEmpty(ext) ? "" : ext.TrimStart('.').ToLowerInvariant();
    }

    public static MediaKind Classify(string fileName)
    {
        var ext = NormalizedExtension(fileName);
        if (ext.Length == 0) return MediaKind.NotMedia;
        if (PhotoMime.ContainsKey(ext)) return MediaKind.Photo;
        if (VideoMime.ContainsKey(ext)) return MediaKind.Video;
        if (UnsupportedImage.Contains(ext)) return MediaKind.Unsupported;
        return MediaKind.NotMedia;
    }

    public static bool IsRaw(string fileName) => RawExtensions.Contains(NormalizedExtension(fileName));

    public static string MimeType(string fileName)
    {
        var ext = NormalizedExtension(fileName);
        if (PhotoMime.TryGetValue(ext, out var p)) return p;
        if (VideoMime.TryGetValue(ext, out var v)) return v;
        return "application/octet-stream";
    }

    /// <summary>Returns a reason string if the file can't be uploaded, otherwise null.</summary>
    public static string? SkipReason(DropboxFile file)
    {
        switch (file.Kind)
        {
            case MediaKind.NotMedia:
                return "Not a photo or video";
            case MediaKind.Unsupported:
                return $"Google Photos does not support .{file.Extension} files";
        }
        if (file.Size == 0) return "Empty (0-byte) file";
        if (file.Kind == MediaKind.Photo && file.Size > MaxPhotoBytes) return "Photo larger than Google's 200 MB limit";
        if (file.Kind == MediaKind.Video && file.Size > MaxVideoBytes) return "Video larger than Google's 20 GB limit";
        return null;
    }
}
