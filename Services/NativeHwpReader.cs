using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using HwpLib.Object;
using HwpLib.Object.BodyText;
using HwpLib.Object.BodyText.Control;
using HwpLib.Object.BodyText.Control.Gso;
using HwpLib.Object.BodyText.Control.SectionDefine;
using HwpLib.Object.BodyText.Control.Table;
using HwpLib.Object.BodyText.Paragraph;
using HwpLib.Object.DocInfo;
using HwpLib.Object.DocInfo.BorderFill;
using HwpLib.Object.DocInfo.CharShape;
using HwpLib.Object.DocInfo.ParaShape;
using HwpLib.Reader;
using MultiConverter.Models;

namespace MultiConverter.Services;

/// <summary>
/// Pure .NET HWP 5.0 -> HWPX (KS X 6101 OWPML ZIP/XML) converter powered by HwpLibSharp.
/// Zero dependency on Hancom Office / hwp.exe.
/// </summary>
public static class NativeHwpReader
{
    private static readonly XNamespace HP = "http://www.hancom.co.kr/hwpml/2011/paragraph";
    private static readonly XNamespace HS = "http://www.hancom.co.kr/hwpml/2011/section";
    private static readonly XNamespace HC = "http://www.hancom.co.kr/hwpml/2011/core";
    private static readonly XNamespace HH = "http://www.hancom.co.kr/hwpml/2011/head";
    private static readonly XNamespace OPF = "http://www.idpf.org/2007/opf/";

