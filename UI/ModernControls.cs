using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MultiConverter.UI;

public static class ModernTheme
{
    // Studio Dark palette (Audio Editor & Timeline)
    public static readonly Color DarkCanvas = Color.FromArgb(15, 17, 23);         // #0F1117
    public static readonly Color DarkSurface = Color.FromArgb(22, 25, 34);        // #161922
    public static readonly Color DarkElevated = Color.FromArgb(30, 34, 46);       // #1E222E
    public static readonly Color DarkHover = Color.FromArgb(40, 46, 62);          // #282E3E
    public static readonly Color DarkBorder = Color.FromArgb(46, 53, 72);         // #2E3548
    public static readonly Color DarkText = Color.FromArgb(241, 245, 249);        // #F1F5F9
    public static readonly Color DarkTextSub = Color.FromArgb(148, 163, 184);     // #94A3B8
    public static readonly Color DarkTextMuted = Color.FromArgb(100, 116, 139);   // #64748B

    // Shared accents
    public static readonly Color AccentBlue = Color.FromArgb(59, 130, 246);       // #3B82F6
    public static readonly Color AccentBlueHover = Color.FromArgb(37, 99, 235);   // #2563EB
    public static readonly Color AccentViolet = Color.FromArgb(139, 92, 246);     // #8B5CF6
    public static readonly Color AccentVioletHover = Color.FromArgb(124, 58, 237);// #7C3AED
    public static readonly Color AccentRose = Color.FromArgb(244, 63, 94);        // #F43F5E
    public static readonly Color AccentAmber = Color.FromArgb(245, 158, 11);      // #F59E0B
    public static readonly Color AccentEmerald = Color.FromArgb(16, 185, 129);    // #10B981

    // Clean Light palette (MainForm)
    public static readonly Color LightCanvas = Color.FromArgb(244, 246, 250);     // #F4F6FA
    public static readonly Color LightSurface = Color.White;
    public static readonly Color LightBorder = Color.FromArgb(226, 232, 240);     // #E2E8F0
    public static readonly Color LightText = Color.FromArgb(15, 23, 42);          // #0F172A
    public static readonly Color LightTextSub = Color.FromArgb(71, 85, 105);      // #475569

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyDarkTitleBar(Form form, bool dark = true)
    {
        try
        {
            int useDark = dark ? 1 : 0;
            // DWMWA_USE_IMMERSIVE_DARK_MODE (20 on Win10 20H1+/Win11)
            if (DwmSetWindowAttribute(form.Handle, 20, ref useDark, sizeof(int)) != 0)
                DwmSetWindowAttribute(form.Handle, 19, ref useDark, sizeof(int));
        }
        catch { }
    }

    public static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        int maxR = Math.Min(bounds.Width, bounds.Height) / 2;
        int r = Math.Clamp(radius, 0, maxR);
        if (r <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }
        int d = r * 2;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static float GetDpiScale(Control? control)
    {
        int dpi = control?.DeviceDpi ?? 96;
        return dpi > 0 ? dpi / 96f : 1f;
    }

    public static int Scale(Control? control, int logicalPx) =>
        (int)Math.Round(logicalPx * GetDpiScale(control));

    public static int Scale(int dpi, int logicalPx) =>
        (int)Math.Round(logicalPx * (dpi > 0 ? dpi / 96f : 1f));

