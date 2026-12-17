using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;
using MultiConverter.Models;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace MultiConverter.Services;

public static class PdfService
{
    private const double RenderDpi = 200.0;
    private const uint MaxRenderDimension = 6000;

    /// <summary>
    /// Combines multiple image files into a single multi-page PDF 1.4 document.
    /// </summary>
    public static async Task<ConversionResult> CreatePdfFromImagesAsync(
        IReadOnlyList<string> imagePaths,
        string outputPdfPath,
        IProgress<(int Current, int Total, string FileName)>? progress,
        CancellationToken ct)
    {
        if (imagePaths.Count == 0)
            return new ConversionResult(false, null, "PDF로 합칠 이미지가 없습니다");

        string? outDir = Path.GetDirectoryName(outputPdfPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        string? ffmpeg = MediaConverter.FindFfmpegPath();
        var pages = new List<(byte[] JpegBytes, int PixelW, int PixelH, double WidthPt, double HeightPt)>(imagePaths.Count);

        try
        {
            for (int i = 0; i < imagePaths.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string imgPath = imagePaths[i];
                progress?.Report((i + 1, imagePaths.Count, Path.GetFileName(imgPath)));

                var encoded = await EncodeImageForPdfAsync(imgPath, ffmpeg, ct);
                pages.Add(encoded);
            }

            await Task.Run(() => WritePdfDocument(outputPdfPath, pages, ct), ct);
            return new ConversionResult(true, outputPdfPath, null, pages.Count);
        }
        catch (OperationCanceledException)
        {
            TryDelete(outputPdfPath);
            return new ConversionResult(false, null, "사용자에 의해 중단됨");
        }
        catch (Exception ex)
        {
            TryDelete(outputPdfPath);
            return new ConversionResult(false, null, ex.Message);
        }
    }

    /// <summary>
    /// Renders all pages of a PDF file into individual image files (JPG, PNG, or WEBP).
    /// </summary>
    public static async Task<ConversionResult> ConvertPdfToImagesAsync(
        string pdfPath,
        string? customOutputDir,
        string targetFmtUpper,
        BatchRenameOptions? renameOptions,
        int batchIndex,
        CancellationToken ct)
    {
        string dir = string.IsNullOrWhiteSpace(customOutputDir)
            ? (Path.GetDirectoryName(pdfPath) ?? ".")
            : customOutputDir.TrimEnd('\\', '/');
        Directory.CreateDirectory(dir);

        string? ffmpeg = MediaConverter.FindFfmpegPath();
        if (targetFmtUpper == "WEBP" && string.IsNullOrEmpty(ffmpeg))
            return new ConversionResult(false, null, "WEBP 변환에는 ffmpeg.exe가 필요합니다");

        var createdFiles = new List<string>();
        try
        {
            using var fileStream = new FileStream(pdfPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using IRandomAccessStream randomAccessStream = fileStream.AsRandomAccessStream();
            PdfDocument pdfDoc = await PdfDocument.LoadFromStreamAsync(randomAccessStream);

            uint pageCount = pdfDoc.PageCount;
            if (pageCount == 0)
                return new ConversionResult(false, null, "PDF에 페이지가 없습니다");

            string originalStem = Path.GetFileNameWithoutExtension(pdfPath);
            string ext = targetFmtUpper.ToLowerInvariant();
            bool hasNumberTag = renameOptions is not null
                && !string.IsNullOrEmpty(renameOptions.AppendPattern)
                && FileNameTransformer.HasNumberTag(renameOptions.AppendPattern);
            int pageDigits = Math.Max(2, pageCount.ToString(CultureInfo.InvariantCulture).Length);

            for (uint p = 0; p < pageCount; p++)
            {
                ct.ThrowIfCancellationRequested();

                using PdfPage page = pdfDoc.GetPage(p);
                double scale = RenderDpi / 96.0;
                uint destW = (uint)Math.Max(1, Math.Round(page.Size.Width * scale));
                uint destH = (uint)Math.Max(1, Math.Round(page.Size.Height * scale));
                if (destW > MaxRenderDimension || destH > MaxRenderDimension)
                {
                    double clamp = (double)MaxRenderDimension / Math.Max(destW, destH);
                    destW = (uint)Math.Max(1, Math.Round(destW * clamp));
                    destH = (uint)Math.Max(1, Math.Round(destH * clamp));
                }

                var renderOptions = new PdfPageRenderOptions
                {
                    DestinationWidth = destW,
                    DestinationHeight = destH,
                    BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255)
                };

                using var memStream = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(memStream, renderOptions);
                memStream.Seek(0);

                string pageStem;
                if (hasNumberTag)
                {
                    pageStem = FileNameTransformer.TransformStem(originalStem, renameOptions, (int)p);
                }
                else
                {
                    string baseStem = FileNameTransformer.TransformStem(originalStem, renameOptions, batchIndex);
                    pageStem = $"{baseStem}_{(p + 1).ToString($"D{pageDigits}", CultureInfo.InvariantCulture)}";
                }

                string outPath = MediaConverter.BuildUniqueOutputPathForStem(dir, pageStem, ext);

                if (targetFmtUpper == "WEBP")
                {
                    string tempPng = Path.Combine(Path.GetTempPath(), $"mc_pdf_{Guid.NewGuid():N}.png");
                    try
                    {
                        using (var readStream = memStream.AsStreamForRead())
                        using (var outFs = new FileStream(tempPng, FileMode.Create, FileAccess.Write))
                        {
                            await readStream.CopyToAsync(outFs, ct);
                        }

                        var webpRes = await MediaConverter.ConvertImageFileWithFfmpegAsync(
                            ffmpeg!, tempPng, outPath, "WEBP", ct);
                        if (!webpRes.Success)
                            return webpRes;
                    }
                    finally
                    {
                        TryDelete(tempPng);
                    }
                }
                else
                {
                    await Task.Run(() =>
                    {
                        using var readStream = memStream.AsStreamForRead();
                        using var img = Image.FromStream(readStream);
                        if (targetFmtUpper is "JPG" or "JPEG")
                        {
                            SaveAsJpeg(img, outPath, 92L);
                        }
                        else
                        {
                            img.Save(outPath, ImageFormat.Png);
                        }
                    }, ct);
                }

                createdFiles.Add(outPath);
            }

            return new ConversionResult(true, createdFiles[0], null, createdFiles.Count);
        }
        catch (OperationCanceledException)
        {
            return new ConversionResult(false, null, "사용자에 의해 중단됨");
        }
        catch (Exception ex)
        {
            return new ConversionResult(false, null, $"PDF 변환 실패: {ex.Message}");
        }
    }

    private static async Task<(byte[] JpegBytes, int PixelW, int PixelH, double WidthPt, double HeightPt)> EncodeImageForPdfAsync(
        string imgPath,
        string? ffmpeg,
        CancellationToken ct)
    {
        try
        {
            return await Task.Run(() => EncodeImageNative(imgPath), ct);
        }
        catch when (!string.IsNullOrEmpty(ffmpeg))
        {
            string tempPng = Path.Combine(Path.GetTempPath(), $"mc_img2pdf_{Guid.NewGuid():N}.png");
            try
            {
                var res = await MediaConverter.ConvertImageFileWithFfmpegAsync(ffmpeg, imgPath, tempPng, "PNG", ct);
                if (!res.Success)
                    throw new InvalidOperationException(res.ErrorMessage ?? $"이미지 디코딩 실패: {Path.GetFileName(imgPath)}");

                return await Task.Run(() => EncodeImageNative(tempPng), ct);
            }
            finally
            {
                TryDelete(tempPng);
            }
        }
    }

    private static (byte[] JpegBytes, int PixelW, int PixelH, double WidthPt, double HeightPt) EncodeImageNative(string path)
    {
        using var src = Image.FromFile(path);
        int w = src.Width;
        int h = src.Height;
        double dpiX = src.HorizontalResolution > 1f ? src.HorizontalResolution : 96.0;
        double dpiY = src.VerticalResolution > 1f ? src.VerticalResolution : 96.0;

        double widthPt = w * 72.0 / dpiX;
        double heightPt = h * 72.0 / dpiY;

        // Clamp to PDF 1.4 maximum page dimension (14400 pt)
        const double maxPt = 14400.0;
        if (widthPt > maxPt || heightPt > maxPt)
        {
            double scale = maxPt / Math.Max(widthPt, heightPt);
            widthPt *= scale;
            heightPt *= scale;
        }

        using var flattened = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(flattened))
        {
            g.Clear(Color.White);
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(src, 0, 0, w, h);
        }

        using var ms = new MemoryStream();
        SaveAsJpeg(flattened, ms, 92L);
        return (ms.ToArray(), w, h, widthPt, heightPt);
    }

