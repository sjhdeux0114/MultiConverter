using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using HwpLib.Object;
using HwpLib.Object.BodyText;
using HwpLib.Object.BodyText.Control;
using HwpLib.Object.BodyText.Control.CtrlHeader;
using HwpLib.Object.BodyText.Control.Gso;
using HwpLib.Object.BodyText.Control.Gso.ShapeComponent;
using HwpLib.Object.BodyText.Control.SectionDefine;
using HwpLib.Object.BodyText.Control.Table;
using HwpLib.Object.BodyText.Paragraph;
using HwpLib.Object.DocInfo;
using HwpLib.Object.DocInfo.BinData;
using HwpLib.Object.DocInfo.BorderFill;
using HwpLib.Object.DocInfo.BorderFill.FillInfo;
using HwpLib.Object.DocInfo.CharShape;
using HwpLib.Object.DocInfo.ParaShape;
using HwpLib.Tool.BlankFileMaker;
using HwpLib.Writer;

namespace MultiConverter.Services;

/// <summary>
/// Clean-room pure .NET HWPX -> HWP 5.0 writer modeled directly on neolord0/hwp2hwpx
/// mapping principles and powered by HwpLibSharp (zero dependency on hwp.exe).
/// </summary>
public static partial class NativeHwpWriter
{
    private const uint A4PrintableWidth = 42000u;
    // Set bit 0 (LikeWord = true) so tables, shapes, and charts flow cleanly in document order without overlapping at (0,0)
    private const uint DefaultCtrlTableProp = 0x082A2211u;
    private const uint DefaultCtrlPictureProp = 0x040A6001u;
    private const uint DefaultPicShapeCompProp = 0x24080000u;
    private const uint GsoPictureId = 0x24706963u; // "$pic"

