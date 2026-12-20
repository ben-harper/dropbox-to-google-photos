using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using ExifLibrary;

namespace DbxToGPhotos.Core.Metadata;

/// <summary>Losslessly writes an EXIF capture date into a local photo copy when no embedded date exists.</summary>
public interface IMediaDateWriter
{
    /// <summary>
    /// Attempts to losslessly embed <paramref name="takenDate"/> into <paramref name="localFilePath"/>.
    /// Returns true only if the metadata was written and verified readable; leaves the file untouched on failure or unsupported format.
    /// </summary>
    bool TryWriteTakenDate(string localFilePath, DateTime takenDate);
}

/// <summary>
/// Lossless EXIF date writer for JPEG/TIFF (via ExifLibrary) and PNG (via standard eXIf chunk).
/// Never re-encodes pixel data and verifies readability via <see cref="ExifDateReader"/> before replacing the file.
/// </summary>
public sealed class ExifDateWriter : IMediaDateWriter
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] Crc32Table = BuildCrc32Table();
    private readonly ExifDateReader _verifier = new();

    public bool TryWriteTakenDate(string localFilePath, DateTime takenDate)
    {
        var ext = Path.GetExtension(localFilePath).TrimStart('.').ToLowerInvariant();
        if (ext is not ("jpg" or "jpeg" or "jpe" or "tif" or "tiff" or "png"))
            return false;

        var staged = localFilePath + ".exif";
        try
        {
            var wrote = ext == "png"
                ? TryWritePngExif(localFilePath, staged, takenDate)
                : TryWriteExifLibrary(localFilePath, staged, takenDate);

            if (!wrote || !File.Exists(staged))
            {
                TryDelete(staged);
                return false;
            }

            // Confirm MetadataExtractor reads back the written date cleanly before swapping.
            var readBack = _verifier.ReadTakenDate(staged);
            if (readBack is null || readBack.Value.Year != takenDate.Year)
            {
                TryDelete(staged);
                return false;
            }

            File.Move(staged, localFilePath, overwrite: true);
            return true;
        }
        catch
        {
            TryDelete(staged);
            return false;
        }
    }

    private static bool TryWriteExifLibrary(string srcPath, string dstPath, DateTime takenDate)
    {
        var img = ImageFile.FromFile(srcPath);
        img.Properties.Set(ExifTag.DateTimeOriginal, takenDate);
        img.Properties.Set(ExifTag.DateTimeDigitized, takenDate);
        img.Properties.Set(ExifTag.DateTime, takenDate);
        img.Save(dstPath);
        return true;
    }

    /// <summary>Inserts a standard PNG eXIf chunk containing DateTime/DateTimeOriginal/DateTimeDigitized right after IHDR.</summary>
    private static bool TryWritePngExif(string srcPath, string dstPath, DateTime takenDate)
    {
        var src = File.ReadAllBytes(srcPath);
        if (src.Length < 33 || !src.AsSpan(0, 8).SequenceEqual(PngSignature))
            return false;

        // Walk chunks to find the end of IHDR and ensure no eXIf chunk already exists.
        var pos = 8;
        var insertAt = -1;
        while (pos + 12 <= src.Length)
        {
            var chunkLen = BinaryPrimitives.ReadUInt32BigEndian(src.AsSpan(pos, 4));
            var chunkType = Encoding.ASCII.GetString(src, pos + 4, 4);
            var nextPos = pos + 12 + (long)chunkLen;
            if (nextPos > src.Length) return false;

            if (chunkType == "IHDR" && insertAt < 0)
                insertAt = (int)nextPos;
            else if (chunkType == "eXIf")
                return false; // Already has an EXIF chunk; don't duplicate.

            pos = (int)nextPos;
            if (chunkType == "IEND") break;
        }

        if (insertAt < 0) return false;

        var tiff = BuildMinimalExifTiff(takenDate);
        var chunk = new byte[12 + tiff.Length];
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(0, 4), (uint)tiff.Length);
        Encoding.ASCII.GetBytes("eXIf", chunk.AsSpan(4, 4));
        tiff.CopyTo(chunk, 8);
        var crc = ComputeCrc32(chunk.AsSpan(4, 4 + tiff.Length));
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + tiff.Length, 4), crc);

        using var fs = new FileStream(dstPath, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(src, 0, insertAt);
        fs.Write(chunk, 0, chunk.Length);
        fs.Write(src, insertAt, src.Length - insertAt);
        return true;
    }

    /// <summary>Builds a minimal 88-byte big-endian TIFF EXIF block with DateTime, DateTimeOriginal, and DateTimeDigitized.</summary>
    private static byte[] BuildMinimalExifTiff(DateTime dt)
    {
        var dateStr = dt.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture) + '\0';
        var dateBytes = Encoding.ASCII.GetBytes(dateStr); // exactly 20 bytes

        var buf = new byte[88];
        // TIFF header: MM (big-endian), magic 42, IFD0 offset = 8
        buf[0] = (byte)'M';
        buf[1] = (byte)'M';
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2, 2), 42);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(4, 4), 8);

        // IFD0 at offset 8: 2 entries (DateTime 0x0132, ExifIFDPointer 0x8769)
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(8, 2), 2);
        WriteIfdEntry(buf.AsSpan(10, 12), tag: 0x0132, type: 2, count: 20, valueOrOffset: 38);
        WriteIfdEntry(buf.AsSpan(22, 12), tag: 0x8769, type: 4, count: 1, valueOrOffset: 58);
        // Next IFD offset = 0 (bytes 34..37)

        // Shared ASCII date string at offset 38..57
        dateBytes.CopyTo(buf, 38);

        // Exif SubIFD at offset 58: 2 entries (DateTimeOriginal 0x9003, DateTimeDigitized 0x9004)
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(58, 2), 2);
        WriteIfdEntry(buf.AsSpan(60, 12), tag: 0x9003, type: 2, count: 20, valueOrOffset: 38);
        WriteIfdEntry(buf.AsSpan(72, 12), tag: 0x9004, type: 2, count: 20, valueOrOffset: 38);
        // Next IFD offset = 0 (bytes 84..87)

        return buf;
    }

    private static void WriteIfdEntry(Span<byte> dst, ushort tag, ushort type, uint count, uint valueOrOffset)
    {
        BinaryPrimitives.WriteUInt16BigEndian(dst[..2], tag);
        BinaryPrimitives.WriteUInt16BigEndian(dst.Slice(2, 2), type);
        BinaryPrimitives.WriteUInt32BigEndian(dst.Slice(4, 4), count);
        BinaryPrimitives.WriteUInt32BigEndian(dst.Slice(8, 4), valueOrOffset);
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320U ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        var c = 0xFFFFFFFFU;
        foreach (var b in data)
            c = Crc32Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFU;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* ignore */ }
    }
}
