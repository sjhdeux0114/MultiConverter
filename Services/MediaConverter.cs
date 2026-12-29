using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using MultiConverter.Models;

namespace MultiConverter.Services;

public static class MediaConverter
{
    public static string? FindFfmpegPath()
    {
        // 1. Alongside MultiConverter.exe
        string local = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(local)) return local;

        // 2. Search PATH
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch
                {
                    // Ignore malformed PATH entries
                }
            }
        }

        return null;
    }

    public static async Task<ConversionResult> ConvertAsync(
        FileItem item,
        string? customOutputDir,
        CancellationToken ct,
        BatchRenameOptions? renameOptions = null,
        int batchIndex = 0)
    {
        if (string.IsNullOrWhiteSpace(item.TargetFormat))
            return new ConversionResult(false, null, "변환 포맷이 지정되지 않았습니다");

        string targetFmt = item.TargetFormat.Trim().ToUpperInvariant();
        if (item.MediaType == MediaType.Pdf)
        {
            return await PdfService.ConvertPdfToImagesAsync(
                item.FullPath,
                customOutputDir,
                targetFmt,
                renameOptions,
                batchIndex,
                ct);
        }

        string outPath = BuildUniqueOutputPath(item.FullPath, customOutputDir, targetFmt, renameOptions, batchIndex);
        string? ffmpeg = FindFfmpegPath();

        if (item.MediaType == MediaType.Image)
        {
            bool preferNative = targetFmt is "PNG" or "JPG" or "JPEG" or "BMP" or "GIF" or "TIFF" or "ICO";
            if (preferNative)
            {
                var nativeRes = await Task.Run(() => ConvertImageNative(item.FullPath, outPath, targetFmt), ct);
                if (nativeRes.Success)
                    return nativeRes;

                // Fallback to FFmpeg for formats GDI+ cannot decode (WEBP, HEIC, AVIF, TGA, PSD...)
                if (!string.IsNullOrEmpty(ffmpeg))
                {
                    TryDelete(outPath);
                    return await ConvertImageFfmpegAsync(ffmpeg, item.FullPath, outPath, targetFmt, ct);
                }

                return nativeRes;
            }

            if (string.IsNullOrEmpty(ffmpeg))
                return new ConversionResult(false, null, $"{targetFmt} 변환에는 ffmpeg.exe가 필요합니다");

            return await ConvertImageFfmpegAsync(ffmpeg, item.FullPath, outPath, targetFmt, ct);
        }

        if (item.MediaType == MediaType.Audio)
        {
            if (string.IsNullOrEmpty(ffmpeg))
                return new ConversionResult(false, null, "사운드 변환에는 ffmpeg.exe가 필요합니다 (PATH 또는 실행 폴더)");

            return await ConvertAudioFfmpegAsync(ffmpeg, item.FullPath, outPath, targetFmt, ct);
        }

        if (item.MediaType == MediaType.Document)
        {
            return await DocumentConverter.ConvertDocumentAsync(item.FullPath, item.SourceExtension, outPath, targetFmt, ct);
        }

        return new ConversionResult(false, null, "지원하지 않는 파일 형식입니다");
    }

    private static string BuildUniqueOutputPath(
        string srcPath,
        string? customOutDir,
        string targetFmtUpper,
        BatchRenameOptions? renameOptions,
        int batchIndex)
    {
        string dir = string.IsNullOrWhiteSpace(customOutDir)
            ? (Path.GetDirectoryName(srcPath) ?? ".")
            : customOutDir.TrimEnd('\\', '/');

        Directory.CreateDirectory(dir);

        string originalStem = Path.GetFileNameWithoutExtension(srcPath);
        string stem = FileNameTransformer.TransformStem(originalStem, renameOptions, batchIndex);
        string ext = targetFmtUpper.ToLowerInvariant();

        return BuildUniqueOutputPathForStem(dir, stem, ext);
    }

    internal static string BuildUniqueOutputPathForStem(string dir, string stem, string ext)
    {
        string candidate = Path.Combine(dir, $"{stem}.{ext}");
        if (!File.Exists(candidate)) return candidate;

        candidate = Path.Combine(dir, $"{stem}_converted.{ext}");
        if (!File.Exists(candidate)) return candidate;

        for (int i = 2; i < 10000; i++)
        {
            candidate = Path.Combine(dir, $"{stem}_converted ({i}).{ext}");
            if (!File.Exists(candidate)) return candidate;
        }

        return Path.Combine(dir, $"{stem}_{Guid.NewGuid():N}.{ext}");
    }

    private static ConversionResult ConvertImageNative(string srcPath, string outPath, string targetFmt)
    {
        try
        {
            using var srcImg = Image.FromFile(srcPath);

            if (targetFmt == "ICO")
            {
                SaveAsPngIco(srcImg, outPath);
                return new ConversionResult(true, outPath, null);
            }

            if (targetFmt is "JPG" or "JPEG")
            {
                using var flattened = FlattenToWhite(srcImg);
                var jpegCodec = ImageCodecInfo.GetImageEncoders()
                    .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
                if (jpegCodec is not null)
                {
                    using var ep = new EncoderParameters(1);
                    ep.Param[0] = new EncoderParameter(Encoder.Quality, 92L);
                    flattened.Save(outPath, jpegCodec, ep);
                }
                else
                {
                    flattened.Save(outPath, ImageFormat.Jpeg);
                }
                return new ConversionResult(true, outPath, null);
            }

            if (targetFmt == "BMP")
            {
                using var flattened = FlattenToWhite(srcImg);
                flattened.Save(outPath, ImageFormat.Bmp);
                return new ConversionResult(true, outPath, null);
            }

            ImageFormat fmt = targetFmt switch
            {
                "PNG" => ImageFormat.Png,
                "GIF" => ImageFormat.Gif,
                "TIFF" => ImageFormat.Tiff,
                _ => throw new NotSupportedException($"미지원 포맷: {targetFmt}")
            };

            srcImg.Save(outPath, fmt);
            return new ConversionResult(true, outPath, null);
        }
        catch (Exception ex)
        {
            TryDelete(outPath);
            return new ConversionResult(false, null, $"네이티브 디코딩 불가 ({ex.Message})");
        }
    }

    private static Bitmap FlattenToWhite(Image src)
    {
        var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
        bmp.SetResolution(src.HorizontalResolution, src.VerticalResolution);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(src, 0, 0, src.Width, src.Height);
        return bmp;
    }

    // Modern Vista+ PNG-compressed ICO (preserves 32-bit alpha, auto-scales to max 256x256)
    private static void SaveAsPngIco(Image src, string outPath)
    {
        int dstW = src.Width;
        int dstH = src.Height;
        if (dstW > 256 || dstH > 256)
        {
            double scale = Math.Min(256.0 / dstW, 256.0 / dstH);
            dstW = Math.Max(1, (int)Math.Round(dstW * scale));
            dstH = Math.Max(1, (int)Math.Round(dstH * scale));
        }

        using var resized = new Bitmap(dstW, dstH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(resized))
        {
            g.Clear(Color.Transparent);
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.DrawImage(src, 0, 0, dstW, dstH);
        }

        using var pngStream = new MemoryStream();
        resized.Save(pngStream, ImageFormat.Png);
        byte[] pngBytes = pngStream.ToArray();

        using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs);
        // ICONDIR
        bw.Write((ushort)0); // reserved
        bw.Write((ushort)1); // type = icon
        bw.Write((ushort)1); // image count
        // ICONDIRENTRY
        bw.Write((byte)(dstW >= 256 ? 0 : dstW));
        bw.Write((byte)(dstH >= 256 ? 0 : dstH));
        bw.Write((byte)0); // color count
        bw.Write((byte)0); // reserved
        bw.Write((ushort)1); // planes
        bw.Write((ushort)32); // bit count
        bw.Write((uint)pngBytes.Length);
        bw.Write((uint)(6 + 16)); // offset to PNG payload
        // Payload
        bw.Write(pngBytes);
    }

    internal static Task<ConversionResult> ConvertImageFileWithFfmpegAsync(
        string ffmpegPath,
        string srcPath,
        string outPath,
        string targetFmt,
        CancellationToken ct) => ConvertImageFfmpegAsync(ffmpegPath, srcPath, outPath, targetFmt, ct);

    private static Task<ConversionResult> ConvertImageFfmpegAsync(
        string ffmpegPath,
        string srcPath,
        string outPath,
        string targetFmt,
        CancellationToken ct)
    {
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-i", srcPath, "-frames:v", "1" };

        switch (targetFmt)
        {
            case "JPG":
            case "JPEG":
                args.AddRange(["-q:v", "2"]);
                break;
            case "WEBP":
                args.AddRange(["-c:v", "libwebp", "-quality", "85"]);
                break;
            case "AVIF":
                args.AddRange(["-c:v", "libaom-av1", "-still-picture", "1", "-crf", "30"]);
                break;
            case "ICO":
                args.AddRange(["-vf", "scale='min(256,iw)':'min(256,ih)':force_original_aspect_ratio=decrease"]);
                break;
        }

        args.Add(outPath);
        return RunFfmpegAsync(ffmpegPath, args, outPath, ct);
    }

    private static Task<ConversionResult> ConvertAudioFfmpegAsync(
        string ffmpegPath,
        string srcPath,
        string outPath,
        string targetFmt,
        CancellationToken ct)
    {
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-i", srcPath, "-vn" };

        switch (targetFmt)
        {
            case "MP3":
                args.AddRange(["-c:a", "libmp3lame", "-q:a", "2"]);
                break;
            case "WAV":
                args.AddRange(["-c:a", "pcm_s16le"]);
                break;
            case "FLAC":
                args.AddRange(["-c:a", "flac"]);
                break;
            case "OGG":
                args.AddRange(["-c:a", "libvorbis", "-q:a", "5"]);
                break;
            case "M4A":
                args.AddRange(["-c:a", "aac", "-b:a", "192k"]);
                break;
            case "AAC":
                args.AddRange(["-c:a", "aac", "-b:a", "192k", "-f", "adts"]);
                break;
            case "OPUS":
                args.AddRange(["-c:a", "libopus", "-b:a", "128k"]);
                break;
            case "WMA":
                args.AddRange(["-c:a", "wmav2", "-b:a", "192k"]);
                break;
        }

        args.Add(outPath);
        return RunFfmpegAsync(ffmpegPath, args, outPath, ct);
    }

    private static async Task<ConversionResult> RunFfmpegAsync(
        string ffmpegPath,
        IEnumerable<string> arguments,
        string outPath,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };

        foreach (string arg in arguments)
            psi.ArgumentList.Add(arg);

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start())
                return new ConversionResult(false, null, "FFmpeg 실행 실패");

            var stderrTask = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            string stderr = await stderrTask;

            if (proc.ExitCode != 0)
            {
                TryDelete(outPath);
                string lastLine = stderr
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .LastOrDefault() ?? "FFmpeg 변환 실패";
                if (lastLine.Length > 120) lastLine = lastLine[..120] + "...";
                return new ConversionResult(false, null, lastLine);
            }

            return new ConversionResult(true, outPath, null);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            TryDelete(outPath);
            return new ConversionResult(false, null, "사용자에 의해 중단됨");
        }
        catch (Exception ex)
        {
            TryDelete(outPath);
            return new ConversionResult(false, null, ex.Message);
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
