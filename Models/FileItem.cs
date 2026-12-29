namespace MultiConverter.Models;

public enum MediaType
{
    Unknown = 0,
    Image,
    Audio,
    Pdf,
    Document
}

public enum ConversionStatus
{
    Pending = 0,
    Converting,
    Done,
    Failed
}

public static class FormatCatalog
{
    public static readonly string[] ImageOutputFormats =
    [
        "JPG", "PNG", "WEBP", "BMP", "GIF", "TIFF", "ICO", "AVIF"
    ];

    public static readonly string[] AudioOutputFormats =
    [
        "MP3", "WAV", "FLAC", "OGG", "M4A", "AAC", "OPUS", "WMA"
    ];

    public static readonly string[] PdfOutputFormats =
    [
        "JPG", "PNG", "WEBP"
    ];

    public static readonly string[] DocumentOutputFormats =
    [
        "HWP", "DOCX", "HWPX"
    ];

    public static string[] GetOutputFormats(MediaType type) => type switch
    {
        MediaType.Image => ImageOutputFormats,
        MediaType.Audio => AudioOutputFormats,
        MediaType.Pdf => PdfOutputFormats,
        MediaType.Document => DocumentOutputFormats,
        _ => []
    };
}

public sealed class FileItem
{
    public Guid Id { get; } = Guid.NewGuid();
    public required string FullPath { get; init; }
    public required string FileName { get; init; }
    public required string SourceExtension { get; init; }
    public long FileSizeBytes { get; init; }
    public MediaType MediaType { get; init; }
    public string TargetFormat { get; set; } = string.Empty;
    public ConversionStatus Status { get; set; } = ConversionStatus.Pending;
    public string StatusMessage { get; set; } = "대기";
    public string? OutputPath { get; set; }
}

public sealed record ConversionResult(bool Success, string? OutputPath, string? ErrorMessage, int OutputCount = 1);
