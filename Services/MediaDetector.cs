using MultiConverter.Models;

namespace MultiConverter.Services;

public static class MediaDetector
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "PNG", "JPG", "JPEG", "JPE", "JFIF", "BMP", "DIB",
        "GIF", "TIF", "TIFF", "WEBP", "ICO", "HEIC", "HEIF",
        "AVIF", "TGA", "PSD", "PPM", "PGM", "PBM", "DDS",
        "JP2", "JXL", "QOI"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "MP3", "WAV", "WAVE", "FLAC", "OGG", "OGA", "M4A",
        "AAC", "WMA", "OPUS", "AIF", "AIFF", "AMR", "AC3",
        "MKA", "WEBA", "MP2", "WV", "APE", "CAF"
    };

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }

    public static (MediaType Type, string DetectedExt) Detect(string filePath)
    {
        string ext = Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant();
        if (!string.IsNullOrEmpty(ext))
        {
            if (ext == "PDF")
                return (MediaType.Pdf, "PDF");
            if (ext is "HWPX" or "HWP" or "DOCX")
                return (MediaType.Document, ext);
            if (ImageExtensions.Contains(ext))
                return (MediaType.Image, ext == "JPEG" ? "JPG" : ext);
            if (AudioExtensions.Contains(ext))
                return (MediaType.Audio, ext == "WAVE" ? "WAV" : ext);
        }

        return DetectByMagicBytes(filePath);
    }

    public static string PickDefaultTargetFormat(MediaType type, string sourceExt)
    {
        return type switch
        {
            MediaType.Image => sourceExt is "JPG" or "JPEG" ? "PNG" : "JPG",
            MediaType.Audio => sourceExt == "MP3" ? "WAV" : "MP3",
            MediaType.Pdf => "JPG",
            MediaType.Document => sourceExt == "HWP" ? "DOCX" : "HWP",
            _ => string.Empty
        };
    }

    public static FileItem? InspectFile(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists) return null;

            var (type, ext) = Detect(filePath);
            if (type == MediaType.Unknown) return null;

            return new FileItem
            {
                FullPath = info.FullName,
                FileName = info.Name,
                SourceExtension = ext,
                FileSizeBytes = info.Length,
                MediaType = type,
                TargetFormat = PickDefaultTargetFormat(type, ext),
                Status = ConversionStatus.Pending,
                StatusMessage = "대기"
            };
        }
        catch
        {
            return null;
        }
    }

    private static (MediaType Type, string Ext) DetectByMagicBytes(string filePath)
    {
        try
        {
            Span<byte> buf = stackalloc byte[32];
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int read = fs.Read(buf);
            if (read < 4) return (MediaType.Unknown, string.Empty);

            // PDF (%PDF-)
            if (read >= 5 && buf[0] == '%' && buf[1] == 'P' && buf[2] == 'D' && buf[3] == 'F' && buf[4] == '-')
                return (MediaType.Pdf, "PDF");
            // PNG
            if (read >= 8 && buf[0] == 0x89 && buf[1] == 0x50 && buf[2] == 0x4E && buf[3] == 0x47)
                return (MediaType.Image, "PNG");
            // JPEG
            if (buf[0] == 0xFF && buf[1] == 0xD8 && buf[2] == 0xFF)
                return (MediaType.Image, "JPG");
            // GIF
            if (read >= 6 && buf[0] == 'G' && buf[1] == 'I' && buf[2] == 'F' && buf[3] == '8')
                return (MediaType.Image, "GIF");
            // BMP
            if (buf[0] == 'B' && buf[1] == 'M')
                return (MediaType.Image, "BMP");
            // TIFF
            if ((buf[0] == 'I' && buf[1] == 'I' && buf[2] == 42 && buf[3] == 0) ||
                (buf[0] == 'M' && buf[1] == 'M' && buf[2] == 0 && buf[3] == 42))
                return (MediaType.Image, "TIFF");
            // ICO
            if (buf[0] == 0x00 && buf[1] == 0x00 && buf[2] == 0x01 && buf[3] == 0x00)
                return (MediaType.Image, "ICO");
            // RIFF (WEBP / WAV)
            if (read >= 12 && buf[0] == 'R' && buf[1] == 'I' && buf[2] == 'F' && buf[3] == 'F')
            {
                if (buf[8] == 'W' && buf[9] == 'E' && buf[10] == 'B' && buf[11] == 'P')
                    return (MediaType.Image, "WEBP");
                if (buf[8] == 'W' && buf[9] == 'A' && buf[10] == 'V' && buf[11] == 'E')
                    return (MediaType.Audio, "WAV");
            }
            // FLAC
            if (buf[0] == 'f' && buf[1] == 'L' && buf[2] == 'a' && buf[3] == 'C')
                return (MediaType.Audio, "FLAC");
            // OGG
            if (buf[0] == 'O' && buf[1] == 'g' && buf[2] == 'g' && buf[3] == 'S')
                return (MediaType.Audio, "OGG");
            // MP3
            if ((buf[0] == 'I' && buf[1] == 'D' && buf[2] == '3') ||
                (buf[0] == 0xFF && (buf[1] == 0xFB || buf[1] == 0xF3 || buf[1] == 0xF2)))
                return (MediaType.Audio, "MP3");
            // AIFF
            if (read >= 12 && buf[0] == 'F' && buf[1] == 'O' && buf[2] == 'R' && buf[3] == 'M' &&
                buf[8] == 'A' && buf[9] == 'I' && buf[10] == 'F')
                return (MediaType.Audio, "AIFF");
            // ISO BMFF (AVIF / HEIC / M4A)
            if (read >= 12 && buf[4] == 'f' && buf[5] == 't' && buf[6] == 'y' && buf[7] == 'p')
            {
                string brand = System.Text.Encoding.ASCII.GetString(buf.Slice(8, 4));
                if (brand is "avif" or "avis") return (MediaType.Image, "AVIF");
                if (brand is "heic" or "heix" or "mif1" or "msf1") return (MediaType.Image, "HEIC");
                if (brand is "M4A " or "M4B ") return (MediaType.Audio, "M4A");
            }
        }
        catch
        {
            // Ignore unreadable files
        }

        return (MediaType.Unknown, string.Empty);
    }
}