    public static ConversionResult ConvertHwpToHwpxNative(string hwpPath, string hwpxPath)
    {
        try
        {
            if (!File.Exists(hwpPath))
                return new ConversionResult(false, null, "원본 HWP 파일을 찾을 수 없습니다.");

            string? outDir = Path.GetDirectoryName(hwpxPath);
            if (!string.IsNullOrEmpty(outDir))
                Directory.CreateDirectory(outDir);

            HWPFile hwpFile = HWPReader.FromFile(hwpPath);
            if (hwpFile is null)
                return new ConversionResult(false, null, "HWP 파일을 읽을 수 없습니다.");

            if (File.Exists(hwpxPath))
                File.Delete(hwpxPath);

            using var fs = new FileStream(hwpxPath, FileMode.Create, FileAccess.Write);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

            // 1. mimetype (uncompressed entry per OCF spec)
            ZipArchiveEntry mimeEntry = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
            using (Stream ms = mimeEntry.Open())
            {
                byte[] mimeBytes = Encoding.ASCII.GetBytes("application/hwp+zip");
                ms.Write(mimeBytes, 0, mimeBytes.Length);
            }

            // 2. version.xml
            WriteTextEntry(zip, "version.xml",
                """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <hv:HCFVersion xmlns:hv="http://www.hancom.co.kr/hwpml/2011/version" tagetApplication="WORDPROCESSOR" major="5" minor="1" micro="1" buildNumber="0" os="10" xmlVersion="1.5" application="Hancom Office Hangul" appVersion="12.0.0.0"/>
                """);

            // 3. META-INF/container.xml
            WriteTextEntry(zip, "META-INF/container.xml",
                """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <ocf:container xmlns:ocf="urn:oasis:names:tc:opendocument:xmlns:container" xmlns:hpf="http://www.hancom.co.kr/schema/2011/hpf">
                  <ocf:rootfiles>
                    <ocf:rootfile full-path="Contents/content.hpf" media-type="application/hwpml-package+xml"/>
                  </ocf:rootfiles>
                </ocf:container>
                """);

            // 3b. META-INF/manifest.xml
            WriteTextEntry(zip, "META-INF/manifest.xml",
                """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <odf:manifest xmlns:odf="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0"/>
                """);

            // 4. Collect BinData metadata first so content.hpf can be written before header/sections (matching Hancom order)
            var binItems = new List<(string Id, string Href, string MediaType, byte[] Data)>();
            var embeddedList = hwpFile.BinData.EmbeddedBinaryDataList;
            var docBinList = hwpFile.DocInfo.BinDataList;
            for (int i = 0; i < embeddedList.Count; i++)
            {
                var eb = embeddedList[i];
                byte[] data = eb.Data ?? [];
                if (data.Length == 0) continue;

                string ext = Path.GetExtension(eb.Name ?? "").TrimStart('.').ToLowerInvariant();
                if (string.IsNullOrEmpty(ext) && i < docBinList.Count)
                    ext = (docBinList[i].ExtensionForEmbedding ?? "png").TrimStart('.').ToLowerInvariant();
                if (string.IsNullOrEmpty(ext)) ext = "png";
                if (ext == "jpeg") ext = "jpg";

                int binId = i + 1;
                string itemId = $"image{binId}";
                string href = $"BinData/{itemId}.{ext}";
                string mime = ext switch
                {
                    "png" => "image/png",
                    "jpg" => "image/jpeg",
                    "gif" => "image/gif",
                    "bmp" => "image/bmp",
                    "webp" => "image/webp",
                    _ => "application/octet-stream"
                };

                binItems.Add((itemId, href, mime, data));
            }

            // 5. Contents/content.hpf
            int secCount = hwpFile.BodyText.SectionList.Count;
            var manifestItems = new List<XElement>
            {
                new(OPF + "item", new XAttribute("id", "header"), new XAttribute("href", "Contents/header.xml"), new XAttribute("media-type", "application/xml"))
            };
            var spineItems = new List<XElement>
            {
                new(OPF + "itemref", new XAttribute("idref", "header"), new XAttribute("linear", "yes"))
            };
            for (int sIdx = 0; sIdx < secCount; sIdx++)
            {
                manifestItems.Add(new XElement(OPF + "item", new XAttribute("id", $"section{sIdx}"), new XAttribute("href", $"Contents/section{sIdx}.xml"), new XAttribute("media-type", "application/xml")));
                spineItems.Add(new XElement(OPF + "itemref", new XAttribute("idref", $"section{sIdx}"), new XAttribute("linear", "yes")));
            }
            manifestItems.Add(new XElement(OPF + "item", new XAttribute("id", "settings"), new XAttribute("href", "settings.xml"), new XAttribute("media-type", "application/xml")));
            foreach (var (id, href, mime, _) in binItems)
            {
                manifestItems.Add(new XElement(OPF + "item", new XAttribute("id", id), new XAttribute("href", href), new XAttribute("media-type", mime), new XAttribute("isEmbeded", "1")));
            }

            var hpfDoc = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(OPF + "package",
                    new XAttribute(XNamespace.Xmlns + "ha", "http://www.hancom.co.kr/hwpml/2011/app"),
                    new XAttribute(XNamespace.Xmlns + "hp", HP.NamespaceName),
                    new XAttribute(XNamespace.Xmlns + "hp10", "http://www.hancom.co.kr/hwpml/2016/paragraph"),
                    new XAttribute(XNamespace.Xmlns + "hs", HS.NamespaceName),
                    new XAttribute(XNamespace.Xmlns + "hc", HC.NamespaceName),
                    new XAttribute(XNamespace.Xmlns + "hh", HH.NamespaceName),
                    new XAttribute(XNamespace.Xmlns + "hpf", "http://www.hancom.co.kr/schema/2011/hpf"),
                    new XAttribute(XNamespace.Xmlns + "opf", OPF.NamespaceName),
                    new XAttribute(XNamespace.Xmlns + "hwpunitchar", "http://www.hancom.co.kr/hwpml/2016/HwpUnitChar"),
                    new XAttribute("version", ""),
                    new XAttribute("unique-identifier", ""),
                    new XAttribute("id", ""),
                    new XElement(OPF + "metadata",
                        new XElement(OPF + "title"),
                        new XElement(OPF + "language", "ko")),
                    new XElement(OPF + "manifest", manifestItems),
                    new XElement(OPF + "spine", spineItems)));
            WriteXmlEntry(zip, "Contents/content.hpf", hpfDoc);

            // 6. settings.xml
            WriteTextEntry(zip, "settings.xml",
                """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <ha:HWPApplicationSetting xmlns:ha="http://www.hancom.co.kr/hwpml/2011/app" xmlns:config="urn:oasis:names:tc:opendocument:xmlns:config:1.0">
                  <ha:CaretPosition listIDRef="0" paraIDRef="0" pos="0"/>
                </ha:HWPApplicationSetting>
                """);

            // 7. Contents/header.xml
            XDocument headerXml = BuildHeaderXml(hwpFile);
            WriteXmlEntry(zip, "Contents/header.xml", headerXml);

            // 8. Contents/section*.xml
            int nextObjId = 1;
            for (int sIdx = 0; sIdx < secCount; sIdx++)
            {
                Section sec = hwpFile.BodyText.SectionList[sIdx];
                XDocument secXml = BuildSectionXml(sec, hwpFile, ref nextObjId);
                WriteXmlEntry(zip, $"Contents/section{sIdx}.xml", secXml);
            }

            // 9. BinData/*
            foreach (var (_, href, _, data) in binItems)
            {
                ZipArchiveEntry binEntry = zip.CreateEntry(href, CompressionLevel.NoCompression);
                using (Stream bs = binEntry.Open())
                    bs.Write(data, 0, data.Length);
            }

            return new ConversionResult(true, hwpxPath, null);
        }
        catch (Exception ex)
        {
            TryDelete(hwpxPath);
            return new ConversionResult(false, null, $"HWP → HWPX 변환 실패: {ex.Message}");
        }
    }

    private static XDocument BuildHeaderXml(HWPFile hwpFile)
    {
        var fontLangs = new[] { "HANGUL", "LATIN", "HANJA", "JAPANESE", "OTHER", "SYMBOL", "USER" };
        var fontFaces = fontLangs.Select(lang =>
            new XElement(HH + "fontface",
                new XAttribute("lang", lang),
                new XAttribute("fontCnt", "1"),
                new XElement(HH + "font",
                    new XAttribute("id", "0"),
                    new XAttribute("face", "함초롬바탕"),
                    new XAttribute("type", "TTF"),
                    new XAttribute("isEmbedded", "0"),
                    new XElement(HH + "typeInfo",
                        new XAttribute("familyType", "FCAT_GOTHIC"),
                        new XAttribute("weight", "6"),
                        new XAttribute("proportion", "0"),
                        new XAttribute("contrast", "0"),
                        new XAttribute("strokeVariation", "1"),
                        new XAttribute("armStyle", "1"),
                        new XAttribute("letterform", "1"),
                        new XAttribute("midline", "1"),
                        new XAttribute("xHeight", "1"))))).ToList();

        var borderFills = new List<XElement>();
        for (int i = 0; i < hwpFile.DocInfo.BorderFillList.Count; i++)
        {
            BorderFillInfo bf = hwpFile.DocInfo.BorderFillList[i];
            var bfEl = new XElement(HH + "borderFill",
                new XAttribute("id", i + 1),
                new XAttribute("threeD", "0"),
                new XAttribute("shadow", "0"),
                new XAttribute("centerLine", "NONE"),
                new XAttribute("breakCellSeparateLine", "0"),
                new XElement(HH + "slash", new XAttribute("type", "NONE"), new XAttribute("Crooked", "0"), new XAttribute("isCounter", "0")),
                new XElement(HH + "backSlash", new XAttribute("type", "NONE"), new XAttribute("Crooked", "0"), new XAttribute("isCounter", "0")),
                new XElement(HH + "leftBorder",
                    new XAttribute("type", bf.LeftBorder.Type == BorderType.None ? "NONE" : "SOLID"),
                    new XAttribute("width", "0.12 mm"),
                    new XAttribute("color", ToHexColor(bf.LeftBorder.Color.Value))),
                new XElement(HH + "rightBorder",
                    new XAttribute("type", bf.RightBorder.Type == BorderType.None ? "NONE" : "SOLID"),
                    new XAttribute("width", "0.12 mm"),
                    new XAttribute("color", ToHexColor(bf.RightBorder.Color.Value))),
                new XElement(HH + "topBorder",
                    new XAttribute("type", bf.TopBorder.Type == BorderType.None ? "NONE" : "SOLID"),
                    new XAttribute("width", "0.12 mm"),
                    new XAttribute("color", ToHexColor(bf.TopBorder.Color.Value))),
                new XElement(HH + "bottomBorder",
                    new XAttribute("type", bf.BottomBorder.Type == BorderType.None ? "NONE" : "SOLID"),
                    new XAttribute("width", "0.12 mm"),
                    new XAttribute("color", ToHexColor(bf.BottomBorder.Color.Value))),
                new XElement(HH + "diagonal", new XAttribute("type", "SOLID"), new XAttribute("width", "0.1 mm"), new XAttribute("color", "#000000")));

            if (bf.FillInfo.Type.HasPatternFill && bf.FillInfo.PatternFill is not null)
            {
                string faceColor = ToHexColor(bf.FillInfo.PatternFill.BackColor.Value);
                if (!faceColor.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase))
                {
                    bfEl.Add(new XElement(HC + "fillBrush",
                        new XElement(HC + "winBrush",
                            new XAttribute("faceColor", faceColor),
                            new XAttribute("hatchColor", "#000000"),
                            new XAttribute("alpha", "0"))));
                }
            }
            borderFills.Add(bfEl);
        }

        var charProps = new List<XElement>();
        for (int i = 0; i < hwpFile.DocInfo.CharShapeList.Count; i++)
        {
            CharShapeInfo cs = hwpFile.DocInfo.CharShapeList[i];
            var cpEl = new XElement(HH + "charPr",
                new XAttribute("id", i),
                new XAttribute("height", Math.Max(400, cs.BaseSize)),
                new XAttribute("textColor", ToHexColor(cs.CharColor.Value)),
                new XAttribute("shadeColor", "none"),
                new XAttribute("useFontSpace", "0"),
                new XAttribute("useKerning", "0"),
                new XAttribute("symMark", "NONE"),
                new XAttribute("borderFillIDRef", "1"),
                new XElement(HH + "fontRef",
                    new XAttribute("hangul", "0"), new XAttribute("latin", "0"), new XAttribute("hanja", "0"),
                    new XAttribute("japanese", "0"), new XAttribute("other", "0"), new XAttribute("symbol", "0"), new XAttribute("user", "0")),
                new XElement(HH + "ratio",
                    new XAttribute("hangul", "100"), new XAttribute("latin", "100"), new XAttribute("hanja", "100"),
                    new XAttribute("japanese", "100"), new XAttribute("other", "100"), new XAttribute("symbol", "100"), new XAttribute("user", "100")),
                new XElement(HH + "spacing",
                    new XAttribute("hangul", "0"), new XAttribute("latin", "0"), new XAttribute("hanja", "0"),
                    new XAttribute("japanese", "0"), new XAttribute("other", "0"), new XAttribute("symbol", "0"), new XAttribute("user", "0")),
                new XElement(HH + "relSz",
                    new XAttribute("hangul", "100"), new XAttribute("latin", "100"), new XAttribute("hanja", "100"),
                    new XAttribute("japanese", "100"), new XAttribute("other", "100"), new XAttribute("symbol", "100"), new XAttribute("user", "100")),
                new XElement(HH + "offset",
                    new XAttribute("hangul", "0"), new XAttribute("latin", "0"), new XAttribute("hanja", "0"),
                    new XAttribute("japanese", "0"), new XAttribute("other", "0"), new XAttribute("symbol", "0"), new XAttribute("user", "0")));
            if (cs.Property.IsBold) cpEl.Add(new XElement(HH + "bold"));
            if (cs.Property.IsItalic) cpEl.Add(new XElement(HH + "italic"));
            cpEl.Add(new XElement(HH + "underline",
                new XAttribute("type", cs.Property.UnderLineSort == UnderLineSort.None ? "NONE" : "BOTTOM"),
                new XAttribute("shape", "SOLID"),
                new XAttribute("color", "#000000")));
            cpEl.Add(new XElement(HH + "strikeout",
                new XAttribute("shape", cs.Property.IsStrikeLine ? "CONTINUOUS" : "NONE"),
                new XAttribute("color", "#000000")));
            cpEl.Add(new XElement(HH + "outline", new XAttribute("type", "NONE")));
            cpEl.Add(new XElement(HH + "shadow", new XAttribute("type", "NONE"), new XAttribute("color", "#C0C0C0"), new XAttribute("offsetX", "10"), new XAttribute("offsetY", "10")));
            charProps.Add(cpEl);
        }

        var tabProps = new XElement(HH + "tabProperties",
            new XAttribute("itemCnt", "3"),
            new XElement(HH + "tabPr", new XAttribute("id", "0"), new XAttribute("autoTabLeft", "0"), new XAttribute("autoTabRight", "0")),
            new XElement(HH + "tabPr", new XAttribute("id", "1"), new XAttribute("autoTabLeft", "1"), new XAttribute("autoTabRight", "0")),
            new XElement(HH + "tabPr", new XAttribute("id", "2"), new XAttribute("autoTabLeft", "0"), new XAttribute("autoTabRight", "1")));

        var numberings = new XElement(HH + "numberings",
            new XAttribute("itemCnt", "1"),
            new XElement(HH + "numbering",
                new XAttribute("id", "1"),
                new XAttribute("start", "0"),
                new XElement(HH + "paraHead", new XAttribute("start", "1"), new XAttribute("level", "1"), new XAttribute("align", "LEFT"), new XAttribute("useInstWidth", "1"), new XAttribute("autoIndent", "1"), new XAttribute("widthAdjust", "0"), new XAttribute("textOffsetType", "PERCENT"), new XAttribute("textOffset", "50"), new XAttribute("numFormat", "DIGIT"), new XAttribute("charPrIDRef", "4294967295"), new XAttribute("checkable", "0"), "^1."),
                new XElement(HH + "paraHead", new XAttribute("start", "1"), new XAttribute("level", "2"), new XAttribute("align", "LEFT"), new XAttribute("useInstWidth", "1"), new XAttribute("autoIndent", "1"), new XAttribute("widthAdjust", "0"), new XAttribute("textOffsetType", "PERCENT"), new XAttribute("textOffset", "50"), new XAttribute("numFormat", "HANGUL_SYLLABLE"), new XAttribute("charPrIDRef", "4294967295"), new XAttribute("checkable", "0"), "^2."),
                new XElement(HH + "paraHead", new XAttribute("start", "1"), new XAttribute("level", "3"), new XAttribute("align", "LEFT"), new XAttribute("useInstWidth", "1"), new XAttribute("autoIndent", "1"), new XAttribute("widthAdjust", "0"), new XAttribute("textOffsetType", "PERCENT"), new XAttribute("textOffset", "50"), new XAttribute("numFormat", "DIGIT"), new XAttribute("charPrIDRef", "4294967295"), new XAttribute("checkable", "0"), "^3)"),
                new XElement(HH + "paraHead", new XAttribute("start", "1"), new XAttribute("level", "4"), new XAttribute("align", "LEFT"), new XAttribute("useInstWidth", "1"), new XAttribute("autoIndent", "1"), new XAttribute("widthAdjust", "0"), new XAttribute("textOffsetType", "PERCENT"), new XAttribute("textOffset", "50"), new XAttribute("numFormat", "HANGUL_SYLLABLE"), new XAttribute("charPrIDRef", "4294967295"), new XAttribute("checkable", "0"), "^4)"),
                new XElement(HH + "paraHead", new XAttribute("start", "1"), new XAttribute("level", "5"), new XAttribute("align", "LEFT"), new XAttribute("useInstWidth", "1"), new XAttribute("autoIndent", "1"), new XAttribute("widthAdjust", "0"), new XAttribute("textOffsetType", "PERCENT"), new XAttribute("textOffset", "50"), new XAttribute("numFormat", "DIGIT"), new XAttribute("charPrIDRef", "4294967295"), new XAttribute("checkable", "0"), "(^5)"),
                new XElement(HH + "paraHead", new XAttribute("start", "1"), new XAttribute("level", "6"), new XAttribute("align", "LEFT"), new XAttribute("useInstWidth", "1"), new XAttribute("autoIndent", "1"), new XAttribute("widthAdjust", "0"), new XAttribute("textOffsetType", "PERCENT"), new XAttribute("textOffset", "50"), new XAttribute("numFormat", "HANGUL_SYLLABLE"), new XAttribute("charPrIDRef", "4294967295"), new XAttribute("checkable", "0"), "(^6)"),
                new XElement(HH + "paraHead", new XAttribute("start", "1"), new XAttribute("level", "7"), new XAttribute("align", "LEFT"), new XAttribute("useInstWidth", "1"), new XAttribute("autoIndent", "1"), new XAttribute("widthAdjust", "0"), new XAttribute("textOffsetType", "PERCENT"), new XAttribute("textOffset", "50"), new XAttribute("numFormat", "CIRCLED_DIGIT"), new XAttribute("charPrIDRef", "4294967295"), new XAttribute("checkable", "1"), "^7"),
                new XElement(HH + "paraHead", new XAttribute("start", "1"), new XAttribute("level", "8"), new XAttribute("align", "LEFT"), new XAttribute("useInstWidth", "1"), new XAttribute("autoIndent", "1"), new XAttribute("widthAdjust", "0"), new XAttribute("textOffsetType", "PERCENT"), new XAttribute("textOffset", "50"), new XAttribute("numFormat", "CIRCLED_HANGUL_SYLLABLE"), new XAttribute("charPrIDRef", "4294967295"), new XAttribute("checkable", "1"), "^8"),
                new XElement(HH + "paraHead", new XAttribute("start", "1"), new XAttribute("level", "9"), new XAttribute("align", "LEFT"), new XAttribute("useInstWidth", "1"), new XAttribute("autoIndent", "1"), new XAttribute("widthAdjust", "0"), new XAttribute("textOffsetType", "PERCENT"), new XAttribute("textOffset", "50"), new XAttribute("numFormat", "HANGUL_JAMO"), new XAttribute("charPrIDRef", "4294967295"), new XAttribute("checkable", "0")),
                new XElement(HH + "paraHead", new XAttribute("start", "1"), new XAttribute("level", "10"), new XAttribute("align", "LEFT"), new XAttribute("useInstWidth", "1"), new XAttribute("autoIndent", "1"), new XAttribute("widthAdjust", "0"), new XAttribute("textOffsetType", "PERCENT"), new XAttribute("textOffset", "50"), new XAttribute("numFormat", "ROMAN_SMALL"), new XAttribute("charPrIDRef", "4294967295"), new XAttribute("checkable", "1"))));

        var paraProps = new List<XElement>();
        for (int i = 0; i < hwpFile.DocInfo.ParaShapeList.Count; i++)
        {
            ParaShapeInfo ps = hwpFile.DocInfo.ParaShapeList[i];
            string align = ps.Property1.Alignment switch
            {
                Alignment.Center => "CENTER",
                Alignment.Right => "RIGHT",
                Alignment.Left => "LEFT",
                Alignment.Divide => "DISTRIBUTE",
                _ => "JUSTIFY"
            };
            int leftM = Math.Max(0, ps.LeftMargin);
            int rightM = Math.Max(0, ps.RightMargin);
            int prevM = Math.Max(0, ps.TopParaSpace);
            int nextM = Math.Max(0, ps.BottomParaSpace);
            int lineSp = Math.Clamp(ps.LineSpace, 50, 500);
            XElement MakeMarginEl() => new(HH + "margin",
                new XElement(HC + "intent", new XAttribute("value", "0"), new XAttribute("unit", "HWPUNIT")),
                new XElement(HC + "left", new XAttribute("value", leftM), new XAttribute("unit", "HWPUNIT")),
                new XElement(HC + "right", new XAttribute("value", rightM), new XAttribute("unit", "HWPUNIT")),
                new XElement(HC + "prev", new XAttribute("value", prevM), new XAttribute("unit", "HWPUNIT")),
                new XElement(HC + "next", new XAttribute("value", nextM), new XAttribute("unit", "HWPUNIT")));
            XElement MakeLineSpEl() => new(HH + "lineSpacing",
                new XAttribute("type", "PERCENT"),
                new XAttribute("value", lineSp),
                new XAttribute("unit", "HWPUNIT"));

            paraProps.Add(new XElement(HH + "paraPr",
                new XAttribute("id", i),
                new XAttribute("tabPrIDRef", "0"),
                new XAttribute("condense", "0"),
                new XAttribute("fontLineHeight", "0"),
                new XAttribute("snapToGrid", "1"),
                new XAttribute("suppressLineNumbers", "0"),
                new XAttribute("checked", "0"),
                new XElement(HH + "align", new XAttribute("horizontal", align), new XAttribute("vertical", "BASELINE")),
                new XElement(HH + "heading", new XAttribute("type", "NONE"), new XAttribute("idRef", "0"), new XAttribute("level", "0")),
                new XElement(HH + "breakSetting",
                    new XAttribute("breakLatinWord", "KEEP_WORD"), new XAttribute("breakNonLatinWord", "BREAK_WORD"),
                    new XAttribute("widowOrphan", "0"), new XAttribute("keepWithNext", "0"), new XAttribute("keepLines", "0"),
                    new XAttribute("pageBreakBefore", "0"), new XAttribute("lineWrap", "BREAK")),
                new XElement(HH + "autoSpacing", new XAttribute("eAsianEng", "0"), new XAttribute("eAsianNum", "0")),
                new XElement(HP + "switch",
                    new XElement(HP + "case",
                        new XAttribute(HP + "required-namespace", "http://www.hancom.co.kr/hwpml/2016/HwpUnitChar"),
                        MakeMarginEl(),
                        MakeLineSpEl()),
                    new XElement(HP + "default",
                        MakeMarginEl(),
                        MakeLineSpEl())),
                new XElement(HH + "border",
                    new XAttribute("borderFillIDRef", "1"), new XAttribute("offsetLeft", "0"),
                    new XAttribute("offsetRight", "0"), new XAttribute("offsetTop", "0"),
                    new XAttribute("offsetBottom", "0"), new XAttribute("connect", "0"),
                    new XAttribute("ignoreMargin", "0"))));
        }

        var styles = new XElement(HH + "styles",
            new XAttribute("itemCnt", "1"),
            new XElement(HH + "style",
                new XAttribute("id", "0"),
                new XAttribute("type", "PARA"),
                new XAttribute("name", "바탕글"),
                new XAttribute("engName", "Normal"),
                new XAttribute("paraPrIDRef", "0"),
                new XAttribute("charPrIDRef", "0"),
                new XAttribute("nextStyleIDRef", "0"),
                new XAttribute("langID", "1042"),
                new XAttribute("lockForm", "0")));

        return new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(HH + "head",
                new XAttribute(XNamespace.Xmlns + "ha", "http://www.hancom.co.kr/hwpml/2011/app"),
                new XAttribute(XNamespace.Xmlns + "hp", HP.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "hp10", "http://www.hancom.co.kr/hwpml/2016/paragraph"),
                new XAttribute(XNamespace.Xmlns + "hs", HS.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "hc", HC.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "hh", HH.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "hwpunitchar", "http://www.hancom.co.kr/hwpml/2016/HwpUnitChar"),
                new XAttribute("version", "1.4"),
                new XAttribute("secCnt", Math.Max(1, hwpFile.BodyText.SectionList.Count)),
                new XElement(HH + "beginNum",
                    new XAttribute("page", "1"), new XAttribute("footnote", "1"), new XAttribute("endnote", "1"),
                    new XAttribute("pic", "1"), new XAttribute("tbl", "1"), new XAttribute("equation", "1")),
                new XElement(HH + "refList",
                    new XElement(HH + "fontfaces", new XAttribute("itemCnt", fontFaces.Count), fontFaces),
                    new XElement(HH + "borderFills", new XAttribute("itemCnt", borderFills.Count), borderFills),
                    new XElement(HH + "charProperties", new XAttribute("itemCnt", charProps.Count), charProps),
                    tabProps,
                    numberings,
                    new XElement(HH + "paraProperties", new XAttribute("itemCnt", paraProps.Count), paraProps),
                    styles),
                new XElement(HH + "compatibleDocument", new XAttribute("targetProgram", "HWP201X"),
                    new XElement(HH + "layoutCompatibility")),
                new XElement(HH + "docOption",
                    new XElement(HH + "linkinfo", new XAttribute("path", ""), new XAttribute("pageInherit", "0"), new XAttribute("footnoteInherit", "0"))),
                new XElement(HH + "trackchageConfig", new XAttribute("flags", "56"))));
    }

    private static XDocument BuildSectionXml(Section sec, HWPFile hwpFile, ref int nextObjId)
    {
        var pElements = new List<XElement>();
        for (int i = 0; i < sec.ParagraphCount; i++)
        {
            pElements.Add(ConvertParagraphToXml(sec.GetParagraph(i), hwpFile, isFirstInSection: i == 0, ref nextObjId));
        }

        return new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(HS + "sec",
                new XAttribute(XNamespace.Xmlns + "ha", "http://www.hancom.co.kr/hwpml/2011/app"),
                new XAttribute(XNamespace.Xmlns + "hs", HS.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "hp", HP.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "hc", HC.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "hh", HH.NamespaceName),
                pElements));
    }

    private static XElement ConvertParagraphToXml(Paragraph p, HWPFile hwpFile, bool isFirstInSection, ref int nextObjId)
    {
        var pEl = new XElement(HP + "p",
            new XAttribute("id", "0"),
            new XAttribute("paraPrIDRef", p.Header.ParaShapeId),
            new XAttribute("styleIDRef", p.Header.StyleId),
            new XAttribute("pageBreak", "0"),
            new XAttribute("columnBreak", "0"),
            new XAttribute("merged", "0"));

        int defaultCharShapeId = p.CharShape is not null && p.CharShape.PositionShapeIdPairList.Count > 0
            ? (int)p.CharShape.PositionShapeIdPairList[0].ShapeId
            : 0;

        var runEl = new XElement(HP + "run", new XAttribute("charPrIDRef", defaultCharShapeId));

        // Emit page geometry (secPr/pagePr) on the first paragraph of each section
        if (isFirstInSection && p.ControlList is not null)
        {
            ControlSectionDefine? secd = p.ControlList.OfType<ControlSectionDefine>().FirstOrDefault();
            if (secd?.PageDef is not null)
            {
                PageDef pd = secd.PageDef;
                string orient = pd.Property.PaperDirection == PaperDirection.Landscape ? "NARROWLY" : "WIDELY";
                runEl.Add(new XElement(HP + "secPr",
                    new XAttribute("id", ""),
                    new XAttribute("textDirection", "HORIZONTAL"),
                    new XAttribute("spaceColumns", "1134"),
                    new XAttribute("tabStop", "8000"),
                    new XAttribute("tabStopVal", "4000"),
                    new XAttribute("tabStopUnit", "HWPUNIT"),
                    new XAttribute("outlineShapeIDRef", "0"),
                    new XAttribute("memoShapeIDRef", "0"),
                    new XAttribute("textVerticalWidthHead", "0"),
                    new XAttribute("masterPageCnt", "0"),
                    new XElement(HP + "grid", new XAttribute("lineGrid", "0"), new XAttribute("charGrid", "0"), new XAttribute("wonggojiFormat", "0")),
                    new XElement(HP + "startNum", new XAttribute("pageStartsOn", "BOTH"), new XAttribute("page", "0"), new XAttribute("pic", "0"), new XAttribute("tbl", "0"), new XAttribute("equation", "0")),
                    new XElement(HP + "visibility", new XAttribute("hideFirstHeader", "0"), new XAttribute("hideFirstFooter", "0"), new XAttribute("hideFirstMasterPage", "0"), new XAttribute("border", "SHOW_ALL"), new XAttribute("fill", "SHOW_ALL"), new XAttribute("hideFirstPageNum", "0"), new XAttribute("hideFirstEmptyLine", "0"), new XAttribute("showLineNumber", "0")),
                    new XElement(HP + "lineNumberShape", new XAttribute("restartType", "0"), new XAttribute("countBy", "0"), new XAttribute("distance", "0"), new XAttribute("startNumber", "0")),
                    new XElement(HP + "pagePr",
                        new XAttribute("landscape", orient),
                        new XAttribute("width", pd.PaperWidth),
                        new XAttribute("height", pd.PaperHeight),
                        new XAttribute("gutterType", "LEFT_ONLY"),
                        new XElement(HP + "margin",
                            new XAttribute("header", pd.HeaderMargin),
                            new XAttribute("footer", pd.FooterMargin),
                            new XAttribute("gutter", pd.GutterMargin),
                            new XAttribute("left", pd.LeftMargin),
                            new XAttribute("right", pd.RightMargin),
                            new XAttribute("top", pd.TopMargin),
                            new XAttribute("bottom", pd.BottomMargin))),
                    new XElement(HP + "footNotePr",
                        new XElement(HP + "autoNumFormat", new XAttribute("type", "DIGIT"), new XAttribute("userChar", ""), new XAttribute("prefixChar", ""), new XAttribute("suffixChar", ")"), new XAttribute("supscript", "0")),
                        new XElement(HP + "noteLine", new XAttribute("length", "-1"), new XAttribute("type", "SOLID"), new XAttribute("width", "0.12 mm"), new XAttribute("color", "#000000")),
                        new XElement(HP + "noteSpacing", new XAttribute("betweenNotes", "283"), new XAttribute("belowLine", "567"), new XAttribute("aboveLine", "850")),
                        new XElement(HP + "numbering", new XAttribute("type", "CONTINUOUS"), new XAttribute("newNum", "1")),
                        new XElement(HP + "placement", new XAttribute("place", "EACH_COLUMN"), new XAttribute("beneathText", "0"))),
                    new XElement(HP + "endNotePr",
                        new XElement(HP + "autoNumFormat", new XAttribute("type", "DIGIT"), new XAttribute("userChar", ""), new XAttribute("prefixChar", ""), new XAttribute("suffixChar", ")"), new XAttribute("supscript", "0")),
                        new XElement(HP + "noteLine", new XAttribute("length", "14692344"), new XAttribute("type", "SOLID"), new XAttribute("width", "0.12 mm"), new XAttribute("color", "#000000")),
                        new XElement(HP + "noteSpacing", new XAttribute("betweenNotes", "0"), new XAttribute("belowLine", "567"), new XAttribute("aboveLine", "850")),
                        new XElement(HP + "numbering", new XAttribute("type", "CONTINUOUS"), new XAttribute("newNum", "1")),
                        new XElement(HP + "placement", new XAttribute("place", "END_OF_DOCUMENT"), new XAttribute("beneathText", "0"))),
                    new XElement(HP + "pageBorderFill", new XAttribute("type", "BOTH"), new XAttribute("borderFillIDRef", "1"), new XAttribute("textBorder", "PAPER"), new XAttribute("headerInside", "0"), new XAttribute("footerInside", "0"), new XAttribute("fillArea", "PAPER"),
                        new XElement(HP + "offset", new XAttribute("left", "1417"), new XAttribute("right", "1417"), new XAttribute("top", "1417"), new XAttribute("bottom", "1417")))));
                runEl.Add(new XElement(HP + "ctrl",
                    new XElement(HP + "colPr",
                        new XAttribute("id", ""),
                        new XAttribute("type", "NEWSPAPER"),
                        new XAttribute("layout", "LEFT"),
                        new XAttribute("colCount", "1"),
                        new XAttribute("sameSz", "1"),
                        new XAttribute("sameGap", "0"))));
            }
        }

        string text = p.GetNormalString() ?? "";
        if (text.Length > 0)
            runEl.Add(new XElement(HP + "t", text));

        if (p.ControlList is not null)
        {
            foreach (HwpLib.Object.BodyText.Control.Control ctrl in p.ControlList)
            {
                if (ctrl is ControlTable tblCtrl)
                    runEl.Add(ConvertTableToXml(tblCtrl, hwpFile, ref nextObjId));
                else if (ctrl is ControlPicture picCtrl)
                {
                    XElement? picEl = ConvertPictureToXml(picCtrl, ref nextObjId);
                    if (picEl is not null)
                        runEl.Add(picEl);
                }
            }
        }

        pEl.Add(runEl);
        return pEl;
    }

    private static XElement ConvertTableToXml(ControlTable tblCtrl, HWPFile hwpFile, ref int nextObjId)
    {
        int id = nextObjId++;
        var hdr = tblCtrl.GetHeader() as HwpLib.Object.BodyText.Control.CtrlHeader.CtrlHeaderGso;
        long tblW = hdr is not null && hdr.Width > 0 ? hdr.Width : Math.Max(4000L, tblCtrl.RowList.FirstOrDefault()?.CellList.Sum(c => Math.Max(500L, c.ListHeader.Width)) ?? 40000L);
        long tblH = hdr is not null && hdr.Height > 0 ? hdr.Height : Math.Max(1000L, tblCtrl.RowList.Sum(r => r.CellList.Count > 0 ? r.CellList.Max(c => Math.Max(500L, c.ListHeader.Height)) : 1000L));

        var tblEl = new XElement(HP + "tbl",
            new XAttribute("id", id),
            new XAttribute("zOrder", "0"),
            new XAttribute("numberingType", "TABLE"),
            new XAttribute("textWrap", "TOP_AND_BOTTOM"),
            new XAttribute("textFlow", "BOTH_SIDES"),
            new XAttribute("lock", "0"),
            new XAttribute("dropcapstyle", "None"),
            new XAttribute("pageBreak", "CELL"),
            new XAttribute("repeatHeader", "1"),
            new XAttribute("rowCnt", tblCtrl.Table.RowCount),
            new XAttribute("colCnt", tblCtrl.Table.ColumnCount),
            new XAttribute("cellSpacing", "0"),
            new XAttribute("borderFillIDRef", tblCtrl.Table.BorderFillId),
            new XAttribute("noAdjust", "0"),
            new XElement(HP + "sz", new XAttribute("width", tblW), new XAttribute("widthRelTo", "ABSOLUTE"), new XAttribute("height", tblH), new XAttribute("heightRelTo", "ABSOLUTE"), new XAttribute("protect", "0")),
            new XElement(HP + "pos", new XAttribute("treatAsChar", "1"), new XAttribute("affectLSpacing", "0"), new XAttribute("flowWithText", "1"), new XAttribute("allowOverlap", "0"), new XAttribute("holdAnchorAndSO", "0"), new XAttribute("vertRelTo", "PARA"), new XAttribute("horzRelTo", "PARA"), new XAttribute("vertAlign", "TOP"), new XAttribute("horzAlign", "LEFT"), new XAttribute("vertOffset", "0"), new XAttribute("horzOffset", "0")),
            new XElement(HP + "outMargin", new XAttribute("left", "141"), new XAttribute("right", "141"), new XAttribute("top", "141"), new XAttribute("bottom", "141")),
            new XElement(HP + "inMargin", new XAttribute("left", "141"), new XAttribute("right", "141"), new XAttribute("top", "141"), new XAttribute("bottom", "141")));

        foreach (Row row in tblCtrl.RowList)
        {
            var trEl = new XElement(HP + "tr");
            foreach (Cell cell in row.CellList)
            {
                var subListEl = new XElement(HP + "subList",
                    new XAttribute("id", ""),
                    new XAttribute("textDirection", "HORIZONTAL"),
                    new XAttribute("lineWrap", "BREAK"),
                    new XAttribute("vertAlign", "CENTER"),
                    new XAttribute("linkListIDRef", "0"),
                    new XAttribute("linkListNextIDRef", "0"),
                    new XAttribute("textWidth", "0"),
                    new XAttribute("textHeight", "0"),
                    new XAttribute("hasTextRef", "0"),
                    new XAttribute("hasNumRef", "0"));
                for (int pi = 0; pi < cell.ParagraphList.ParagraphCount; pi++)
                {
                    subListEl.Add(ConvertParagraphToXml(cell.ParagraphList.GetParagraph(pi), hwpFile, isFirstInSection: false, ref nextObjId));
                }

                // KS X 6101 required order inside hp:tc: subList, cellAddr, cellSpan, cellSz, cellMargin
                var tcEl = new XElement(HP + "tc",
                    new XAttribute("name", ""),
                    new XAttribute("header", "0"),
                    new XAttribute("hasMargin", "0"),
                    new XAttribute("protect", "0"),
                    new XAttribute("editable", "0"),
                    new XAttribute("dirty", "0"),
                    new XAttribute("borderFillIDRef", cell.ListHeader.BorderFillId),
                    subListEl,
                    new XElement(HP + "cellAddr",
                        new XAttribute("colAddr", cell.ListHeader.ColIndex),
                        new XAttribute("rowAddr", cell.ListHeader.RowIndex)),
                    new XElement(HP + "cellSpan",
                        new XAttribute("colSpan", Math.Max(1, cell.ListHeader.ColSpan)),
                        new XAttribute("rowSpan", Math.Max(1, cell.ListHeader.RowSpan))),
                    new XElement(HP + "cellSz",
                        new XAttribute("width", Math.Max(500, cell.ListHeader.Width)),
                        new XAttribute("height", Math.Max(500, cell.ListHeader.Height))),
                    new XElement(HP + "cellMargin",
                        new XAttribute("left", "141"),
                        new XAttribute("right", "141"),
                        new XAttribute("top", "141"),
                        new XAttribute("bottom", "141")));
                trEl.Add(tcEl);
            }
            tblEl.Add(trEl);
        }

        return tblEl;
    }

    private static XElement? ConvertPictureToXml(ControlPicture picCtrl, ref int nextObjId)
    {
        var scp = picCtrl.ShapeComponentPicture;
        int binId = scp.PictureInfo.BinItemID;
        if (binId <= 0) return null;

        int id = nextObjId++;
        int instId = nextObjId++;
        var hdr = picCtrl.GetHeader();
        long w = hdr is not null && hdr.Width > 0 ? hdr.Width : Math.Max(1000L, scp.ImageWidth);
        long h = hdr is not null && hdr.Height > 0 ? hdr.Height : Math.Max(1000L, scp.ImageHeight);
        long origW = scp.ImageWidth > 0 ? scp.ImageWidth : w;
        long origH = scp.ImageHeight > 0 ? scp.ImageHeight : h;

        return new XElement(HP + "pic",
            new XAttribute("id", id),
            new XAttribute("zOrder", "0"),
            new XAttribute("numberingType", "PICTURE"),
            new XAttribute("textWrap", "TOP_AND_BOTTOM"),
            new XAttribute("textFlow", "BOTH_SIDES"),
            new XAttribute("lock", "0"),
            new XAttribute("dropcapstyle", "None"),
            new XAttribute("href", ""),
            new XAttribute("groupLevel", "0"),
            new XAttribute("instid", instId),
            new XAttribute("reverse", "0"),
            new XElement(HP + "offset", new XAttribute("x", "0"), new XAttribute("y", "0")),
            new XElement(HP + "orgSz", new XAttribute("width", origW), new XAttribute("height", origH)),
            new XElement(HP + "curSz", new XAttribute("width", w), new XAttribute("height", h)),
            new XElement(HP + "flip", new XAttribute("horizontal", "0"), new XAttribute("vertical", "0")),
            new XElement(HP + "rotationInfo", new XAttribute("angle", "0"), new XAttribute("centerX", w / 2), new XAttribute("centerY", h / 2), new XAttribute("rotateimage", "1")),
            new XElement(HP + "renderingInfo",
                new XElement(HC + "transMatrix", new XAttribute("e1", "1"), new XAttribute("e2", "0"), new XAttribute("e3", "0"), new XAttribute("e4", "0"), new XAttribute("e5", "1"), new XAttribute("e6", "0")),
                new XElement(HC + "scaMatrix", new XAttribute("e1", "1"), new XAttribute("e2", "0"), new XAttribute("e3", "0"), new XAttribute("e4", "0"), new XAttribute("e5", "1"), new XAttribute("e6", "0")),
                new XElement(HC + "rotMatrix", new XAttribute("e1", "1"), new XAttribute("e2", "0"), new XAttribute("e3", "0"), new XAttribute("e4", "0"), new XAttribute("e5", "1"), new XAttribute("e6", "0"))),
            new XElement(HP + "imgRect",
                new XElement(HC + "pt0", new XAttribute("x", "0"), new XAttribute("y", "0")),
                new XElement(HC + "pt1", new XAttribute("x", origW), new XAttribute("y", "0")),
                new XElement(HC + "pt2", new XAttribute("x", origW), new XAttribute("y", origH)),
                new XElement(HC + "pt3", new XAttribute("x", "0"), new XAttribute("y", origH))),
            new XElement(HP + "imgClip", new XAttribute("left", "0"), new XAttribute("right", origW), new XAttribute("top", "0"), new XAttribute("bottom", origH)),
            new XElement(HP + "inMargin", new XAttribute("left", "0"), new XAttribute("right", "0"), new XAttribute("top", "0"), new XAttribute("bottom", "0")),
            new XElement(HP + "imgDim", new XAttribute("dimwidth", origW), new XAttribute("dimheight", origH)),
            new XElement(HC + "img", new XAttribute("binaryItemIDRef", $"image{binId}"), new XAttribute("bright", "0"), new XAttribute("contrast", "0"), new XAttribute("effect", "REAL_PIC"), new XAttribute("alpha", "0")),
            new XElement(HP + "sz", new XAttribute("width", w), new XAttribute("widthRelTo", "ABSOLUTE"), new XAttribute("height", h), new XAttribute("heightRelTo", "ABSOLUTE"), new XAttribute("protect", "0")),
            new XElement(HP + "pos", new XAttribute("treatAsChar", "1"), new XAttribute("affectLSpacing", "0"), new XAttribute("flowWithText", "0"), new XAttribute("allowOverlap", "0"), new XAttribute("holdAnchorAndSO", "0"), new XAttribute("vertRelTo", "PARA"), new XAttribute("horzRelTo", "PARA"), new XAttribute("vertAlign", "TOP"), new XAttribute("horzAlign", "LEFT"), new XAttribute("vertOffset", "0"), new XAttribute("horzOffset", "0")),
            new XElement(HP + "outMargin", new XAttribute("left", "0"), new XAttribute("right", "0"), new XAttribute("top", "0"), new XAttribute("bottom", "0")));
    }

    private static string ToHexColor(uint bgr)
    {
        byte r = (byte)(bgr & 0xFF);
        byte g = (byte)((bgr >> 8) & 0xFF);
        byte b = (byte)((bgr >> 16) & 0xFF);
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private static void WriteTextEntry(ZipArchive zip, string entryName, string content)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using Stream s = entry.Open();
        using var sw = new StreamWriter(s, new UTF8Encoding(false));
        sw.Write(content.Trim());
    }

    private static void WriteXmlEntry(ZipArchive zip, string entryName, XDocument doc)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using Stream s = entry.Open();
        using var sw = new StreamWriter(s, new UTF8Encoding(false));
        sw.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sw.Write(doc.Root!.ToString(SaveOptions.DisableFormatting));
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