    /// <summary>
    /// Ensures a button is wide and tall enough for its rendered text at the current DPI.
    /// </summary>
    public static void EnsureButtonFitsText(Button btn, int horizontalPadLogical = 22, int verticalPadLogical = 8)
    {
        if (string.IsNullOrEmpty(btn.Text) || btn.Dock is DockStyle.Fill or DockStyle.Top or DockStyle.Bottom)
            return;

        Size measured = TextRenderer.MeasureText(
            btn.Text,
            btn.Font,
            Size.Empty,
            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

        int padH = Scale(btn, horizontalPadLogical) + btn.Padding.Horizontal;
        int padV = Scale(btn, verticalPadLogical) + btn.Padding.Vertical;
        int minW = measured.Width + padH;
        int minH = measured.Height + padV;

        if (btn.Width < minW)
            btn.Width = minW;
        if (btn.Height < minH)
            btn.Height = minH;
    }

    /// <summary>
    /// Ensures a DropDownList ComboBox is wide enough to display its longest item plus the dropdown button.
    /// </summary>
    public static void EnsureComboFitsItems(ComboBox combo, int extraArrowLogical = 34)
    {
        if (combo.Dock is DockStyle.Fill or DockStyle.Top or DockStyle.Bottom || combo.Items.Count == 0)
            return;

        int maxTextWidth = 0;
        foreach (object? item in combo.Items)
        {
            string? text = item?.ToString();
            if (string.IsNullOrEmpty(text)) continue;
            Size measured = TextRenderer.MeasureText(
                text,
                combo.Font,
                Size.Empty,
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (measured.Width > maxTextWidth)
                maxTextWidth = measured.Width;
        }

        int minW = maxTextWidth + Scale(combo, extraArrowLogical);
        if (combo.Width < minW)
            combo.Width = minW;
    }

    /// <summary>
    /// Recursively ensures buttons and ComboBoxes fit their text at the current DPI without clipping.
    /// </summary>
    public static void EnsureControlTextsFit(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (child is ModernButton mb)
            {
                EnsureButtonFitsText(mb);
            }
            else if (child is ComboBox cb && cb.DropDownStyle == ComboBoxStyle.DropDownList)
            {
                EnsureComboFitsItems(cb);
            }

            if (child.HasChildren)
                EnsureControlTextsFit(child);
        }
    }

    public static void StyleRoundedButton(Button btn, string text, int width, int height,
        Color back, Color hover, Color fore, Color? border = null, int radius = 7, bool bold = false)
    {
        btn.Text = text;
        btn.Width = width;
        btn.Height = height;
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderSize = border.HasValue ? 1 : 0;
        if (border.HasValue)
            btn.FlatAppearance.BorderColor = border.Value;
        btn.FlatAppearance.MouseOverBackColor = hover;
        btn.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(hover, 0.08f);
        btn.BackColor = back;
        btn.ForeColor = fore;
        btn.Font = new Font("Segoe UI", 9f, bold ? FontStyle.Bold : FontStyle.Regular);
        btn.Cursor = Cursors.Hand;
        btn.UseVisualStyleBackColor = false;

        if (btn is ModernButton mb)
        {
            mb.CornerRadius = radius;
            mb.NormalColor = back;
            mb.HoverColor = hover;
            mb.BorderColor = border ?? Color.Transparent;
        }
    }
}

/// <summary>Smooth anti-aliased rounded button with hover/press feedback.</summary>
public sealed class ModernButton : Button
{
    private bool _hovered;
    private bool _pressed;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int CornerRadius { get; set; } = 7;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color NormalColor { get; set; } = ModernTheme.AccentBlue;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color HoverColor { get; set; } = ModernTheme.AccentBlueHover;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor { get; set; } = Color.Transparent;

    public ModernButton()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.UserPaint |
            ControlStyles.ResizeRedraw,
            true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovered = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovered = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        if (mevent.Button == MouseButtons.Left)
        {
            _pressed = true;
            Invalidate();
        }
        base.OnMouseDown(mevent);
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(mevent);
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        Graphics g = pevent.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // Clear with parent background so rounded corners look seamless
        Color parentBg = Parent?.BackColor ?? Color.White;
        g.Clear(parentBg);

        if (Width <= 1 || Height <= 1) return;

        Rectangle rect = new(0, 0, Width - 1, Height - 1);
        int scaledRadius = ModernTheme.Scale(this, CornerRadius);
        Color fill = !Enabled
            ? Color.FromArgb(120, NormalColor)
            : _pressed
                ? ControlPaint.Dark(HoverColor, 0.08f)
                : _hovered
                    ? HoverColor
                    : NormalColor;

        using (var path = ModernTheme.CreateRoundedRect(rect, scaledRadius))
        {
            using (var brush = new SolidBrush(fill))
                g.FillPath(brush, path);

            if (BorderColor != Color.Transparent)
            {
                using var pen = new Pen(Enabled ? BorderColor : Color.FromArgb(90, BorderColor), 1f);
                g.DrawPath(pen, path);
            }
        }

        Color textColor = Enabled ? ForeColor : Color.FromArgb(160, ForeColor);
        TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
            (TextAlign switch
            {
                ContentAlignment.MiddleLeft => TextFormatFlags.Left,
                ContentAlignment.MiddleRight => TextFormatFlags.Right,
                _ => TextFormatFlags.HorizontalCenter
            });
        Rectangle textRect = new(Padding.Left, Padding.Top, Math.Max(0, Width - Padding.Horizontal), Math.Max(0, Height - Padding.Vertical));
        TextRenderer.DrawText(g, Text, Font, textRect, textColor, flags);
    }
}
