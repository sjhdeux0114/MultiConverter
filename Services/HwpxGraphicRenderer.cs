using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace MultiConverter.Services;

/// <summary>
/// Pure .NET GDI+ renderer for HWPX OOXML charts (Chart/*.xml) and vector shapes
/// (line, connectLine, ellipse, rect/textbox, polygon, arc, curve).
/// Emits high-resolution PNG bytes that embed identically into both DOCX and HWP files.
/// </summary>
public static class HwpxGraphicRenderer
{
    private static readonly Color[] SeriesPalette =
    [
        Color.FromArgb(59, 130, 246),   // Blue
        Color.FromArgb(239, 68, 68),    // Red
        Color.FromArgb(16, 185, 129),   // Emerald
        Color.FromArgb(245, 158, 11),   // Amber
        Color.FromArgb(139, 92, 246),   // Violet
        Color.FromArgb(20, 184, 166),   // Teal
    ];

    private sealed class ChartSeriesData
    {
        public string Name { get; set; } = "";
        public List<string> Categories { get; } = [];
        public List<double> Values { get; } = [];
        public List<double> XValues { get; } = [];
    }

    public static byte[]? RenderChartToPng(ZipArchive srcZip, string chartRefPath, int widthPx = 640, int heightPx = 370)
    {
        string normRef = chartRefPath.Replace('\\', '/').TrimStart('/');
        ZipArchiveEntry? entry = srcZip.Entries
            .FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), normRef, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;

        XDocument doc;
        try
        {
            using Stream s = entry.Open();
            doc = XDocument.Load(s);
        }
        catch
        {
            return null;
        }