    [GeneratedRegex(@"^Contents/section(\d+)\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex SectionXmlRegex();

    private sealed record HwpxCharStyle(bool Bold, bool Italic, bool Underline, bool Strikeout, int BaseSize, byte R, byte G, byte B);
    private sealed record HwpxParaStyle(Alignment Align, int LineSpacePercent, int SpaceBefore, int SpaceAfter);
    private sealed record HwpxBorderFillStyle(bool HasBorder, uint BorderColorBgr, bool HasFill, uint FillColorBgr);

    private sealed class ConvertContext
    {
        public required HWPFile HwpFile { get; init; }
        public required ZipArchive SrcZip { get; init; }
        public required Dictionary<string, HwpxCharStyle> CharStyles { get; init; }
        public required Dictionary<string, HwpxParaStyle> ParaStyles { get; init; }
        public required Dictionary<string, HwpxBorderFillStyle> BorderFills { get; init; }
        public required Dictionary<string, string> BinItemPaths { get; init; }
        public Dictionary<string, int> CharShapeMap { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> ParaShapeMap { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> BorderFillMap { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> BinDataMap { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int DefaultParaShapeId { get; init; }
        public int DefaultStyleId { get; init; }
        public int DefaultTableBorderFillId { get; init; }
        public uint NextParaInstanceId { get; set; } = 1;
        public uint NextTableInstanceId { get; set; } = 0x10000001u;
        public uint NextPicInstanceId { get; set; } = 0x20000001u;
    }

    public static void WriteHwp5FromHwpx(string hwpxPath, string hwpPath)
    {
        string? dir = Path.GetDirectoryName(hwpPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        HWPFile hwpFile = BlankFileMaker.Make();
        Section section = hwpFile.BodyText.SectionList[0];
        Paragraph firstPara = section.GetParagraph(0);
        int defaultTableBfId = CreateDefaultTableBorderFill(hwpFile);

        using var srcZip = ZipFile.OpenRead(hwpxPath);
        var ctx = new ConvertContext
        {
            HwpFile = hwpFile,
            SrcZip = srcZip,
            CharStyles = ReadCharStyles(srcZip),
            ParaStyles = ReadParaStyles(srcZip),
            BorderFills = ReadBorderFills(srcZip),
            BinItemPaths = ReadBinItemPaths(srcZip),
            DefaultParaShapeId = firstPara.Header.ParaShapeId,
            DefaultStyleId = firstPara.Header.StyleId,
            DefaultTableBorderFillId = defaultTableBfId
        };

        List<ZipArchiveEntry> sections = ResolveOrderedSections(srcZip);
        if (sections.Count > 0)
            hwpFile.DocInfo.DocumentProperties.SectionCount = sections.Count;

        for (int sIdx = 0; sIdx < sections.Count; sIdx++)
        {
            using Stream stream = sections[sIdx].Open();
            XDocument doc = XDocument.Load(stream);
            XElement? root = doc.Root;
            if (root is null) continue;

            Section targetSection;
            Paragraph secFirstPara;
            if (sIdx == 0)
            {
                targetSection = section;
                secFirstPara = firstPara;
            }
            else
            {
                targetSection = hwpFile.BodyText.AddNewSection();
                // Insert clean section-header paragraph carrying required secd/cold controls
                HWPFile blankForSec = BlankFileMaker.Make();
                secFirstPara = blankForSec.BodyText.SectionList[0].GetParagraph(0).Clone();
                secFirstPara.Header.ParaShapeId = ctx.DefaultParaShapeId;
                secFirstPara.Header.StyleId = (short)ctx.DefaultStyleId;
                secFirstPara.Header.InstanceID = ctx.NextParaInstanceId++;
                targetSection.InsertParagraph(0, secFirstPara);
            }

            ApplySectionPageDef(secFirstPara, root);

            bool usedSecFirst = false;
            foreach (XElement hwpxP in root.Elements().Where(e => e.Name.LocalName == "p"))
            {
                if (!usedSecFirst)
                {
                    ConvertParagraph(secFirstPara, hwpxP, ctx, isExistingFirst: true);
                    usedSecFirst = true;
                }
                else
                {
                    Paragraph p = CreateNewParagraph(targetSection, ctx);
                    ConvertParagraph(p, hwpxP, ctx, isExistingFirst: false);
                }
            }
        }

        HWPWriter.ToFile(hwpFile, hwpPath);
    }

    public static void WriteHwp5FromParagraphs(string outputPath, IReadOnlyList<string> paragraphs)
    {
        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        HWPFile hwpFile = BlankFileMaker.Make();
        Section section = hwpFile.BodyText.SectionList[0];
        Paragraph first = section.GetParagraph(0);

        for (int i = 0; i < paragraphs.Count; i++)
        {
            string text = SanitizeText(paragraphs[i]);
            if (i == 0)
            {
                if (text.Length > 0)
                {
                    if (first.Text is null) first.CreateText();
                    first.Text!.AddString(text);
                }
            }
            else
            {
                Paragraph p = section.AddNewParagraph();
                p.Header.ParaShapeId = first.Header.ParaShapeId;
                p.Header.StyleId = first.Header.StyleId;
                p.Header.InstanceID = (uint)(i + 1);
                p.Header.IsMergedByTrack = 0;
                p.CreateCharShape();
                p.CharShape!.AddParaCharShape(0, 0);
                p.Header.CharShapeCount = 1;
                if (text.Length > 0)
                {
                    p.CreateText();
                    p.Text!.AddString(text);
                }
            }
        }

        HWPWriter.ToFile(hwpFile, outputPath);
    }

    private static Paragraph CreateNewParagraph(IParagraphList list, ConvertContext ctx)
    {
        Paragraph p = list.AddNewParagraph();
        p.Header.ParaShapeId = ctx.DefaultParaShapeId;
        p.Header.StyleId = (short)ctx.DefaultStyleId;
        p.Header.DivideSort.IsDivideSection = false;
        p.Header.DivideSort.IsDivideMultiColumn = false;
        p.Header.DivideSort.IsDividePage = false;
        p.Header.DivideSort.IsDivideColumn = false;
        p.Header.CharShapeCount = 1;
        p.Header.RangeTagCount = 0;
        p.Header.LineAlignCount = 1;
        p.Header.InstanceID = ctx.NextParaInstanceId++;
        p.Header.IsMergedByTrack = 0;
        p.CreateCharShape();
        return p;
    }

    private static void ConvertParagraph(Paragraph p, XElement hwpxP, ConvertContext ctx, bool isExistingFirst)
    {
        p.Header.ParaShapeId = GetOrCreateParaShape(ctx, hwpxP.Attribute("paraPrIDRef")?.Value);

        int charPos = 0;
        if (isExistingFirst && p.Text is not null)
        {
            foreach (var ch in p.Text.CharList)
            {
                // Skip trailing paragraph break (0x000D) because AddString inserts before it.
                if (ch.Code == 0x000D) continue;
                charPos += ch.CharSize;
            }
        }

        var styleRuns = new List<(int Pos, int ShapeId)>();
        bool addedControl = false;

        foreach (XElement run in hwpxP.Elements().Where(e => e.Name.LocalName == "run"))
        {
            int shapeId = GetOrCreateCharShape(ctx, run.Attribute("charPrIDRef")?.Value);

            foreach (XElement child in run.Elements())
            {
                string local = child.Name.LocalName;
                if (local == "t")
                {
                    foreach (XNode node in child.Nodes())
                    {
                        if (node is XText txt && txt.Value.Length > 0)
                        {
                            string s = SanitizeText(txt.Value);
                            if (s.Length == 0) continue;
                            EnsureParaText(p).AddString(s);
                            styleRuns.Add((charPos, shapeId));
                            charPos += s.Length;
                        }
                        else if (node is XElement el && el.Name.LocalName is "tab" or "lineBreak")
                        {
                            string s = el.Name.LocalName == "tab" ? "    " : " ";
                            EnsureParaText(p).AddString(s);
                            styleRuns.Add((charPos, shapeId));
                            charPos += s.Length;
                        }
                    }
                }
                else if (local == "equation")
                {
                    string script = SanitizeText(child.Elements().FirstOrDefault(e => e.Name.LocalName == "script")?.Value ?? "");
                    if (script.Length > 0)
                    {
                        EnsureParaText(p).AddString(script);
                        styleRuns.Add((charPos, shapeId));
                        charPos += script.Length;
                    }
                }
                else if (local == "tbl")
                {
                    if (TryAddTable(p, child, ctx))
                    {
                        addedControl = true;
                        styleRuns.Add((charPos, shapeId));
                        charPos += 8;
                    }
                }
                else if (local == "pic")
                {
                    if (TryAddEmbeddedPicture(p, child, ctx))
                    {
                        addedControl = true;
                        styleRuns.Add((charPos, shapeId));
                        charPos += 8;
                    }
                }
                else if (local == "chart" || child.Attribute("chartIDRef") is not null)
                {
                    string? chartRef = child.Attribute("chartIDRef")?.Value;
                    if (!string.IsNullOrEmpty(chartRef) && TryAddChartPicture(p, chartRef, ctx))
                    {
                        addedControl = true;
                        styleRuns.Add((charPos, shapeId));
                        charPos += 8;
                    }
                }
                else if (local == "switch")
                {
                    string? chartRef = child.Descendants().FirstOrDefault(e => e.Attribute("chartIDRef") is not null)?.Attribute("chartIDRef")?.Value;
                    if (!string.IsNullOrEmpty(chartRef) && TryAddChartPicture(p, chartRef, ctx))
                    {
                        addedControl = true;
                        styleRuns.Add((charPos, shapeId));
                        charPos += 8;
                    }
                }
                else if (local is "rect" or "ellipse" or "polygon" or "line" or "connectLine" or "arc" or "curve")
                {
                    byte[]? png = HwpxGraphicRenderer.RenderShapeToPng(child, out uint hw, out uint hh);
                    if (png is not null && TryAddPngPicture(p, png, hw, hh, ctx))
                    {
                        addedControl = true;
                        styleRuns.Add((charPos, shapeId));
                        charPos += 8;
                    }
                }
            }
        }

        if (addedControl)
            p.Header.ControlMask.Value |= 0x800u;

        // Reconcile CharShape runs cleanly
        if (isExistingFirst && p.CharShape is not null)
        {
            int lastShape = 0;
            foreach (var (pos, sId) in styleRuns)
            {
                if (sId != lastShape)
                {
                    p.CharShape.AddParaCharShape(pos, sId);
                    lastShape = sId;
                }
            }
            p.Header.CharShapeCount = Math.Max(1, p.CharShape.PositionShapeIdPairList.Count);
        }
        else if (!isExistingFirst && p.CharShape is not null)
        {
            if (styleRuns.Count == 0)
            {
                p.CharShape.AddParaCharShape(0, 0);
            }
            else
            {
                int lastShape = -1;
                foreach (var (pos, sId) in styleRuns)
                {
                    if (pos == 0 || sId != lastShape)
                    {
                        p.CharShape.AddParaCharShape(pos, sId);
                        lastShape = sId;
                    }
                }
            }
            p.Header.CharShapeCount = Math.Max(1, p.CharShape.PositionShapeIdPairList.Count);
        }

        // Populate a valid LineSeg matching the paragraph's tallest run/control
        // (Hancom 2014 crashes on open when LineSeg is missing).
        if (!isExistingFirst)
        {
            p.CreateLineSeg();
            var seg = p.LineSeg!.AddNewLineSegItem();
            seg.TextStartPosition = 0;
            seg.LineVerticalPosition = 0;
            seg.LineHeight = 1000;
            seg.TextPartHeight = 1000;
            seg.DistanceBaseLineToLineVerticalPosition = 850;
            seg.LineSpace = 600;
            seg.StartPositionFromColumn = 0;
            seg.SegmentWidth = 42000;
            seg.Tag.Value = 393216u;
            p.Header.LineAlignCount = 1;
        }
    }

    private static bool TryAddTable(Paragraph parent, XElement hwpxTbl, ConvertContext ctx)
    {
        var hwpxRows = hwpxTbl.Elements().Where(e => e.Name.LocalName == "tr").ToList();
        if (hwpxRows.Count == 0) return false;

        int rowCount = hwpxRows.Count;
        int colCount = Math.Max(1, hwpxRows.Max(tr => tr.Elements().Where(e => e.Name.LocalName == "tc").Sum(tc =>
        {
            XElement? sp = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "cellSpan");
            return sp is not null && int.TryParse(sp.Attribute("colSpan")?.Value, out int cs) && cs > 1 ? cs : 1;
        })));

        uint tableW = A4PrintableWidth;
        uint tableH = (uint)(rowCount * 2400);
        XElement? szEl = hwpxTbl.Elements().FirstOrDefault(e => e.Name.LocalName == "sz");
        if (szEl is not null)
        {
            if (uint.TryParse(szEl.Attribute("width")?.Value, out uint w) && w > 0)
                tableW = Math.Clamp(w, 4000u, A4PrintableWidth);
            if (uint.TryParse(szEl.Attribute("height")?.Value, out uint h) && h > 0)
                tableH = Math.Max(1200u, h);
        }

        try
        {
            var ctrlObj = parent.AddNewControl(ControlType.Table);
            if (ctrlObj is not ControlTable tblCtrl) return false;

            EnsureParaText(parent).AddExtendCharForTable();

            CtrlHeaderGso hdr = (CtrlHeaderGso)tblCtrl.GetHeader()!;
            hdr.Property.Value = DefaultCtrlTableProp;
            hdr.Width = tableW;
            hdr.Height = tableH;
            hdr.InstanceId = ctx.NextTableInstanceId++;
            hdr.OutterMarginLeft = 283;
            hdr.OutterMarginRight = 283;
            hdr.OutterMarginTop = 283;
            hdr.OutterMarginBottom = 283;

            Table table = tblCtrl.Table;
            table.Property.DivideAtPageBoundary = DivideAtPageBoundary.DivideByCell;
            table.Property.AutoRepeatTitleRow = false;
            table.RowCount = rowCount;
            table.ColumnCount = colCount;
            table.CellSpacing = 0;
            table.LeftInnerMargin = 510;
            table.RightInnerMargin = 510;
            table.TopInnerMargin = 141;
            table.BottomInnerMargin = 141;
            table.BorderFillId = ctx.DefaultTableBorderFillId;

            for (int r = 0; r < hwpxRows.Count; r++)
            {
                Row row = tblCtrl.AddNewRow();
                var tcs = hwpxRows[r].Elements().Where(e => e.Name.LocalName == "tc").ToList();
                table.AddCellCountOfRow(tcs.Count);

                int fallbackCol = 0;
                foreach (XElement tc in tcs)
                {
                    Cell cell = row.AddNewCell();
                    ListHeaderForCell lh = cell.ListHeader;

                    int colSpan = 1, rowSpan = 1;
                    XElement? spanEl = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "cellSpan");
                    if (spanEl is not null)
                    {
                        if (int.TryParse(spanEl.Attribute("colSpan")?.Value, out int cs) && cs > 1) colSpan = Math.Min(cs, colCount);
                        if (int.TryParse(spanEl.Attribute("rowSpan")?.Value, out int rs) && rs > 1) rowSpan = Math.Min(rs, rowCount - r);
                    }

                    int colAddr = fallbackCol, rowAddr = r;
                    XElement? addrEl = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "cellAddr");
                    if (addrEl is not null)
                    {
                        if (int.TryParse(addrEl.Attribute("colAddr")?.Value, out int ca) && ca >= 0) colAddr = ca;
                        if (int.TryParse(addrEl.Attribute("rowAddr")?.Value, out int ra) && ra >= 0) rowAddr = ra;
                    }

                    long cellW = Math.Max(1000L, (long)tableW * colSpan / colCount);
                    long cellH = 2200L;
                    XElement? cellSzEl = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "cellSz");
                    if (cellSzEl is not null)
                    {
                        if (long.TryParse(cellSzEl.Attribute("width")?.Value, out long cw) && cw > 0)
                            cellW = Math.Clamp(cw, 800L, tableW);
                        if (long.TryParse(cellSzEl.Attribute("height")?.Value, out long ch) && ch > 0)
                            cellH = Math.Max(800L, ch);
                    }

                    lh.ColIndex = colAddr;
                    lh.RowIndex = rowAddr;
                    lh.ColSpan = colSpan;
                    lh.RowSpan = rowSpan;
                    lh.Width = cellW;
                    lh.Height = cellH;
                    lh.LeftMargin = 510;
                    lh.RightMargin = 510;
                    lh.TopMargin = 141;
                    lh.BottomMargin = 141;
                    lh.BorderFillId = GetOrCreateBorderFill(ctx, tc.Attribute("borderFillIDRef")?.Value);
                    lh.TextWidth = Math.Max(200L, cellW - 1020L);

                    XElement? subList = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "subList");
                    int paraCount = 0;
                    if (subList is not null)
                    {
                        foreach (XElement cellP in subList.Elements().Where(e => e.Name.LocalName == "p"))
                        {
                            Paragraph cp = CreateNewParagraph(cell.ParagraphList, ctx);
                            ConvertParagraph(cp, cellP, ctx, isExistingFirst: false);
                            paraCount++;
                        }
                    }
                    if (paraCount == 0)
                    {
                        Paragraph empty = CreateNewParagraph(cell.ParagraphList, ctx);
                        empty.CharShape!.AddParaCharShape(0, 0);
                        empty.Header.CharShapeCount = 1;
                        paraCount = 1;
                    }
                    lh.ParaCount = paraCount;
                    fallbackCol = colAddr + colSpan;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryAddEmbeddedPicture(Paragraph parent, XElement picEl, ConvertContext ctx)
    {
        XElement? imgEl = picEl.Descendants().FirstOrDefault(e => e.Name.LocalName == "img");
        string? binId = imgEl?.Attribute("binaryItemIDRef")?.Value;
        if (string.IsNullOrEmpty(binId)) return false;

        int hwpBinId = GetOrRegisterBinData(ctx, binId);
        if (hwpBinId <= 0) return false;

        XElement? szEl = picEl.Elements().FirstOrDefault(e => e.Name.LocalName == "curSz")
                         ?? picEl.Elements().FirstOrDefault(e => e.Name.LocalName == "sz")
                         ?? picEl.Elements().FirstOrDefault(e => e.Name.LocalName == "orgSz");
        uint w = 28000u, h = 18000u;
        if (szEl is not null)
        {
            if (uint.TryParse(szEl.Attribute("width")?.Value, out uint sw) && sw > 0) w = sw;
            if (uint.TryParse(szEl.Attribute("height")?.Value, out uint sh) && sh > 0) h = sh;
        }

        if (w > A4PrintableWidth)
        {
            double scale = (double)A4PrintableWidth / w;
            w = A4PrintableWidth;
            h = Math.Max(500u, (uint)Math.Round(h * scale));
        }

        return AttachPictureControl(parent, hwpBinId, w, h, ctx);
    }

    private static bool TryAddChartPicture(Paragraph parent, string chartRef, ConvertContext ctx)
    {
        byte[]? png = HwpxGraphicRenderer.RenderChartToPng(ctx.SrcZip, chartRef);
        return png is not null && TryAddPngPicture(parent, png, 32250u, 18750u, ctx);
    }

    private static bool TryAddPngPicture(Paragraph parent, byte[] pngBytes, uint w, uint h, ConvertContext ctx)
    {
        if (pngBytes.Length == 0) return false;

        int nextIndex = ctx.HwpFile.BinData.EmbeddedBinaryDataList.Count + 1;
        string streamName = $"BIN{nextIndex:X4}.png";
        ctx.HwpFile.BinData.AddNewEmbeddedBinaryData(streamName, pngBytes, BinDataCompress.ByStorageDefault);

        BinDataInfo bd = ctx.HwpFile.DocInfo.AddNewBinData();
        bd.Property.Type = BinDataType.Embedding;
        bd.Property.Compress = BinDataCompress.ByStorageDefault;
        bd.Property.State = BinDataState.NotAccess;
        bd.BinDataId = nextIndex;
        bd.ExtensionForEmbedding = "png";

        if (w > A4PrintableWidth)
        {
            double scale = (double)A4PrintableWidth / w;
            w = A4PrintableWidth;
            h = Math.Max(500u, (uint)Math.Round(h * scale));
        }

        return AttachPictureControl(parent, nextIndex, w, h, ctx);
    }

    private static bool AttachPictureControl(Paragraph parent, int binItemId, uint w, uint h, ConvertContext ctx)
    {
        try
        {
            var gso = parent.AddNewGsoControl(GsoControlType.Picture);
            if (gso is not ControlPicture picCtrl) return false;

            EnsureParaText(parent).AddExtendCharForGSO();

            CtrlHeaderGso? hdr = picCtrl.GetHeader();
            if (hdr is null) return false;
            hdr.Property.Value = DefaultCtrlPictureProp;
            hdr.Width = w;
            hdr.Height = h;
            hdr.OutterMarginTop = 283;
            hdr.OutterMarginBottom = 283;
            hdr.InstanceId = ctx.NextPicInstanceId++;

            ShapeComponentNormal sc = (ShapeComponentNormal)picCtrl.ShapeComponent;
            sc.GsoId = GsoPictureId;
            sc.OffsetX = 0;
            sc.OffsetY = 0;
            sc.GroupingCount = 0;
            sc.LocalFileVersion = 1;
            sc.WidthAtCreate = (int)w;
            sc.HeightAtCreate = (int)h;
            sc.WidthAtCurrent = (int)w;
            sc.HeightAtCurrent = (int)h;
            sc.RotateAngle = 0;
            sc.RotateXCenter = (int)(w / 2);
            sc.RotateYCenter = (int)(h / 2);
            sc.Property.Value = DefaultPicShapeCompProp;

            // 6-element affine identity matrices (indices 0..5)
            sc.RenderingInfo.TranslationMatrix.SetValue(0, 1.0);
            sc.RenderingInfo.TranslationMatrix.SetValue(4, 1.0);
            var pair = sc.RenderingInfo.AddNewScaleRotateMatrixPair();
            pair.ScaleMatrix.SetValue(0, 1.0);
            pair.ScaleMatrix.SetValue(4, 1.0);
            pair.RotateMatrix.SetValue(0, 1.0);
            pair.RotateMatrix.SetValue(4, 1.0);

            var scp = picCtrl.ShapeComponentPicture;
            scp.BorderColor.Value = 0;
            scp.BorderThickness = 0;
            scp.LeftTop.X = 0; scp.LeftTop.Y = 0;
            scp.RightTop.X = w; scp.RightTop.Y = 0;
            scp.LeftBottom.X = 0; scp.LeftBottom.Y = h;
            scp.RightBottom.X = w; scp.RightBottom.Y = h;
            scp.LeftAfterCutting = 0;
            scp.TopAfterCutting = 0;
            scp.RightAfterCutting = (int)w;
            scp.BottomAfterCutting = (int)h;
            scp.PictureInfo.BinItemID = binItemId;
            scp.PictureInfo.Effect = HwpLib.Object.DocInfo.BorderFill.FillInfo.PictureEffect.RealPicture;
            scp.ImageWidth = w;
            scp.ImageHeight = h;
            scp.InstanceId = hdr.InstanceId;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static HwpLib.Object.BodyText.Paragraph.Text.ParaText EnsureParaText(Paragraph p)
    {
        if (p.Text is null) p.CreateText();
        return p.Text!;
    }

    private static int GetOrRegisterBinData(ConvertContext ctx, string hwpxBinId)
    {
        if (ctx.BinDataMap.TryGetValue(hwpxBinId, out int existing))
            return existing;
        if (!ctx.BinItemPaths.TryGetValue(hwpxBinId, out string? entryPath))
            return 0;

        ZipArchiveEntry? zipEntry = ctx.SrcZip.Entries
            .FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), entryPath, StringComparison.OrdinalIgnoreCase));
        if (zipEntry is null) return 0;

        string ext = Path.GetExtension(entryPath).TrimStart('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(ext)) ext = "png";
        if (ext == "jpeg") ext = "jpg";

        using var ms = new MemoryStream();
        using (Stream s = zipEntry.Open())
            s.CopyTo(ms);
        byte[] bytes = ms.ToArray();
        if (bytes.Length == 0) return 0;

        int nextIndex = ctx.HwpFile.BinData.EmbeddedBinaryDataList.Count + 1;
        string streamName = $"BIN{nextIndex:X4}.{ext}";
        ctx.HwpFile.BinData.AddNewEmbeddedBinaryData(streamName, bytes, BinDataCompress.ByStorageDefault);

        BinDataInfo bd = ctx.HwpFile.DocInfo.AddNewBinData();
        bd.Property.Type = BinDataType.Embedding;
        bd.Property.Compress = BinDataCompress.ByStorageDefault;
        bd.Property.State = BinDataState.NotAccess;
        bd.BinDataId = nextIndex;
        bd.ExtensionForEmbedding = ext;

        ctx.BinDataMap[hwpxBinId] = nextIndex;
        return nextIndex;
    }

    private static int GetOrCreateCharShape(ConvertContext ctx, string? refId)
    {
        if (string.IsNullOrEmpty(refId)) return 0;
        if (ctx.CharShapeMap.TryGetValue(refId, out int existing)) return existing;
        if (!ctx.CharStyles.TryGetValue(refId, out HwpxCharStyle? st)) return 0;

        CharShapeInfo cs = ctx.HwpFile.DocInfo.AddNewCharShape();
        cs.FaceNameIds.SetArray([0, 0, 0, 0, 0, 0, 0]);
        cs.Ratios.SetArray([100, 100, 100, 100, 100, 100, 100]);
        cs.CharSpaces.SetArray([0, 0, 0, 0, 0, 0, 0]);
        cs.RelativeSizes.SetArray([100, 100, 100, 100, 100, 100, 100]);
        cs.CharOffsets.SetArray([0, 0, 0, 0, 0, 0, 0]);
        cs.BaseSize = st.BaseSize;
        cs.Property.IsBold = st.Bold;
        cs.Property.IsItalic = st.Italic;
        cs.Property.IsStrikeLine = st.Strikeout;
        cs.Property.UnderLineSort = st.Underline ? UnderLineSort.Bottom : UnderLineSort.None;
        cs.CharColor.Value = (uint)(st.R | (st.G << 8) | (st.B << 16));
        cs.ShadeColor.Value = 0xFFFFFFFFu;
        cs.ShadowColor.Value = 0x00C0C0C0u;
        cs.BorderFillId = 1;

        int id = ctx.HwpFile.DocInfo.CharShapeList.Count - 1;
        ctx.CharShapeMap[refId] = id;
        return id;
    }

    private static int GetOrCreateParaShape(ConvertContext ctx, string? refId)
    {
        if (string.IsNullOrEmpty(refId)) return ctx.DefaultParaShapeId;
        if (ctx.ParaShapeMap.TryGetValue(refId, out int existing)) return existing;
        if (!ctx.ParaStyles.TryGetValue(refId, out HwpxParaStyle? st)) return ctx.DefaultParaShapeId;

        ParaShapeInfo ps = ctx.HwpFile.DocInfo.AddNewParaShape();
        ps.Property1.Alignment = st.Align;
        ps.Property1.LineSpaceSort = LineSpaceSort.RatioForLetter;
        ps.LineSpace = st.LineSpacePercent;
        ps.LineSpace2 = (uint)st.LineSpacePercent;
        ps.TopParaSpace = st.SpaceBefore;
        ps.BottomParaSpace = st.SpaceAfter;
        ps.BorderFillId = 1;

        int id = ctx.HwpFile.DocInfo.ParaShapeList.Count - 1;
        ctx.ParaShapeMap[refId] = id;
        return id;
    }

    private static int GetOrCreateBorderFill(ConvertContext ctx, string? refId)
    {
        if (string.IsNullOrEmpty(refId)) return ctx.DefaultTableBorderFillId;
        if (ctx.BorderFillMap.TryGetValue(refId, out int existing)) return existing;
        if (!ctx.BorderFills.TryGetValue(refId, out HwpxBorderFillStyle? st)) return ctx.DefaultTableBorderFillId;

        BorderFillInfo bf = ctx.HwpFile.DocInfo.AddNewBorderFill();
        BorderType bt = st.HasBorder ? BorderType.Solid : BorderType.None;
        uint bColor = st.HasBorder ? st.BorderColorBgr : 0x00808080u;
        SetBorder(bf.LeftBorder, bt, bColor);
        SetBorder(bf.RightBorder, bt, bColor);
        SetBorder(bf.TopBorder, bt, bColor);
        SetBorder(bf.BottomBorder, bt, bColor);
        bf.DiagonalBorder.Type = BorderType.None;

        if (st.HasFill)
        {
            bf.FillInfo.Type.HasPatternFill = true;
            bf.FillInfo.CreatePatternFill();
            if (bf.FillInfo.PatternFill is not null)
            {
                bf.FillInfo.PatternFill.PatternType = PatternType.None;
                bf.FillInfo.PatternFill.BackColor.Value = st.FillColorBgr;
                bf.FillInfo.PatternFill.PatternColor.Value = 0xFFFFFFFFu;
            }
        }

        int id = ctx.HwpFile.DocInfo.BorderFillList.Count;
        ctx.BorderFillMap[refId] = id;
        return id;
    }

    private static int CreateDefaultTableBorderFill(HWPFile hwpFile)
    {
        BorderFillInfo bf = hwpFile.DocInfo.AddNewBorderFill();
        SetBorder(bf.LeftBorder, BorderType.Solid, 0x00808080u);
        SetBorder(bf.RightBorder, BorderType.Solid, 0x00808080u);
        SetBorder(bf.TopBorder, BorderType.Solid, 0x00808080u);
        SetBorder(bf.BottomBorder, BorderType.Solid, 0x00808080u);
        bf.DiagonalBorder.Type = BorderType.None;
        return hwpFile.DocInfo.BorderFillList.Count;
    }

    private static void SetBorder(EachBorder b, BorderType type, uint colorBgr)
    {
        b.Type = type;
        b.Thickness = BorderThickness.MM0_12;
        b.Color.Value = colorBgr;
    }

    private static void ApplySectionPageDef(Paragraph secFirstPara, XElement secRoot)
    {
        if (secFirstPara.ControlList is null) return;
        ControlSectionDefine? secd = secFirstPara.ControlList.OfType<ControlSectionDefine>().FirstOrDefault();
        if (secd?.PageDef is null) return;

        XElement? pagePr = secRoot.Descendants().FirstOrDefault(e => e.Name.LocalName == "pagePr");
        if (pagePr is null) return;

        long w = long.TryParse(pagePr.Attribute("width")?.Value, out long pw) && pw > 0 ? pw : 59528L;
        long h = long.TryParse(pagePr.Attribute("height")?.Value, out long ph) && ph > 0 ? ph : 84189L;
        bool landscape = string.Equals(pagePr.Attribute("landscape")?.Value, "NARROWLY", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(pagePr.Attribute("landscape")?.Value, "LANDSCAPE", StringComparison.OrdinalIgnoreCase);

        // In HWP 5.0 PageDef, PaperWidth/PaperHeight are always portrait dimensions; PaperDirection selects Landscape.
        if (w > h) (w, h) = (h, w);

        PageDef pd = secd.PageDef;
        pd.PaperWidth = w;
        pd.PaperHeight = h;
        pd.Property.PaperDirection = landscape ? PaperDirection.Landscape : PaperDirection.Portrait;

        XElement? mg = pagePr.Elements().FirstOrDefault(e => e.Name.LocalName == "margin");
        if (mg is not null)
        {
            if (long.TryParse(mg.Attribute("left")?.Value, out long ml)) pd.LeftMargin = ml;
            if (long.TryParse(mg.Attribute("right")?.Value, out long mr)) pd.RightMargin = mr;
            if (long.TryParse(mg.Attribute("top")?.Value, out long mt)) pd.TopMargin = mt;
            if (long.TryParse(mg.Attribute("bottom")?.Value, out long mb)) pd.BottomMargin = mb;
            if (long.TryParse(mg.Attribute("header")?.Value, out long mh)) pd.HeaderMargin = mh;
            if (long.TryParse(mg.Attribute("footer")?.Value, out long mf)) pd.FooterMargin = mf;
            if (long.TryParse(mg.Attribute("gutter")?.Value, out long mgu)) pd.GutterMargin = mgu;
        }
    }

    private static List<ZipArchiveEntry> ResolveOrderedSections(ZipArchive zip)
    {
        return zip.Entries
            .Select(e => (Entry: e, Match: SectionXmlRegex().Match(e.FullName.Replace('\\', '/'))))
            .Where(x => x.Match.Success)
            .OrderBy(x => int.Parse(x.Match.Groups[1].Value))
            .Select(x => x.Entry)
            .ToList();
    }

    private static Dictionary<string, HwpxCharStyle> ReadCharStyles(ZipArchive zip)
    {
        var map = new Dictionary<string, HwpxCharStyle>(StringComparer.Ordinal);
        ZipArchiveEntry? header = FindEntry(zip, "Contents/header.xml");
        if (header is null) return map;
        try
        {
            using Stream s = header.Open();
            XDocument doc = XDocument.Load(s);
            foreach (XElement cp in doc.Descendants().Where(e => e.Name.LocalName == "charPr"))
            {
                string? id = cp.Attribute("id")?.Value;
                if (string.IsNullOrEmpty(id)) continue;

                int height = int.TryParse(cp.Attribute("height")?.Value, out int h) && h > 0 ? h : 1000;
                bool bold = cp.Elements().Any(e => e.Name.LocalName == "bold");
                bool italic = cp.Elements().Any(e => e.Name.LocalName == "italic");
                XElement? ul = cp.Elements().FirstOrDefault(e => e.Name.LocalName == "underline");
                bool underline = ul is not null && !string.Equals(ul.Attribute("type")?.Value, "NONE", StringComparison.OrdinalIgnoreCase);
                XElement? so = cp.Elements().FirstOrDefault(e => e.Name.LocalName == "strikeout");
                bool strikeout = so is not null && !string.Equals(so.Attribute("shape")?.Value, "NONE", StringComparison.OrdinalIgnoreCase);
                TryParseRgb(cp.Attribute("textColor")?.Value, out byte r, out byte g, out byte b);
                map[id] = new HwpxCharStyle(bold, italic, underline, strikeout, height, r, g, b);
            }
        }
        catch { }
        return map;
    }

    private static Dictionary<string, HwpxParaStyle> ReadParaStyles(ZipArchive zip)
    {
        var map = new Dictionary<string, HwpxParaStyle>(StringComparer.Ordinal);
        ZipArchiveEntry? header = FindEntry(zip, "Contents/header.xml");
        if (header is null) return map;
        try
        {
            using Stream s = header.Open();
            XDocument doc = XDocument.Load(s);
            foreach (XElement pp in doc.Descendants().Where(e => e.Name.LocalName == "paraPr"))
            {
                string? id = pp.Attribute("id")?.Value;
                if (string.IsNullOrEmpty(id)) continue;

                Alignment align = pp.Elements().FirstOrDefault(e => e.Name.LocalName == "align")?.Attribute("horizontal")?.Value?.ToUpperInvariant() switch
                {
                    "CENTER" => Alignment.Center,
                    "RIGHT" => Alignment.Right,
                    "LEFT" => Alignment.Left,
                    "DISTRIBUTE" => Alignment.Divide,
                    _ => Alignment.Justify
                };

                int lsVal = 160;
                XElement? ls = pp.Descendants().FirstOrDefault(e => e.Name.LocalName == "lineSpacing");
                if (ls is not null && int.TryParse(ls.Attribute("value")?.Value, out int v) && v > 0)
                    lsVal = Math.Clamp(v, 50, 500);

                int prev = 0, next = 0;
                XElement? mg = pp.Descendants().FirstOrDefault(e => e.Name.LocalName == "margin");
                if (mg is not null)
                {
                    int.TryParse(mg.Elements().FirstOrDefault(e => e.Name.LocalName == "prev")?.Attribute("value")?.Value, out prev);
                    int.TryParse(mg.Elements().FirstOrDefault(e => e.Name.LocalName == "next")?.Attribute("value")?.Value, out next);
                }
                map[id] = new HwpxParaStyle(align, lsVal, Math.Max(0, prev), Math.Max(0, next));
            }
        }
        catch { }
        return map;
    }

    private static Dictionary<string, HwpxBorderFillStyle> ReadBorderFills(ZipArchive zip)
    {
        var map = new Dictionary<string, HwpxBorderFillStyle>(StringComparer.Ordinal);
        ZipArchiveEntry? header = FindEntry(zip, "Contents/header.xml");
        if (header is null) return map;
        try
        {
            using Stream s = header.Open();
            XDocument doc = XDocument.Load(s);
            foreach (XElement bf in doc.Descendants().Where(e => e.Name.LocalName == "borderFill"))
            {
                string? id = bf.Attribute("id")?.Value;
                if (string.IsNullOrEmpty(id)) continue;

                XElement? left = bf.Elements().FirstOrDefault(e => e.Name.LocalName == "leftBorder");
                bool hasBorder = left is not null && !string.Equals(left.Attribute("type")?.Value, "NONE", StringComparison.OrdinalIgnoreCase);
                uint borderBgr = 0x00808080u;
                if (hasBorder && TryParseRgb(left?.Attribute("color")?.Value, out byte br, out byte bg, out byte bb))
                    borderBgr = (uint)(br | (bg << 8) | (bb << 16));

                XElement? winBrush = bf.Descendants().FirstOrDefault(e => e.Name.LocalName == "winBrush");
                bool hasFill = false;
                uint fillBgr = 0xFFFFFFFFu;
                if (winBrush is not null && TryParseRgb(winBrush.Attribute("faceColor")?.Value, out byte fr, out byte fg, out byte fb))
                {
                    if (!(fr == 255 && fg == 255 && fb == 255))
                    {
                        hasFill = true;
                        fillBgr = (uint)(fr | (fg << 8) | (fb << 16));
                    }
                }
                map[id] = new HwpxBorderFillStyle(hasBorder, borderBgr, hasFill, fillBgr);
            }
        }
        catch { }
        return map;
    }

    private static Dictionary<string, string> ReadBinItemPaths(ZipArchive zip)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ZipArchiveEntry? hpf = FindEntry(zip, "Contents/content.hpf");
        if (hpf is not null)
        {
            try
            {
                using Stream s = hpf.Open();
                XDocument doc = XDocument.Load(s);
                foreach (XElement item in doc.Descendants().Where(e => e.Name.LocalName == "item"))
                {
                    string? id = item.Attribute("id")?.Value;
                    string? href = item.Attribute("href")?.Value;
                    if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(href))
                        map[id] = href.Replace('\\', '/');
                }
            }
            catch { }
        }
        foreach (ZipArchiveEntry e in zip.Entries)
        {
            string norm = e.FullName.Replace('\\', '/');
            if (norm.StartsWith("BinData/", StringComparison.OrdinalIgnoreCase))
                map.TryAdd(Path.GetFileNameWithoutExtension(norm), norm);
        }
        return map;
    }

    private static ZipArchiveEntry? FindEntry(ZipArchive zip, string path) =>
        zip.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), path, StringComparison.OrdinalIgnoreCase));

    private static bool TryParseRgb(string? raw, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw, "none", StringComparison.OrdinalIgnoreCase))
            return false;
        string clean = raw.Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..];
        if (clean.Length != 6) return false;
        return byte.TryParse(clean[..2], NumberStyles.HexNumber, null, out r)
               && byte.TryParse(clean[2..4], NumberStyles.HexNumber, null, out g)
               && byte.TryParse(clean[4..6], NumberStyles.HexNumber, null, out b);
    }

    private static string SanitizeText(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        return input.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Replace("\t", "    ");
    }
}