    private static void SaveAsJpeg(Image img, string outPath, long quality)
    {
        using var flattened = new Bitmap(img.Width, img.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(flattened))
        {
            g.Clear(Color.White);
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(img, 0, 0, img.Width, img.Height);
        }

        using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write);
        SaveAsJpeg(flattened, fs, quality);
    }

    private static void SaveAsJpeg(Bitmap bmp, Stream target, long quality)
    {
        var jpegCodec = ImageCodecInfo.GetImageEncoders()
            .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
        if (jpegCodec is not null)
        {
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            bmp.Save(target, jpegCodec, ep);
        }
        else
        {
            bmp.Save(target, ImageFormat.Jpeg);
        }
    }

    private static void WritePdfDocument(
        string outputPdfPath,
        IReadOnlyList<(byte[] JpegBytes, int PixelW, int PixelH, double WidthPt, double HeightPt)> pages,
        CancellationToken ct)
    {
        int n = pages.Count;
        // Object layout:
        // 1: Catalog
        // 2: Pages
        // For page i (0..n-1):
        //   3 + i*3     : Page object
        //   3 + i*3 + 1 : Content stream
        //   3 + i*3 + 2 : Image XObject
        int totalObjects = 2 + n * 3;
        var offsets = new long[totalObjects + 1];

        using var fs = new FileStream(outputPdfPath, FileMode.Create, FileAccess.Write);

        static void WriteAscii(Stream s, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            s.Write(bytes, 0, bytes.Length);
        }

        // PDF header with binary comment marker
        WriteAscii(fs, "%PDF-1.4\n");
        fs.Write([0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A], 0, 6);

        // 1: Catalog
        offsets[1] = fs.Position;
        WriteAscii(fs, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        // 2: Pages
        var kids = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            if (i > 0) kids.Append(' ');
            kids.Append(3 + i * 3).Append(" 0 R");
        }
        offsets[2] = fs.Position;
        WriteAscii(fs, $"2 0 obj\n<< /Type /Pages /Kids [{kids}] /Count {n} >>\nendobj\n");

        // Per-page objects
        for (int i = 0; i < n; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (jpegBytes, pixelW, pixelH, widthPt, heightPt) = pages[i];
            int pageObj = 3 + i * 3;
            int contentObj = pageObj + 1;
            int imageObj = pageObj + 2;

            string wStr = widthPt.ToString("0.##", CultureInfo.InvariantCulture);
            string hStr = heightPt.ToString("0.##", CultureInfo.InvariantCulture);

            // Page object
            offsets[pageObj] = fs.Position;
            WriteAscii(fs,
                $"{pageObj} 0 obj\n" +
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {wStr} {hStr}] " +
                $"/Resources << /XObject << /Im0 {imageObj} 0 R >> >> " +
                $"/Contents {contentObj} 0 R >>\n" +
                "endobj\n");

            // Content stream
            string content = $"q\n{wStr} 0 0 {hStr} 0 0 cm\n/Im0 Do\nQ\n";
            byte[] contentBytes = Encoding.ASCII.GetBytes(content);
            offsets[contentObj] = fs.Position;
            WriteAscii(fs, $"{contentObj} 0 obj\n<< /Length {contentBytes.Length} >>\nstream\n");
            fs.Write(contentBytes, 0, contentBytes.Length);
            WriteAscii(fs, "endstream\nendobj\n");

            // Image XObject
            offsets[imageObj] = fs.Position;
            WriteAscii(fs,
                $"{imageObj} 0 obj\n" +
                $"<< /Type /XObject /Subtype /Image /Width {pixelW} /Height {pixelH} " +
                $"/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpegBytes.Length} >>\n" +
                "stream\n");
            fs.Write(jpegBytes, 0, jpegBytes.Length);
            WriteAscii(fs, "\nendstream\nendobj\n");
        }

        // Cross-reference table
        long xrefPos = fs.Position;
        WriteAscii(fs, $"xref\n0 {totalObjects + 1}\n");
        WriteAscii(fs, "0000000000 65535 f \n");
        for (int obj = 1; obj <= totalObjects; obj++)
        {
            WriteAscii(fs, $"{offsets[obj]:D10} 00000 n \n");
        }

        // Trailer
        WriteAscii(fs,
            $"trailer\n<< /Size {totalObjects + 1} /Root 1 0 R >>\n" +
            $"startxref\n{xrefPos}\n%%EOF\n");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
