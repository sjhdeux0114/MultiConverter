using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;
using MultiConverter.Models;

namespace MultiConverter.Services;

public static partial class DocumentConverter
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace WP = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace PIC = "http://schemas.openxmlformats.org/drawingml/2006/picture";

    [GeneratedRegex(@"^Contents/section(\d+)\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex SectionXmlRegex();

    private sealed record CharStyle(bool Bold, bool Italic, bool Underline, bool Strikeout, int HalfPoints, string? ColorHex);
    private sealed record ParaStyle(string? Alignment, int LineSpacingTwips, int SpaceBeforeTwips, int SpaceAfterTwips);
    private sealed record BorderFillStyle(string? BorderColorHex, string? FillColorHex, bool HasBorder);
    private sealed record SectionPageInfo(int WidthTwips, int HeightTwips, bool Landscape, int LeftTwips, int RightTwips, int TopTwips, int BottomTwips);

    private sealed class EmbeddedImageInfo
    {
        public required string RelId { get; init; }
        public required string MediaPath { get; init; }
        public required string Extension { get; init; }
        public required byte[] Bytes { get; init; }
    }

    /// <summary>
    /// All document conversions (HWP, HWPX, DOCX) run 100% natively in .NET without Hancom Office / hwp.exe.
    /// </summary>
    public static bool HasHancomOffice() => false;

    public static async Task<ConversionResult> ConvertDocumentAsync(
        string srcPath,
        string sourceExtUpper,
        string outPath,
        string targetFmtUpper,
        CancellationToken ct)
    {
        if (string.Equals(sourceExtUpper, targetFmtUpper, StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(srcPath, outPath, overwrite: true);
            return new ConversionResult(true, outPath, null);
        }

        // HWPX -> DOCX
        if (sourceExtUpper == "HWPX" && targetFmtUpper == "DOCX")
            return await Task.Run(() => ConvertHwpxToDocxNative(srcPath, outPath), ct);

        // HWPX -> HWP
        if (sourceExtUpper == "HWPX" && targetFmtUpper == "HWP")
            return await Task.Run(() => ConvertHwpxToHwpNative(srcPath, outPath), ct);

        // HWP -> HWPX
        if (sourceExtUpper == "HWP" && targetFmtUpper == "HWPX")
            return await Task.Run(() => NativeHwpReader.ConvertHwpToHwpxNative(srcPath, outPath), ct);

        // HWP -> DOCX (pure .NET pipeline: HWP -> temp HWPX -> DOCX)
        if (sourceExtUpper == "HWP" && targetFmtUpper == "DOCX")
        {
            string tempHwpx = Path.Combine(Path.GetTempPath(), $"mc_tmp_{Guid.NewGuid():N}.hwpx");
            try
            {
                ConversionResult hwpxRes = await Task.Run(() => NativeHwpReader.ConvertHwpToHwpxNative(srcPath, tempHwpx), ct);
                if (!hwpxRes.Success)
                    return hwpxRes;

                return await Task.Run(() => ConvertHwpxToDocxNative(tempHwpx, outPath), ct);
            }
            finally
            {
                TryDelete(tempHwpx);
            }
        }

        // DOCX -> HWP
        if (sourceExtUpper == "DOCX" && targetFmtUpper == "HWP")
            return await Task.Run(() => ConvertDocxToHwpNative(srcPath, outPath), ct);

        // DOCX -> HWPX (pure .NET pipeline: DOCX -> temp HWP -> HWPX)
        if (sourceExtUpper == "DOCX" && targetFmtUpper == "HWPX")
        {
            string tempHwp = Path.Combine(Path.GetTempPath(), $"mc_tmp_{Guid.NewGuid():N}.hwp");
            try
            {
                ConversionResult hwpRes = await Task.Run(() => ConvertDocxToHwpNative(srcPath, tempHwp), ct);
                if (!hwpRes.Success)
                    return hwpRes;

                return await Task.Run(() => NativeHwpReader.ConvertHwpToHwpxNative(tempHwp, outPath), ct);
            }
            finally
            {
                TryDelete(tempHwp);
            }
        }

        return new ConversionResult(false, null, $"지원하지 않는 문서 변환: {sourceExtUpper} → {targetFmtUpper}");
    }

    public static Task<ConversionResult> ConvertHwpxAsync(
        string srcPath,
        string outPath,
        string targetFmtUpper,
        CancellationToken ct) => ConvertDocumentAsync(srcPath, "HWPX", outPath, targetFmtUpper, ct);

    private static ConversionResult ConvertViaHancomCom(string srcPath, string openFormat, string outPath, string saveFormat)
    {
        object? hwpObj = null;
        try
        {
            Type? hwpType = Type.GetTypeFromProgID("HWPFrame.HwpObject");
            if (hwpType is null)
                return new ConversionResult(false, null, "한컴오피스 한글 COM 객체를 찾을 수 없습니다.");

            hwpObj = Activator.CreateInstance(hwpType);
            if (hwpObj is null)
                return new ConversionResult(false, null, "한컴오피스 한글 실행에 실패했습니다.");

            dynamic hwp = hwpObj;

            // Optional security module registration (silently ignored if not installed)
            try { hwp.RegisterModule("FilePathCheckDLL", "FilePathCheckerModuleExample"); } catch { }

            // Keep Hancom window visible so any security permission dialog ("모두 허용") is not hidden.
            try
            {
                dynamic windows = hwp.XHwpWindows;
                if (windows.Count > 0)
                    windows.Item(0).Visible = true;
            }
            catch { }

            string fullSrc = Path.GetFullPath(srcPath);
            string fullOut = Path.GetFullPath(outPath);
            string? outDir = Path.GetDirectoryName(fullOut);
            if (!string.IsNullOrEmpty(outDir))
                Directory.CreateDirectory(outDir);

            bool opened = hwp.Open(fullSrc, openFormat, "forceopen:true");
            if (!opened && openFormat == "OOXML")
                opened = hwp.Open(fullSrc, "DOCX", "forceopen:true");
            if (!opened)
                opened = hwp.Open(fullSrc, "", "forceopen:true");

            if (!opened)
            {
                try { hwp.Quit(); } catch { }
                return new ConversionResult(false, null, $"한글에서 {openFormat} 파일을 열지 못했습니다.");
            }

            bool saved = hwp.SaveAs(fullOut, saveFormat, "");
            if (!saved && saveFormat == "OOXML")
                saved = hwp.SaveAs(fullOut, "DOCX", "");

            try { hwp.Clear(1); } catch { }
            try { hwp.Quit(); } catch { }

            if (!saved || !File.Exists(fullOut) || new FileInfo(fullOut).Length == 0)
            {
                TryDelete(fullOut);
                return new ConversionResult(false, null, $"한글 {saveFormat} 저장에 실패했습니다.");
            }

            return new ConversionResult(true, fullOut, null);
        }
        catch (Exception ex)
        {
            TryDelete(outPath);
            return new ConversionResult(false, null, $"한글 COM 오류: {ex.Message}");
        }
        finally
        {
            if (hwpObj is not null)
            {
                try { Marshal.FinalReleaseComObject(hwpObj); } catch { }
            }
        }
    }

    /// <summary>
    /// Built-in zero-dependency HWPX -> HWP 5.0 converter (paragraphs and table text).
    /// Never launches hwp.exe.
    /// </summary>
    public static ConversionResult ConvertHwpxToHwpNative(string hwpxPath, string hwpPath)
    {
        try
        {
            if (!File.Exists(hwpxPath))
                return new ConversionResult(false, null, "원본 HWPX 파일을 찾을 수 없습니다.");

            NativeHwpWriter.WriteHwp5FromHwpx(hwpxPath, hwpPath);
            return new ConversionResult(true, hwpPath, null);
        }
        catch (Exception ex)
        {
            TryDelete(hwpPath);
            return new ConversionResult(false, null, $"HWPX → HWP 변환 실패: {ex.Message}");
        }
    }

    /// <summary>
    /// Built-in zero-dependency DOCX -> HWP 5.0 converter fallback (paragraphs and table text).
    /// </summary>
    public static ConversionResult ConvertDocxToHwpNative(string docxPath, string hwpPath)
    {
        try
        {
            if (!File.Exists(docxPath))
                return new ConversionResult(false, null, "원본 DOCX 파일을 찾을 수 없습니다.");

            var paragraphs = new List<string>();
            using (var srcZip = ZipFile.OpenRead(docxPath))
            {
                ZipArchiveEntry? docEntry = FindEntry(srcZip, "word/document.xml");
                if (docEntry is null)
                    return new ConversionResult(false, null, "유효한 DOCX 본문(word/document.xml)을 찾을 수 없습니다.");

                using Stream s = docEntry.Open();
                XDocument doc = XDocument.Load(s);
                foreach (XElement p in doc.Descendants(W + "p"))
                {
                    string text = string.Concat(p.Descendants(W + "t").Select(t => t.Value));
                    paragraphs.Add(text);
                }
            }

            NativeHwpWriter.WriteHwp5FromParagraphs(hwpPath, paragraphs);
            return new ConversionResult(true, hwpPath, null);
        }
        catch (Exception ex)
        {
            TryDelete(hwpPath);
            return new ConversionResult(false, null, $"DOCX → HWP 변환 실패: {ex.Message}");
        }
    }

    private static void CollectHwpxParagraphText(XElement hwpxP, List<string> output)
    {
        var sb = new StringBuilder();
        var nestedTables = new List<XElement>();

        foreach (XElement run in hwpxP.Elements().Where(e => e.Name.LocalName == "run"))
        {
            foreach (XElement child in run.Elements())
            {
                if (child.Name.LocalName == "t")
                {
                    foreach (XNode node in child.Nodes())
                    {
                        if (node is XText txt)
                            sb.Append(txt.Value);
                        else if (node is XElement el && el.Name.LocalName == "tab")
                            sb.Append('\t');
                        else if (node is XElement br && br.Name.LocalName == "lineBreak")
                            sb.Append(' ');
                    }
                }
                else if (child.Name.LocalName == "tbl")
                {
                    nestedTables.Add(child);
                }
            }
        }

        if (sb.Length > 0 || nestedTables.Count == 0)
            output.Add(sb.ToString());

        foreach (XElement tbl in nestedTables)
        {
            foreach (XElement tr in tbl.Elements().Where(e => e.Name.LocalName == "tr"))
            {
                var rowCells = new List<string>();
                foreach (XElement tc in tr.Elements().Where(e => e.Name.LocalName == "tc"))
                {
                    var cellTexts = new List<string>();
                    XElement? subList = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "subList");
                    if (subList is not null)
                    {
                        foreach (XElement cellP in subList.Elements().Where(e => e.Name.LocalName == "p"))
                            CollectHwpxParagraphText(cellP, cellTexts);
                    }
                    rowCells.Add(string.Join(" ", cellTexts.Where(c => !string.IsNullOrWhiteSpace(c))));
                }
                if (rowCells.Count > 0)
                    output.Add(string.Join("\t", rowCells));
            }
        }
    }

    /// <summary>
    /// Built-in zero-dependency HWPX (OWPML ZIP/XML) to DOCX (OOXML) converter.
    /// Preserves paragraphs, basic character styles (bold/italic/underline/size/color),
    /// line breaks, tables (with colSpan), and embedded BinData images.
    /// </summary>
    public static ConversionResult ConvertHwpxToDocxNative(string hwpxPath, string docxPath)
    {
        try
        {
            if (!File.Exists(hwpxPath))
                return new ConversionResult(false, null, "원본 HWPX 파일을 찾을 수 없습니다.");

            string? outDir = Path.GetDirectoryName(docxPath);
            if (!string.IsNullOrEmpty(outDir))
                Directory.CreateDirectory(outDir);

            var bodyElements = new List<XElement>();
            var charStyles = new Dictionary<string, CharStyle>(StringComparer.Ordinal);
            var paraStyles = new Dictionary<string, ParaStyle>(StringComparer.Ordinal);
            var borderFills = new Dictionary<string, BorderFillStyle>(StringComparer.Ordinal);
            var binItems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // id -> zip entry path
            var embeddedImages = new Dictionary<string, EmbeddedImageInfo>(StringComparer.OrdinalIgnoreCase);
            int nextRelId = 2; // rId1 is styles.xml
            int nextDocPrId = 1;

            using (var srcZip = ZipFile.OpenRead(hwpxPath))
            {
                // 1. Parse character, paragraph, and border/fill styles from Contents/header.xml
                ZipArchiveEntry? headerEntry = FindEntry(srcZip, "Contents/header.xml");
                if (headerEntry is not null)
                {
                    ParseCharStyles(headerEntry, charStyles);
                    ParseParaStyles(headerEntry, paraStyles);
                    ParseBorderFills(headerEntry, borderFills);
                }

                // 2. Map BinData manifest IDs from Contents/content.hpf (and fallback by filename stem)
                ZipArchiveEntry? hpfEntry = FindEntry(srcZip, "Contents/content.hpf");
                if (hpfEntry is not null)
                    ParseManifestBinItems(hpfEntry, binItems);

                foreach (ZipArchiveEntry entry in srcZip.Entries)
                {
                    string norm = entry.FullName.Replace('\\', '/');
                    if (norm.StartsWith("BinData/", StringComparison.OrdinalIgnoreCase))
                    {
                        string stem = Path.GetFileNameWithoutExtension(norm);
                        binItems.TryAdd(stem, entry.FullName);
                    }
                }

                // 3. Process section XML files in numeric order with per-section page geometry
                var sections = srcZip.Entries
                    .Select(e => (Entry: e, Match: SectionXmlRegex().Match(e.FullName.Replace('\\', '/'))))
                    .Where(x => x.Match.Success)
                    .OrderBy(x => int.Parse(x.Match.Groups[1].Value))
                    .Select(x => x.Entry)
                    .ToList();

                if (sections.Count == 0)
                    return new ConversionResult(false, null, "유효한 HWPX 섹션(section*.xml)을 찾을 수 없습니다.");

                SectionPageInfo lastPageInfo = DefaultA4PageInfo();
                for (int sIdx = 0; sIdx < sections.Count; sIdx++)
                {
                    using Stream s = sections[sIdx].Open();
                    XDocument secDoc = XDocument.Load(s);
                    XElement? root = secDoc.Root;
                    if (root is null) continue;

                    SectionPageInfo pageInfo = ExtractSectionPageInfo(root);
                    if (sIdx > 0)
                    {
                        // Attach previous section's sectPr on a trailing paragraph to switch page size/orientation cleanly
                        bodyElements.Add(new XElement(
                            W + "p",
                            new XElement(W + "pPr", BuildSectPr(lastPageInfo))));
                    }
                    lastPageInfo = pageInfo;

                    foreach (XElement p in root.Elements().Where(e => e.Name.LocalName == "p"))
                    {
                        AppendHwpxParagraph(
                            p,
                            bodyElements,
                            charStyles,
                            paraStyles,
                            borderFills,
                            srcZip,
                            binItems,
                            embeddedImages,
                            ref nextRelId,
                            ref nextDocPrId);
                    }
                }

                if (bodyElements.Count == 0)
                    bodyElements.Add(new XElement(W + "p"));

                bodyElements.Add(BuildSectPr(lastPageInfo));
            }

            var documentXml = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(
                    W + "document",
                    new XAttribute(XNamespace.Xmlns + "w", W.NamespaceName),
                    new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName),
                    new XAttribute(XNamespace.Xmlns + "wp", WP.NamespaceName),
                    new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName),
                    new XAttribute(XNamespace.Xmlns + "pic", PIC.NamespaceName),
                    new XElement(W + "body", bodyElements)));

            if (File.Exists(docxPath))
                File.Delete(docxPath);

            using (var fs = new FileStream(docxPath, FileMode.Create, FileAccess.Write))
            using (var dstZip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                // Content types (include image extensions if any images were embedded)
                var ctDefaults = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var ctSb = new StringBuilder();
                ctSb.AppendLine("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
                ctSb.AppendLine("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">""");
                ctSb.AppendLine("""  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>""");
                ctSb.AppendLine("""  <Default Extension="xml" ContentType="application/xml"/>""");
                foreach (EmbeddedImageInfo img in embeddedImages.Values)
                {
                    if (ctDefaults.Add(img.Extension))
                    {
                        string mime = img.Extension.ToLowerInvariant() switch
                        {
                            "png" => "image/png",
                            "jpg" or "jpeg" => "image/jpeg",
                            "gif" => "image/gif",
                            "bmp" => "image/bmp",
                            "webp" => "image/webp",
                            _ => "application/octet-stream"
                        };
                        ctSb.AppendLine($"""  <Default Extension="{img.Extension}" ContentType="{mime}"/>""");
                    }
                }
                ctSb.AppendLine("""  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>""");
                ctSb.AppendLine("""  <Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/>""");
                ctSb.Append("""</Types>""");
                WriteZipText(dstZip, "[Content_Types].xml", ctSb.ToString());

                WriteZipText(dstZip, "_rels/.rels",
                    """
                    <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
                    </Relationships>
                    """);

                var relSb = new StringBuilder();
                relSb.AppendLine("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
                relSb.AppendLine("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""");
                relSb.AppendLine("""  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>""");
                foreach (EmbeddedImageInfo img in embeddedImages.Values)
                {
                    relSb.AppendLine($"""  <Relationship Id="{img.RelId}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/{Path.GetFileName(img.MediaPath)}"/>""");
                }
                relSb.Append("""</Relationships>""");
                WriteZipText(dstZip, "word/_rels/document.xml.rels", relSb.ToString());

                WriteZipText(dstZip, "word/styles.xml",
                    """
                    <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                    <w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                      <w:docDefaults>
                        <w:rPrDefault>
                          <w:rPr>
                            <w:rFonts w:ascii="Malgun Gothic" w:hAnsi="Malgun Gothic" w:eastAsia="Malgun Gothic" w:cs="Malgun Gothic"/>
                            <w:sz w:val="22"/>
                            <w:szCs w:val="22"/>
                          </w:rPr>
                        </w:rPrDefault>
                      </w:docDefaults>
                    </w:styles>
                    """);

                foreach (EmbeddedImageInfo img in embeddedImages.Values)
                {
                    ZipArchiveEntry mediaEntry = dstZip.CreateEntry(img.MediaPath, CompressionLevel.Optimal);
                    using Stream ms = mediaEntry.Open();
                    ms.Write(img.Bytes, 0, img.Bytes.Length);
                }

                WriteZipXml(dstZip, "word/document.xml", documentXml);
            }

            return new ConversionResult(true, docxPath, null);
        }
        catch (Exception ex)
        {
            TryDelete(docxPath);
            return new ConversionResult(false, null, $"HWPX → DOCX 변환 실패: {ex.Message}");
        }
    }

    private static ZipArchiveEntry? FindEntry(ZipArchive zip, string path) =>
        zip.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), path, StringComparison.OrdinalIgnoreCase));

    private static SectionPageInfo DefaultA4PageInfo() => new(11906, 16838, false, 1134, 1134, 1134, 1134);

    private static int HwpUnitToTwips(long hwpUnit) => (int)Math.Clamp(Math.Round(hwpUnit / 5.0), 0, 50000);

    private static SectionPageInfo ExtractSectionPageInfo(XElement secRoot)
    {
        XElement? pagePr = secRoot.Descendants().FirstOrDefault(e => e.Name.LocalName == "pagePr");
        if (pagePr is null) return DefaultA4PageInfo();

        long w = long.TryParse(pagePr.Attribute("width")?.Value, out long pw) && pw > 0 ? pw : 59528;
        long h = long.TryParse(pagePr.Attribute("height")?.Value, out long ph) && ph > 0 ? ph : 84189;
        bool landscape = string.Equals(pagePr.Attribute("landscape")?.Value, "NARROWLY", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(pagePr.Attribute("landscape")?.Value, "LANDSCAPE", StringComparison.OrdinalIgnoreCase);

        if (landscape && w < h)
            (w, h) = (h, w);

        XElement? margin = pagePr.Elements().FirstOrDefault(e => e.Name.LocalName == "margin");
        int left = margin is not null && long.TryParse(margin.Attribute("left")?.Value, out long ml) ? HwpUnitToTwips(ml) : 1134;
        int right = margin is not null && long.TryParse(margin.Attribute("right")?.Value, out long mr) ? HwpUnitToTwips(mr) : 1134;
        int top = margin is not null && long.TryParse(margin.Attribute("top")?.Value, out long mt) ? HwpUnitToTwips(mt) : 1134;
        int bottom = margin is not null && long.TryParse(margin.Attribute("bottom")?.Value, out long mb) ? HwpUnitToTwips(mb) : 1134;

        return new SectionPageInfo(HwpUnitToTwips(w), HwpUnitToTwips(h), landscape, left, right, top, bottom);
    }

    private static XElement BuildSectPr(SectionPageInfo info)
    {
        var pgSz = new XElement(W + "pgSz",
            new XAttribute(W + "w", info.WidthTwips),
            new XAttribute(W + "h", info.HeightTwips));
        if (info.Landscape)
            pgSz.SetAttributeValue(W + "orient", "landscape");

        return new XElement(
            W + "sectPr",
            pgSz,
            new XElement(W + "pgMar",
                new XAttribute(W + "top", info.TopTwips),
                new XAttribute(W + "right", info.RightTwips),
                new XAttribute(W + "bottom", info.BottomTwips),
                new XAttribute(W + "left", info.LeftTwips)));
    }

    private static void ParseCharStyles(ZipArchiveEntry headerEntry, Dictionary<string, CharStyle> charStyles)
    {
        try
        {
            using Stream s = headerEntry.Open();
            XDocument doc = XDocument.Load(s);
            foreach (XElement cp in doc.Descendants().Where(e => e.Name.LocalName == "charPr"))
            {
                string? id = cp.Attribute("id")?.Value;
                if (string.IsNullOrEmpty(id)) continue;

                int height = int.TryParse(cp.Attribute("height")?.Value, out int h) ? h : 1000;
                int halfPoints = Math.Clamp((int)Math.Round(height / 50.0), 10, 144);
                bool bold = cp.Elements().Any(e => e.Name.LocalName == "bold");
                bool italic = cp.Elements().Any(e => e.Name.LocalName == "italic");
                XElement? ul = cp.Elements().FirstOrDefault(e => e.Name.LocalName == "underline");
                bool underline = ul is not null && !string.Equals(ul.Attribute("type")?.Value, "NONE", StringComparison.OrdinalIgnoreCase);
                XElement? so = cp.Elements().FirstOrDefault(e => e.Name.LocalName == "strikeout");
                bool strikeout = so is not null && !string.Equals(so.Attribute("shape")?.Value, "NONE", StringComparison.OrdinalIgnoreCase);

                string? color = NormalizeHexColor(cp.Attribute("textColor")?.Value, ignoreBlack: true);
                charStyles[id] = new CharStyle(bold, italic, underline, strikeout, halfPoints, color);
            }
        }
        catch { }
    }

    private static void ParseParaStyles(ZipArchiveEntry headerEntry, Dictionary<string, ParaStyle> paraStyles)
    {
        try
        {
            using Stream s = headerEntry.Open();
            XDocument doc = XDocument.Load(s);
            foreach (XElement pp in doc.Descendants().Where(e => e.Name.LocalName == "paraPr"))
            {
                string? id = pp.Attribute("id")?.Value;
                if (string.IsNullOrEmpty(id)) continue;

                string? align = pp.Elements().FirstOrDefault(e => e.Name.LocalName == "align")?.Attribute("horizontal")?.Value?.ToUpperInvariant() switch
                {
                    "CENTER" => "center",
                    "RIGHT" => "right",
                    "JUSTIFY" => "both",
                    "DISTRIBUTE" => "distribute",
                    "LEFT" => "left",
                    _ => null
                };

                int lineTwips = 240;
                XElement? ls = pp.Descendants().FirstOrDefault(e => e.Name.LocalName == "lineSpacing");
                if (ls is not null && int.TryParse(ls.Attribute("value")?.Value, out int lsv) && lsv > 0)
                    lineTwips = Math.Clamp((int)Math.Round(lsv * 2.4), 180, 720);

                int prevTwips = 0, nextTwips = 0;
                XElement? mg = pp.Descendants().FirstOrDefault(e => e.Name.LocalName == "margin");
                if (mg is not null)
                {
                    if (long.TryParse(mg.Elements().FirstOrDefault(e => e.Name.LocalName == "prev")?.Attribute("value")?.Value, out long pv))
                        prevTwips = HwpUnitToTwips(pv);
                    if (long.TryParse(mg.Elements().FirstOrDefault(e => e.Name.LocalName == "next")?.Attribute("value")?.Value, out long nv))
                        nextTwips = HwpUnitToTwips(nv);
                }

                paraStyles[id] = new ParaStyle(align, lineTwips, prevTwips, nextTwips);
            }
        }
        catch { }
    }

    private static void ParseBorderFills(ZipArchiveEntry headerEntry, Dictionary<string, BorderFillStyle> borderFills)
    {
        try
        {
            using Stream s = headerEntry.Open();
            XDocument doc = XDocument.Load(s);
            foreach (XElement bf in doc.Descendants().Where(e => e.Name.LocalName == "borderFill"))
            {
                string? id = bf.Attribute("id")?.Value;
                if (string.IsNullOrEmpty(id)) continue;

                XElement? left = bf.Elements().FirstOrDefault(e => e.Name.LocalName == "leftBorder");
                bool hasBorder = left is not null && !string.Equals(left.Attribute("type")?.Value, "NONE", StringComparison.OrdinalIgnoreCase);
                string? borderColor = hasBorder ? NormalizeHexColor(left?.Attribute("color")?.Value, ignoreBlack: false) ?? "CCCCCC" : null;

                XElement? winBrush = bf.Descendants().FirstOrDefault(e => e.Name.LocalName == "winBrush");
                string? fillColor = NormalizeHexColor(winBrush?.Attribute("faceColor")?.Value, ignoreBlack: false);
                if (string.Equals(fillColor, "FFFFFF", StringComparison.OrdinalIgnoreCase))
                    fillColor = null;

                borderFills[id] = new BorderFillStyle(borderColor, fillColor, hasBorder);
            }
        }
        catch { }
    }

    private static string? NormalizeHexColor(string? raw, bool ignoreBlack)
    {
        if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw, "none", StringComparison.OrdinalIgnoreCase))
            return null;
        string clean = raw.Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..]; // strip alpha prefix if #FFRRGGBB
        if (clean.Length != 6) return null;
        if (ignoreBlack && clean.Equals("000000", StringComparison.OrdinalIgnoreCase)) return null;
        return clean.ToUpperInvariant();
    }

    private static void ParseManifestBinItems(ZipArchiveEntry hpfEntry, Dictionary<string, string> binItems)
    {
        try
        {
            using Stream s = hpfEntry.Open();
            XDocument doc = XDocument.Load(s);
            foreach (XElement item in doc.Descendants().Where(e => e.Name.LocalName == "item"))
            {
                string? id = item.Attribute("id")?.Value;
                string? href = item.Attribute("href")?.Value;
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(href))
                    binItems[id] = href.Replace('\\', '/');
            }
        }
        catch { }
    }

    private static void AppendHwpxParagraph(
        XElement hwpxP,
        List<XElement> targetBody,
        Dictionary<string, CharStyle> charStyles,
        Dictionary<string, ParaStyle> paraStyles,
        Dictionary<string, BorderFillStyle> borderFills,
        ZipArchive srcZip,
        Dictionary<string, string> binItems,
        Dictionary<string, EmbeddedImageInfo> embeddedImages,
        ref int nextRelId,
        ref int nextDocPrId)
    {
        var runs = new List<XElement>();
        var nestedElements = new List<XElement>();

        string? paraStyleId = hwpxP.Attribute("paraPrIDRef")?.Value;
        ParaStyle? pStyle = paraStyleId is not null && paraStyles.TryGetValue(paraStyleId, out ParaStyle? pst) ? pst : null;

        foreach (XElement run in hwpxP.Elements().Where(e => e.Name.LocalName == "run"))
        {
            string? styleId = run.Attribute("charPrIDRef")?.Value;
            CharStyle? style = styleId is not null && charStyles.TryGetValue(styleId, out CharStyle? st) ? st : null;

            foreach (XElement child in run.Elements())
            {
                string local = child.Name.LocalName;
                if (local == "t")
                {
                    foreach (XNode node in child.Nodes())
                    {
                        if (node is XText txt && txt.Value.Length > 0)
                        {
                            var wt = new XElement(W + "t", txt.Value);
                            if (txt.Value.StartsWith(' ') || txt.Value.EndsWith(' '))
                                wt.SetAttributeValue(XNamespace.Xml + "space", "preserve");
                            var rEl = new XElement(W + "r");
                            XElement? rPr = BuildRunProperties(style);
                            if (rPr is not null) rEl.Add(rPr);
                            rEl.Add(wt);
                            runs.Add(rEl);
                        }
                        else if (node is XElement el && el.Name.LocalName == "lineBreak")
                        {
                            runs.Add(new XElement(W + "r", new XElement(W + "br")));
                        }
                        else if (node is XElement tabEl && tabEl.Name.LocalName == "tab")
                        {
                            runs.Add(new XElement(W + "r", new XElement(W + "tab")));
                        }
                    }
                }
                else if (local == "tbl")
                {
                    nestedElements.Add(ConvertHwpxTable(child, charStyles, paraStyles, borderFills, srcZip, binItems, embeddedImages, ref nextRelId, ref nextDocPrId));
                    // Append table caption if present
                    XElement? cap = child.Elements().FirstOrDefault(e => e.Name.LocalName == "caption");
                    if (cap is not null)
                    {
                        XElement? subList = cap.Descendants().FirstOrDefault(e => e.Name.LocalName == "subList");
                        if (subList is not null)
                        {
                            foreach (XElement cp in subList.Elements().Where(e => e.Name.LocalName == "p"))
                                AppendHwpxParagraph(cp, nestedElements, charStyles, paraStyles, borderFills, srcZip, binItems, embeddedImages, ref nextRelId, ref nextDocPrId);
                        }
                    }
                }
                else if (local == "pic")
                {
                    XElement? drawingRun = TryBuildImageRun(child, srcZip, binItems, embeddedImages, ref nextRelId, ref nextDocPrId);
                    if (drawingRun is not null)
                        runs.Add(drawingRun);
                }
                else if (local == "chart" || child.Attribute("chartIDRef") is not null)
                {
                    string? chartRef = child.Attribute("chartIDRef")?.Value;
                    if (!string.IsNullOrEmpty(chartRef))
                    {
                        byte[]? pngBytes = HwpxGraphicRenderer.RenderChartToPng(srcZip, chartRef);
                        if (pngBytes is not null)
                        {
                            runs.Add(BuildGeneratedPngRun(pngBytes, 4800000L, 2775000L, embeddedImages, ref nextRelId, ref nextDocPrId));
                        }
                    }
                }
                else if (local == "equation")
                {
                    string script = child.Elements().FirstOrDefault(e => e.Name.LocalName == "script")?.Value?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(script))
                    {
                        runs.Add(new XElement(W + "r",
                            new XElement(W + "rPr", new XElement(W + "i")),
                            new XElement(W + "t", script)));
                    }
                }
                else if (local is "rect" or "ellipse" or "polygon" or "line" or "connectLine" or "arc" or "curve")
                {
                    byte[]? pngBytes = HwpxGraphicRenderer.RenderShapeToPng(child, out uint hw, out uint hh);
                    if (pngBytes is not null)
                    {
                        long cx = Math.Min(5730000L, (long)hw * 127L);
                        long cy = Math.Max(150000L, (long)hh * 127L);
                        runs.Add(BuildGeneratedPngRun(pngBytes, cx, cy, embeddedImages, ref nextRelId, ref nextDocPrId));
                    }
                }
                else if (local == "switch")
                {
                    XElement? chartEl = child.Descendants().FirstOrDefault(e => e.Attribute("chartIDRef") is not null);
                    if (chartEl is not null)
                    {
                        string? chartRef = chartEl.Attribute("chartIDRef")?.Value;
                        if (!string.IsNullOrEmpty(chartRef))
                        {
                            byte[]? pngBytes = HwpxGraphicRenderer.RenderChartToPng(srcZip, chartRef);
                            if (pngBytes is not null)
                                runs.Add(BuildGeneratedPngRun(pngBytes, 4800000L, 2775000L, embeddedImages, ref nextRelId, ref nextDocPrId));
                        }
                    }
                }
            }
        }

        if (runs.Count > 0 || nestedElements.Count == 0)
        {
            var pEl = new XElement(W + "p");
            XElement? pPr = BuildParagraphProperties(pStyle);
            if (pPr is not null) pEl.Add(pPr);
            pEl.Add(runs);
            targetBody.Add(pEl);
        }

        foreach (XElement el in nestedElements)
            targetBody.Add(el);
    }

    private static XElement? BuildParagraphProperties(ParaStyle? style)
    {
        if (style is null) return null;
        var props = new List<XElement>();
        if (!string.IsNullOrEmpty(style.Alignment) && style.Alignment != "left")
            props.Add(new XElement(W + "jc", new XAttribute(W + "val", style.Alignment)));

        if (style.SpaceBeforeTwips > 0 || style.SpaceAfterTwips > 0 || style.LineSpacingTwips != 240)
        {
            var sp = new XElement(W + "spacing");
            if (style.SpaceBeforeTwips > 0) sp.SetAttributeValue(W + "before", style.SpaceBeforeTwips);
            if (style.SpaceAfterTwips > 0) sp.SetAttributeValue(W + "after", style.SpaceAfterTwips);
            if (style.LineSpacingTwips != 240)
            {
                sp.SetAttributeValue(W + "line", style.LineSpacingTwips);
                sp.SetAttributeValue(W + "lineRule", "auto");
            }
            props.Add(sp);
        }

        return props.Count > 0 ? new XElement(W + "pPr", props) : null;
    }

    private static XElement? BuildRunProperties(CharStyle? style)
    {
        if (style is null) return null;
        var props = new List<XElement>();
        if (style.Bold) props.Add(new XElement(W + "b"));
        if (style.Italic) props.Add(new XElement(W + "i"));
        if (style.Underline) props.Add(new XElement(W + "u", new XAttribute(W + "val", "single")));
        if (style.Strikeout) props.Add(new XElement(W + "strike"));
        if (style.HalfPoints != 20 && style.HalfPoints != 22)
        {
            props.Add(new XElement(W + "sz", new XAttribute(W + "val", style.HalfPoints)));
            props.Add(new XElement(W + "szCs", new XAttribute(W + "val", style.HalfPoints)));
        }
        if (!string.IsNullOrEmpty(style.ColorHex))
            props.Add(new XElement(W + "color", new XAttribute(W + "val", style.ColorHex)));

        return props.Count > 0 ? new XElement(W + "rPr", props) : null;
    }

    private static XElement BuildGeneratedPngRun(
        byte[] pngBytes,
        long cx,
        long cy,
        Dictionary<string, EmbeddedImageInfo> embeddedImages,
        ref int nextRelId,
        ref int nextDocPrId)
    {
        string key = $"__gen_{nextRelId}";
        string relId = $"rId{nextRelId++}";
        string mediaPath = $"word/media/image{nextRelId - 1}.png";
        var info = new EmbeddedImageInfo
        {
            RelId = relId,
            MediaPath = mediaPath,
            Extension = "png",
            Bytes = pngBytes
        };
        embeddedImages[key] = info;

        int docPrId = nextDocPrId++;
        var drawing = new XElement(
            W + "drawing",
            new XElement(
                WP + "inline",
                new XAttribute("distT", "0"),
                new XAttribute("distB", "0"),
                new XAttribute("distL", "0"),
                new XAttribute("distR", "0"),
                new XElement(WP + "extent", new XAttribute("cx", cx), new XAttribute("cy", cy)),
                new XElement(WP + "docPr", new XAttribute("id", docPrId), new XAttribute("name", $"Graphic {docPrId}")),
                new XElement(
                    A + "graphic",
                    new XElement(
                        A + "graphicData",
                        new XAttribute("uri", PIC.NamespaceName),
                        new XElement(
                            PIC + "pic",
                            new XElement(
                                PIC + "nvPicPr",
                                new XElement(PIC + "cNvPr", new XAttribute("id", docPrId), new XAttribute("name", $"graphic{docPrId}.png")),
                                new XElement(PIC + "cNvPicPr")),
                            new XElement(
                                PIC + "blipFill",
                                new XElement(A + "blip", new XAttribute(R + "embed", info.RelId)),
                                new XElement(A + "stretch", new XElement(A + "fillRect"))),
                            new XElement(
                                PIC + "spPr",
                                new XElement(A + "xfrm",
                                    new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)),
                                    new XElement(A + "ext", new XAttribute("cx", cx), new XAttribute("cy", cy))),
                                new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))))))));

        return new XElement(W + "r", drawing);
    }

    private static XElement? TryBuildImageRun(
        XElement picEl,
        ZipArchive srcZip,
        Dictionary<string, string> binItems,
        Dictionary<string, EmbeddedImageInfo> embeddedImages,
        ref int nextRelId,
        ref int nextDocPrId)
    {
        XElement? imgEl = picEl.Descendants().FirstOrDefault(e => e.Name.LocalName == "img");
        string? binId = imgEl?.Attribute("binaryItemIDRef")?.Value;
        if (string.IsNullOrEmpty(binId)) return null;

        if (!embeddedImages.TryGetValue(binId, out EmbeddedImageInfo? info))
        {
            if (!binItems.TryGetValue(binId, out string? entryPath)) return null;
            ZipArchiveEntry? zipEntry = FindEntry(srcZip, entryPath);
            if (zipEntry is null) return null;

            string ext = Path.GetExtension(entryPath).TrimStart('.').ToLowerInvariant();
            if (string.IsNullOrEmpty(ext)) ext = "png";
            if (ext == "jpeg") ext = "jpg";

            using var ms = new MemoryStream();
            using (Stream s = zipEntry.Open())
                s.CopyTo(ms);
            byte[] bytes = ms.ToArray();
            if (bytes.Length == 0) return null;

            string relId = $"rId{nextRelId++}";
            string mediaPath = $"word/media/image{nextRelId - 1}.{ext}";
            info = new EmbeddedImageInfo
            {
                RelId = relId,
                MediaPath = mediaPath,
                Extension = ext,
                Bytes = bytes
            };
            embeddedImages[binId] = info;
        }

        // Convert HWPUNIT (1/7200 inch) to EMU (914400 / inch => * 127)
        XElement? szEl = picEl.Elements().FirstOrDefault(e => e.Name.LocalName == "curSz")
                         ?? picEl.Elements().FirstOrDefault(e => e.Name.LocalName == "sz")
                         ?? picEl.Elements().FirstOrDefault(e => e.Name.LocalName == "orgSz");

        long cx = 3600000; // ~4 in default
        long cy = 2400000;
        if (szEl is not null &&
            long.TryParse(szEl.Attribute("width")?.Value, out long hw) &&
            long.TryParse(szEl.Attribute("height")?.Value, out long hh) &&
            hw > 0 && hh > 0)
        {
            cx = hw * 127L;
            cy = hh * 127L;
            // Clamp to A4 printable width (~6.27 in = 5730000 EMU)
            const long maxCx = 5730000L;
            if (cx > maxCx)
            {
                double scale = (double)maxCx / cx;
                cx = maxCx;
                cy = Math.Max(10000L, (long)Math.Round(cy * scale));
            }
        }

        int docPrId = nextDocPrId++;
        var drawing = new XElement(
            W + "drawing",
            new XElement(
                WP + "inline",
                new XAttribute("distT", "0"),
                new XAttribute("distB", "0"),
                new XAttribute("distL", "0"),
                new XAttribute("distR", "0"),
                new XElement(WP + "extent", new XAttribute("cx", cx), new XAttribute("cy", cy)),
                new XElement(WP + "docPr", new XAttribute("id", docPrId), new XAttribute("name", $"Picture {docPrId}")),
                new XElement(
                    A + "graphic",
                    new XElement(
                        A + "graphicData",
                        new XAttribute("uri", PIC.NamespaceName),
                        new XElement(
                            PIC + "pic",
                            new XElement(
                                PIC + "nvPicPr",
                                new XElement(PIC + "cNvPr", new XAttribute("id", docPrId), new XAttribute("name", $"image{docPrId}.{info.Extension}")),
                                new XElement(PIC + "cNvPicPr")),
                            new XElement(
                                PIC + "blipFill",
                                new XElement(A + "blip", new XAttribute(R + "embed", info.RelId)),
                                new XElement(A + "stretch", new XElement(A + "fillRect"))),
                            new XElement(
                                PIC + "spPr",
                                new XElement(A + "xfrm",
                                    new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)),
                                    new XElement(A + "ext", new XAttribute("cx", cx), new XAttribute("cy", cy))),
                                new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))))))));

        return new XElement(W + "r", drawing);
    }

    private static XElement ConvertHwpxTable(
        XElement hwpxTbl,
        Dictionary<string, CharStyle> charStyles,
        Dictionary<string, ParaStyle> paraStyles,
        Dictionary<string, BorderFillStyle> borderFills,
        ZipArchive srcZip,
        Dictionary<string, string> binItems,
        Dictionary<string, EmbeddedImageInfo> embeddedImages,
        ref int nextRelId,
        ref int nextDocPrId)
    {
        string? tblBfId = hwpxTbl.Attribute("borderFillIDRef")?.Value;
        string tblBorderColor = tblBfId is not null && borderFills.TryGetValue(tblBfId, out BorderFillStyle? tbf) && !string.IsNullOrEmpty(tbf.BorderColorHex)
            ? tbf.BorderColorHex
            : "888888";

        var tblProps = new XElement(
            W + "tblPr",
            new XElement(W + "tblBorders",
                new XElement(W + "top", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "color", tblBorderColor)),
                new XElement(W + "left", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "color", tblBorderColor)),
                new XElement(W + "bottom", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "color", tblBorderColor)),
                new XElement(W + "right", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "color", tblBorderColor)),
                new XElement(W + "insideH", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "color", tblBorderColor)),
                new XElement(W + "insideV", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "color", tblBorderColor))));

        var wTbl = new XElement(W + "tbl", tblProps);

        foreach (XElement tr in hwpxTbl.Elements().Where(e => e.Name.LocalName == "tr"))
        {
            var wTr = new XElement(W + "tr");
            foreach (XElement tc in tr.Elements().Where(e => e.Name.LocalName == "tc"))
            {
                var tcProps = new XElement(W + "tcPr");

                XElement? cellSz = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "cellSz");
                if (cellSz is not null && long.TryParse(cellSz.Attribute("width")?.Value, out long cw) && cw > 0)
                    tcProps.Add(new XElement(W + "tcW", new XAttribute(W + "w", HwpUnitToTwips(cw)), new XAttribute(W + "type", "dxa")));

                XElement? spanEl = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "cellSpan");
                if (spanEl is not null && int.TryParse(spanEl.Attribute("colSpan")?.Value, out int colSpan) && colSpan > 1)
                    tcProps.Add(new XElement(W + "gridSpan", new XAttribute(W + "val", colSpan)));

                string? bfId = tc.Attribute("borderFillIDRef")?.Value;
                if (bfId is not null && borderFills.TryGetValue(bfId, out BorderFillStyle? bf) && !string.IsNullOrEmpty(bf.FillColorHex))
                {
                    tcProps.Add(new XElement(W + "shd",
                        new XAttribute(W + "val", "clear"),
                        new XAttribute(W + "color", "auto"),
                        new XAttribute(W + "fill", bf.FillColorHex)));
                }

                var cellBody = new List<XElement>();
                XElement? subList = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "subList");
                if (subList is not null)
                {
                    foreach (XElement cellP in subList.Elements().Where(e => e.Name.LocalName == "p"))
                    {
                        AppendHwpxParagraph(
                            cellP,
                            cellBody,
                            charStyles,
                            paraStyles,
                            borderFills,
                            srcZip,
                            binItems,
                            embeddedImages,
                            ref nextRelId,
                            ref nextDocPrId);
                    }
                }
                if (cellBody.Count == 0)
                    cellBody.Add(new XElement(W + "p"));

                var wTc = new XElement(W + "tc");
                if (tcProps.HasElements)
                    wTc.Add(tcProps);
                wTc.Add(cellBody);
                wTr.Add(wTc);
            }
            wTbl.Add(wTr);
        }

        return wTbl;
    }

    private static void WriteZipText(ZipArchive zip, string entryName, string content)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using Stream stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content.Trim());
    }

    private static void WriteZipXml(ZipArchive zip, string entryName, XDocument doc)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using Stream stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        doc.Save(writer, SaveOptions.DisableFormatting);
    }

    private static Task<ConversionResult> RunOnStaAsync(Func<ConversionResult> work, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<ConversionResult>();
        var thread = new Thread(() =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                tcs.TrySetResult(work());
            }
            catch (OperationCanceledException)
            {
                tcs.TrySetResult(new ConversionResult(false, null, "사용자에 의해 중단됨"));
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(new ConversionResult(false, null, ex.Message));
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