        string title = string.Concat(
            doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "title")?
                .Descendants().Where(e => e.Name.LocalName == "t")
                .Select(e => e.Value) ?? []).Trim();

        string chartKind = "bar";
        XElement? plotArea = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "plotArea");
        if (plotArea is null) return null;

        XElement? chartNode = plotArea.Elements().FirstOrDefault(e =>
            e.Name.LocalName is "barChart" or "pieChart" or "lineChart" or "scatterChart" or "bar3DChart" or "pie3DChart");
        if (chartNode is null) return null;

        chartKind = chartNode.Name.LocalName switch
        {
            "pieChart" or "pie3DChart" => "pie",
            "lineChart" => "line",
            "scatterChart" => "scatter",
            _ => "bar"
        };

        var seriesList = new List<ChartSeriesData>();
        foreach (XElement ser in chartNode.Elements().Where(e => e.Name.LocalName == "ser"))
        {
            var sd = new ChartSeriesData();
            XElement? tx = ser.Elements().FirstOrDefault(e => e.Name.LocalName == "tx");
            sd.Name = tx?.Descendants().FirstOrDefault(e => e.Name.LocalName == "v")?.Value?.Trim()
                      ?? $"계열 {seriesList.Count + 1}";

            if (chartKind == "scatter")
            {
                ReadNumericValues(ser.Elements().FirstOrDefault(e => e.Name.LocalName == "xVal"), sd.XValues);
                ReadNumericValues(ser.Elements().FirstOrDefault(e => e.Name.LocalName == "yVal"), sd.Values);
            }
            else
            {
                ReadCategoryStrings(ser.Elements().FirstOrDefault(e => e.Name.LocalName == "cat"), sd.Categories);
                ReadNumericValues(ser.Elements().FirstOrDefault(e => e.Name.LocalName == "val"), sd.Values);
            }
            if (sd.Values.Count > 0)
                seriesList.Add(sd);
        }

        if (seriesList.Count == 0) return null;

        using var bmp = new Bitmap(widthPx, heightPx, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(Color.White);

        using var borderPen = new Pen(Color.FromArgb(203, 213, 225), 1.2f);
        g.DrawRectangle(borderPen, 0.5f, 0.5f, widthPx - 1f, heightPx - 1f);

        int topPad = 18;
        if (!string.IsNullOrEmpty(title))
        {
            using var titleFont = new Font("Malgun Gothic", 12.5f, FontStyle.Bold);
            TextRenderer.DrawText(g, title, titleFont, new Rectangle(16, 10, widthPx - 32, 28),
                Color.FromArgb(30, 41, 59), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            topPad = 46;
        }

        int bottomPad = seriesList.Count > 1 || chartKind == "pie" ? 54 : 38;
        var plotRect = new Rectangle(54, topPad, widthPx - 74, Math.Max(80, heightPx - topPad - bottomPad));

        switch (chartKind)
        {
            case "pie":
                DrawPieChart(g, seriesList[0], plotRect, widthPx, heightPx);
                break;
            case "line":
                DrawLineChart(g, seriesList, plotRect, widthPx, heightPx);
                break;
            case "scatter":
                DrawScatterChart(g, seriesList, plotRect, widthPx, heightPx);
                break;
            default:
                DrawBarChart(g, seriesList, plotRect, widthPx, heightPx);
                break;
        }

        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static void DrawBarChart(Graphics g, List<ChartSeriesData> seriesList, Rectangle plot, int w, int h)
    {
        int catCount = seriesList.Max(s => Math.Max(s.Categories.Count, s.Values.Count));
        double maxVal = Math.Max(1.0, seriesList.SelectMany(s => s.Values).Max() * 1.15);
        DrawGridAndYAxis(g, plot, 0, maxVal);

        float groupW = (float)plot.Width / Math.Max(1, catCount);
        float barAreaW = groupW * 0.72f;
        float barW = Math.Max(4f, barAreaW / Math.Max(1, seriesList.Count));

        using var catFont = new Font("Malgun Gothic", 8.5f, FontStyle.Regular);
        for (int c = 0; c < catCount; c++)
        {
            float gx = plot.Left + c * groupW + (groupW - barAreaW) / 2f;
            for (int s = 0; s < seriesList.Count; s++)
            {
                if (c >= seriesList[s].Values.Count) continue;
                double val = Math.Max(0, seriesList[s].Values[c]);
                float barH = (float)(val / maxVal * plot.Height);
                var rect = new RectangleF(gx + s * barW, plot.Bottom - barH, Math.Max(2f, barW - 2f), barH);
                using var brush = new SolidBrush(SeriesPalette[s % SeriesPalette.Length]);
                g.FillRectangle(brush, rect);
            }

            string label = c < seriesList[0].Categories.Count ? seriesList[0].Categories[c] : (c + 1).ToString();
            TextRenderer.DrawText(g, label, catFont,
                new Rectangle((int)(plot.Left + c * groupW), plot.Bottom + 4, (int)Math.Max(20, groupW), 20),
                Color.FromArgb(71, 85, 105), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        if (seriesList.Count > 1)
            DrawLegend(g, seriesList.Select((s, i) => (s.Name, SeriesPalette[i % SeriesPalette.Length])).ToList(), w, h);
    }

    private static void DrawLineChart(Graphics g, List<ChartSeriesData> seriesList, Rectangle plot, int w, int h)
    {
        int catCount = seriesList.Max(s => Math.Max(s.Categories.Count, s.Values.Count));
        double maxVal = Math.Max(1.0, seriesList.SelectMany(s => s.Values).Max() * 1.15);
        DrawGridAndYAxis(g, plot, 0, maxVal);

        using var catFont = new Font("Malgun Gothic", 8.5f, FontStyle.Regular);
        for (int c = 0; c < catCount; c++)
        {
            float cx = catCount == 1 ? plot.Left + plot.Width / 2f : plot.Left + (float)c * plot.Width / (catCount - 1);
            string label = c < seriesList[0].Categories.Count ? seriesList[0].Categories[c] : (c + 1).ToString();
            TextRenderer.DrawText(g, label, catFont,
                new Rectangle((int)cx - 32, plot.Bottom + 4, 64, 20),
                Color.FromArgb(71, 85, 105), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        for (int s = 0; s < seriesList.Count; s++)
        {
            var sd = seriesList[s];
            Color color = SeriesPalette[s % SeriesPalette.Length];
            var pts = new PointF[sd.Values.Count];
            for (int c = 0; c < sd.Values.Count; c++)
            {
                float px = sd.Values.Count == 1 ? plot.Left + plot.Width / 2f : plot.Left + (float)c * plot.Width / (sd.Values.Count - 1);
                float py = plot.Bottom - (float)(Math.Max(0, sd.Values[c]) / maxVal * plot.Height);
                pts[c] = new PointF(px, py);
            }
            if (pts.Length > 1)
            {
                using var pen = new Pen(color, 2.4f);
                g.DrawLines(pen, pts);
            }
            using var brush = new SolidBrush(color);
            foreach (PointF pt in pts)
                g.FillEllipse(brush, pt.X - 3.5f, pt.Y - 3.5f, 7f, 7f);
        }

        if (seriesList.Count > 1)
            DrawLegend(g, seriesList.Select((s, i) => (s.Name, SeriesPalette[i % SeriesPalette.Length])).ToList(), w, h);
    }

    private static void DrawScatterChart(Graphics g, List<ChartSeriesData> seriesList, Rectangle plot, int w, int h)
    {
        double maxY = Math.Max(1.0, seriesList.SelectMany(s => s.Values).Max() * 1.15);
        double maxX = Math.Max(1.0, seriesList.SelectMany(s => s.XValues).DefaultIfEmpty(1.0).Max() * 1.15);
        DrawGridAndYAxis(g, plot, 0, maxY);

        for (int s = 0; s < seriesList.Count; s++)
        {
            var sd = seriesList[s];
            Color color = SeriesPalette[s % SeriesPalette.Length];
            using var brush = new SolidBrush(color);
            for (int i = 0; i < sd.Values.Count; i++)
            {
                double xv = i < sd.XValues.Count ? sd.XValues[i] : i + 1;
                float px = plot.Left + (float)(xv / maxX * plot.Width);
                float py = plot.Bottom - (float)(sd.Values[i] / maxY * plot.Height);
                g.FillEllipse(brush, px - 4.5f, py - 4.5f, 9f, 9f);
            }
        }

        if (seriesList.Count > 1)
            DrawLegend(g, seriesList.Select((s, i) => (s.Name, SeriesPalette[i % SeriesPalette.Length])).ToList(), w, h);
    }

    private static void DrawPieChart(Graphics g, ChartSeriesData sd, Rectangle plot, int w, int h)
    {
        double total = Math.Max(0.0001, sd.Values.Where(v => v > 0).Sum());
        int diameter = Math.Min(plot.Width, plot.Height) - 12;
        var pieRect = new Rectangle(plot.Left + (plot.Width - diameter) / 2, plot.Top + (plot.Height - diameter) / 2, diameter, diameter);

        float startAngle = -90f;
        var legendItems = new List<(string Name, Color Color)>();
        for (int i = 0; i < sd.Values.Count; i++)
        {
            double val = Math.Max(0, sd.Values[i]);
            float sweep = (float)(val / total * 360.0);
            Color color = SeriesPalette[i % SeriesPalette.Length];
            using var brush = new SolidBrush(color);
            using var pen = new Pen(Color.White, 1.5f);
            g.FillPie(brush, pieRect, startAngle, sweep);
            g.DrawPie(pen, pieRect, startAngle, sweep);

            string cat = i < sd.Categories.Count ? sd.Categories[i] : $"항목 {i + 1}";
            legendItems.Add(($"{cat} ({val / total * 100:0.#}%)", color));
            startAngle += sweep;
        }

        DrawLegend(g, legendItems, w, h);
    }

    private static void DrawGridAndYAxis(Graphics g, Rectangle plot, double minVal, double maxVal)
    {
        using var gridPen = new Pen(Color.FromArgb(226, 232, 240), 1f);
        using var axisPen = new Pen(Color.FromArgb(148, 163, 184), 1.2f);
        using var font = new Font("Malgun Gothic", 8f, FontStyle.Regular);

        const int steps = 4;
        for (int i = 0; i <= steps; i++)
        {
            float y = plot.Bottom - (float)i * plot.Height / steps;
            g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
            double v = minVal + (maxVal - minVal) * i / steps;
            string lbl = v >= 100 ? $"{v:0}" : $"{v:0.#}";
            TextRenderer.DrawText(g, lbl, font, new Rectangle(4, (int)y - 9, plot.Left - 8, 18),
                Color.FromArgb(100, 116, 139), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }
        g.DrawLine(axisPen, plot.Left, plot.Top, plot.Left, plot.Bottom);
        g.DrawLine(axisPen, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
    }

    private static void DrawLegend(Graphics g, List<(string Name, Color Color)> items, int w, int h)
    {
        using var font = new Font("Malgun Gothic", 8f, FontStyle.Regular);
        int itemW = Math.Clamp((w - 32) / Math.Max(1, items.Count), 70, 140);
        int totalW = itemW * items.Count;
        int startX = Math.Max(12, (w - totalW) / 2);
        int y = h - 24;

        for (int i = 0; i < items.Count; i++)
        {
            int x = startX + i * itemW;
            using var b = new SolidBrush(items[i].Color);
            g.FillRectangle(b, x, y + 4, 10, 10);
            TextRenderer.DrawText(g, items[i].Name, font, new Rectangle(x + 14, y, itemW - 18, 18),
                Color.FromArgb(51, 65, 85), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    private static void ReadCategoryStrings(XElement? catEl, List<string> target)
    {
        if (catEl is null) return;
        foreach (XElement v in catEl.Descendants().Where(e => e.Name.LocalName == "pt").OrderBy(e => int.TryParse(e.Attribute("idx")?.Value, out int i) ? i : 0))
            target.Add(v.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value?.Trim() ?? "");
    }

    private static void ReadNumericValues(XElement? valEl, List<double> target)
    {
        if (valEl is null) return;
        foreach (XElement pt in valEl.Descendants().Where(e => e.Name.LocalName == "pt").OrderBy(e => int.TryParse(e.Attribute("idx")?.Value, out int i) ? i : 0))
        {
            string? raw = pt.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                target.Add(d);
            else
                target.Add(0);
        }
    }

    /// <summary>Renders an HWPX vector shape element (line, ellipse, rect, polygon, arc, curve, connectLine) to PNG.</summary>
    public static byte[]? RenderShapeToPng(XElement shapeEl, out uint outHwpWidth, out uint outHwpHeight)
    {
        outHwpWidth = 18000;
        outHwpHeight = 6000;

        string kind = shapeEl.Name.LocalName;
        XElement? szEl = shapeEl.Elements().FirstOrDefault(e => e.Name.LocalName == "curSz")
                         ?? shapeEl.Elements().FirstOrDefault(e => e.Name.LocalName == "sz")
                         ?? shapeEl.Elements().FirstOrDefault(e => e.Name.LocalName == "orgSz");

        long hw = szEl is not null && long.TryParse(szEl.Attribute("width")?.Value, out long w) && w > 0 ? w : 18000;
        long hh = szEl is not null && long.TryParse(szEl.Attribute("height")?.Value, out long h) && h > 0 ? h : 6000;

        if (kind is "line" or "connectLine" && hh < 1600)
            hh = 1600;

        outHwpWidth = (uint)Math.Clamp(hw, 2000, 42520);
        outHwpHeight = (uint)Math.Clamp(hh, 1200, 32000);

        // HWPUNIT -> px (roughly 96 DPI: 7200 HWPUNIT = 1 inch => / 75)
        int pxW = Math.Clamp((int)Math.Round(outHwpWidth / 70.0) + 16, 48, 720);
        int pxH = Math.Clamp((int)Math.Round(outHwpHeight / 70.0) + 16, 36, 480);

        XElement? lineShape = shapeEl.Elements().FirstOrDefault(e => e.Name.LocalName == "lineShape");
        Color strokeColor = ParseColor(lineShape?.Attribute("color")?.Value, Color.FromArgb(30, 41, 59));
        string lineStyle = lineShape?.Attribute("style")?.Value?.ToUpperInvariant() ?? "SOLID";
        float strokeWidth = 1.8f;
        if (lineShape is not null && int.TryParse(lineShape.Attribute("width")?.Value, out int lw) && lw > 0)
            strokeWidth = Math.Clamp(lw / 30f, 1.0f, 6.0f);

        XElement? fillBrush = shapeEl.Elements().FirstOrDefault(e => e.Name.LocalName == "fillBrush");
        Color? fillColor = null;
        Color? hatchColor = null;
        string? hatchStyle = null;
        Color? gradStart = null;
        Color? gradEnd = null;
        float gradAngle = 90f;

        if (fillBrush is not null)
        {
            XElement? winBrush = fillBrush.Elements().FirstOrDefault(e => e.Name.LocalName == "winBrush");
            if (winBrush is not null)
            {
                string? fc = winBrush.Attribute("faceColor")?.Value;
                if (!string.IsNullOrEmpty(fc) && !string.Equals(fc, "none", StringComparison.OrdinalIgnoreCase))
                    fillColor = ParseColor(fc, Color.FromArgb(239, 246, 255));
                string? hs = winBrush.Attribute("hatchStyle")?.Value;
                if (!string.IsNullOrEmpty(hs) && !string.Equals(hs, "NONE", StringComparison.OrdinalIgnoreCase))
                {
                    hatchStyle = hs.ToUpperInvariant();
                    hatchColor = ParseColor(winBrush.Attribute("hatchColor")?.Value, strokeColor);
                }
            }

            XElement? gradation = fillBrush.Elements().FirstOrDefault(e => e.Name.LocalName == "gradation");
            if (gradation is not null)
            {
                var colors = gradation.Elements().Where(e => e.Name.LocalName == "color")
                    .Select(e => ParseColor(e.Attribute("value")?.Value, Color.Transparent))
                    .Where(c => c.A > 0)
                    .ToList();
                if (colors.Count >= 2)
                {
                    gradStart = colors[0];
                    gradEnd = colors[^1];
                }
                if (float.TryParse(gradation.Attribute("angle")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float ga))
                    gradAngle = ga;
            }
        }

        // Rotation support
        float rotAngle = 0f;
        XElement? rotInfo = shapeEl.Elements().FirstOrDefault(e => e.Name.LocalName == "rotationInfo");
        if (rotInfo is not null && float.TryParse(rotInfo.Attribute("angle")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float ra))
            rotAngle = ra;

        // Expand canvas slightly when rotated so corners don't clip
        if (Math.Abs(rotAngle) > 0.1f)
        {
            int pad = (int)Math.Ceiling(Math.Max(pxW, pxH) * 0.22);
            pxW = Math.Clamp(pxW + pad, 48, 820);
            pxH = Math.Clamp(pxH + pad, 36, 560);
        }

        using var bmp = new Bitmap(pxW, pxH, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        float margin = Math.Abs(rotAngle) > 0.1f ? Math.Min(pxW, pxH) * 0.14f : 8f;
        var rect = new RectangleF(margin, margin, Math.Max(8f, pxW - margin * 2f), Math.Max(8f, pxH - margin * 2f));

        if (Math.Abs(rotAngle) > 0.1f)
        {
            float cx = rect.Left + rect.Width / 2f;
            float cy = rect.Top + rect.Height / 2f;
            g.TranslateTransform(cx, cy);
            g.RotateTransform(rotAngle);
            g.TranslateTransform(-cx, -cy);
        }

        Brush CreateFillBrush(Color? fallbackFill)
        {
            if (gradStart.HasValue && gradEnd.HasValue)
                return new LinearGradientBrush(rect, gradStart.Value, gradEnd.Value, gradAngle);
            if (!string.IsNullOrEmpty(hatchStyle))
            {
                HatchStyle hs = hatchStyle switch
                {
                    "HORIZONTAL" => HatchStyle.Horizontal,
                    "VERTICAL" => HatchStyle.Vertical,
                    "CROSS" => HatchStyle.Cross,
                    "BACK_SLASH" => HatchStyle.BackwardDiagonal,
                    "SLASH" => HatchStyle.ForwardDiagonal,
                    "CROSS_DIAGONAL" => HatchStyle.DiagonalCross,
                    _ => HatchStyle.Horizontal
                };
                return new HatchBrush(hs, hatchColor ?? strokeColor, fillColor ?? Color.White);
            }
            return new SolidBrush(fillColor ?? fallbackFill ?? Color.Transparent);
        }

        using var pen = new Pen(strokeColor, strokeWidth);
        if (lineStyle.Contains("DASH") && lineStyle.Contains("DOT"))
            pen.DashStyle = DashStyle.DashDot;
        else if (lineStyle.Contains("DASH"))
            pen.DashStyle = DashStyle.Dash;
        else if (lineStyle.Contains("DOT"))
            pen.DashStyle = DashStyle.Dot;

        if (lineShape is not null)
        {
            string headStyle = lineShape.Attribute("headStyle")?.Value?.ToUpperInvariant() ?? "NORMAL";
            string tailStyle = lineShape.Attribute("tailStyle")?.Value?.ToUpperInvariant() ?? "NORMAL";
            if (headStyle != "NORMAL" && headStyle != "NONE") pen.StartCap = LineCap.ArrowAnchor;
            if (tailStyle != "NORMAL" && tailStyle != "NONE") pen.EndCap = LineCap.ArrowAnchor;
        }

        bool hasAnyFill = fillColor.HasValue || (gradStart.HasValue && gradEnd.HasValue) || !string.IsNullOrEmpty(hatchStyle);

        if (kind is "line" or "connectLine")
        {
            float cy = rect.Top + rect.Height / 2f;
            g.DrawLine(pen, rect.Left, cy, rect.Right, cy);
        }
        else if (kind == "ellipse")
        {
            if (hasAnyFill)
            {
                using Brush fb = CreateFillBrush(null);
                g.FillEllipse(fb, rect);
            }
            if (lineStyle != "NONE")
                g.DrawEllipse(pen, rect);
        }
        else if (kind == "arc")
        {
            string arcType = shapeEl.Attribute("type")?.Value?.ToUpperInvariant() ?? "NORMAL";
            if (arcType == "PIE")
            {
                if (hasAnyFill)
                {
                    using Brush fb = CreateFillBrush(null);
                    g.FillPie(fb, rect.X, rect.Y, rect.Width, rect.Height, 180, 180);
                }
                g.DrawPie(pen, rect.X, rect.Y, rect.Width, rect.Height, 180, 180);
            }
            else if (arcType == "CHORD")
            {
                using var path = new GraphicsPath();
                path.AddArc(rect, 180, 180);
                path.CloseFigure();
                if (hasAnyFill)
                {
                    using Brush fb = CreateFillBrush(null);
                    g.FillPath(fb, path);
                }
                g.DrawPath(pen, path);
            }
            else
            {
                g.DrawArc(pen, rect, 180, 180);
            }
        }
        else if (kind == "polygon")
        {
            var pts = ReadShapePoints(shapeEl, hw, hh, rect);
            if (pts.Length >= 3)
            {
                if (hasAnyFill)
                {
                    using Brush fb = CreateFillBrush(null);
                    g.FillPolygon(fb, pts);
                }
                if (lineStyle != "NONE")
                    g.DrawPolygon(pen, pts);
            }
            else
            {
                if (hasAnyFill)
                {
                    using Brush fb = CreateFillBrush(null);
                    g.FillRectangle(fb, rect);
                }
                g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
            }
        }
        else if (kind == "curve")
        {
            var pts = ReadShapePoints(shapeEl, hw, hh, rect);
            if (pts.Length >= 2)
                g.DrawCurve(pen, pts);
            else
                g.DrawBezier(pen, rect.Left, rect.Bottom, rect.Left + rect.Width * 0.3f, rect.Top,
                    rect.Left + rect.Width * 0.7f, rect.Bottom, rect.Right, rect.Top);
        }
        else // rect / textbox
        {
            using Brush fb = CreateFillBrush(Color.FromArgb(245, 248, 255));
            g.FillRectangle(fb, rect);
            if (lineStyle != "NONE")
                g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
        }

        if (Math.Abs(rotAngle) > 0.1f)
            g.ResetTransform();

        // Draw internal shape text if present
        XElement? drawText = shapeEl.Descendants().FirstOrDefault(e => e.Name.LocalName == "drawText");
        if (drawText is not null)
        {
            string innerText = string.Join("\n", drawText.Descendants()
                .Where(e => e.Name.LocalName == "p")
                .Select(p => string.Concat(p.Descendants().Where(t => t.Name.LocalName == "t").Select(t => t.Value)))
                .Where(s => !string.IsNullOrWhiteSpace(s)));
            if (!string.IsNullOrEmpty(innerText))
            {
                using var f = new Font("Malgun Gothic", 9.5f, FontStyle.Regular);
                TextRenderer.DrawText(g, innerText, f, Rectangle.Round(rect),
                    Color.FromArgb(30, 41, 59), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            }
        }

        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static PointF[] ReadShapePoints(XElement shapeEl, long hw, long hh, RectangleF rect)
    {
        var list = new List<PointF>();
        foreach (XElement pt in shapeEl.Elements().Where(e => e.Name.LocalName == "pt"))
        {
            if (double.TryParse(pt.Attribute("x")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double px) &&
                double.TryParse(pt.Attribute("y")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double py))
            {
                float sx = rect.Left + (float)(Math.Clamp(px / Math.Max(1.0, hw), 0.0, 1.0) * rect.Width);
                float sy = rect.Top + (float)(Math.Clamp(py / Math.Max(1.0, hh), 0.0, 1.0) * rect.Height);
                list.Add(new PointF(sx, sy));
            }
        }
        return [.. list];
    }

    private static Color ParseColor(string? raw, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw, "none", StringComparison.OrdinalIgnoreCase))
            return fallback;
        string clean = raw.Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..];
        if (clean.Length != 6) return fallback;
        if (byte.TryParse(clean[..2], NumberStyles.HexNumber, null, out byte r) &&
            byte.TryParse(clean[2..4], NumberStyles.HexNumber, null, out byte g) &&
            byte.TryParse(clean[4..6], NumberStyles.HexNumber, null, out byte b))
            return Color.FromArgb(r, g, b);
        return fallback;
    }
}
