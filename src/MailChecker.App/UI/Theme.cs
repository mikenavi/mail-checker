using System.Drawing.Drawing2D;
using System.Drawing.Text;
using MailChecker.Core.Models;

namespace MailChecker.App.UI;

/// <summary>
/// Палитра и шрифты тёмного оформления shadcn zinc для системного трея, иконок, DWM-рамки и резервного экрана WebView2.
/// </summary>
internal static class Theme
{
    public static bool Light { get; set; }
    public static Color Canvas => Light ? Color.FromArgb(250,250,250) : Color.FromArgb(9, 9, 11);
    public static Color Surface => Light ? Color.FromArgb(255,255,255) : Color.FromArgb(24, 24, 27);
    public static Color SurfaceHover => Light ? Color.FromArgb(237,237,240) : Color.FromArgb(39, 39, 42);
    public static Color SurfacePressed => Light ? Color.FromArgb(228,228,231) : Color.FromArgb(50, 50, 56);

    // Границы
    public static Color Border => Light ? Color.FromArgb(228,228,231) : Color.FromArgb(39, 39, 42);
    public static Color BorderStrong => Light ? Color.FromArgb(207,207,213) : Color.FromArgb(63, 63, 70);
    public static Color BorderHover => Light ? Color.FromArgb(161,161,170) : Color.FromArgb(82, 82, 91);

    // Типографика
    public static Color TextPrimary => Light ? Color.FromArgb(24,24,27) : Color.FromArgb(250, 250, 250);
    public static Color TextSecondary => Light ? Color.FromArgb(82,82,91) : Color.FromArgb(161, 161, 170);
    public static Color TextMuted => Light ? Color.FromArgb(96,96,105) : Color.FromArgb(148, 148, 158);
    public static Color TextDisabled => Light ? Color.FromArgb(113,113,122) : Color.FromArgb(99, 99, 107);

    // Первичная светлая кнопка и акценты
    public static readonly Color PrimaryBg = Color.FromArgb(250, 250, 250);      // #FAFAFA (zinc-50)
    public static readonly Color PrimaryFg = Color.FromArgb(9, 9, 11);           // #09090B (zinc-950)

    // Семантика для трея и бейджей
    public static readonly Color UnreadBg = Color.FromArgb(220, 38, 38);         // #DC2626 (red-600)
    public static readonly Color UnreadFg = Color.FromArgb(250, 250, 250);       // #FAFAFA
    public static readonly Color WarningDot = Color.FromArgb(245, 158, 11);      // #F59E0B (amber-500)
    public static readonly Color WarningBadgeFg = Color.FromArgb(9, 9, 11);      // #09090B
    public static Color ErrorText => Light ? Color.FromArgb(185,28,28) : Color.FromArgb(252, 165, 165);

    // Шрифты для меню трея и fallback-экрана
    public static Font FontTitle { get; } = new("Segoe UI Semibold", 11.5f, FontStyle.Regular, GraphicsUnit.Point);
    public static Font FontBody { get; } = new("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
    public static Font FontBodySemiBold { get; } = new("Segoe UI Semibold", 9f, FontStyle.Regular, GraphicsUnit.Point);

    private static readonly TrayMenuMetrics SmallMenuMetrics = CreateTrayMenuMetrics(TrayMenuSizes.SmallSpec);
    private static readonly TrayMenuMetrics MediumMenuMetrics = CreateTrayMenuMetrics(TrayMenuSizes.MediumSpec);
    private static readonly TrayMenuMetrics LargeMenuMetrics = CreateTrayMenuMetrics(TrayMenuSizes.LargeSpec);

    public static Font MenuFont => MediumMenuMetrics.Font;
    public static Font MenuBold => MediumMenuMetrics.BoldFont;

    public static TrayMenuMetrics GetTrayMenuMetrics(string? menuSize) =>
        TrayMenuSizes.Normalize(menuSize) switch
        {
            TrayMenuSizes.Medium => MediumMenuMetrics,
            TrayMenuSizes.Large => LargeMenuMetrics,
            _ => SmallMenuMetrics
        };

    public static bool IsMenuBoldFont(Font? font) =>
        font is not null &&
        (ReferenceEquals(font, SmallMenuMetrics.BoldFont) ||
         ReferenceEquals(font, MediumMenuMetrics.BoldFont) ||
         ReferenceEquals(font, LargeMenuMetrics.BoldFont));

    private static TrayMenuMetrics CreateTrayMenuMetrics(TrayMenuSizeSpec spec) => new(
        spec,
        new Font("Segoe UI", spec.FontSizePt, FontStyle.Regular, GraphicsUnit.Point),
        new Font("Segoe UI Semibold", spec.FontSizePt, FontStyle.Regular, GraphicsUnit.Point));

    public static int Scale(int px96, int deviceDpi)
    {
        var dpi = deviceDpi > 0 ? deviceDpi : 96;
        return (int)Math.Round(px96 * (dpi / 96f));
    }

    public static Color ParseHex(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }

        try
        {
            return ColorTranslator.FromHtml(hex);
        }
        catch
        {
            return fallback;
        }
    }

    /// <summary>
    /// Возвращает хорошо читаемую на тёмной поверхности точку-индикатор провайдера.
    /// </summary>
    public static Color ResolveProviderDotColor(string? accentHex, bool enabled)
    {
        if (!enabled)
        {
            return BorderHover;
        }

        var color = ParseHex(accentHex, TextSecondary);

        // Тёмные или слишком насыщенные цвета провайдеров слегка высветляем для контраста на zinc-900.
        var luminance = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;
        if (luminance < 0.36)
        {
            var r = Math.Min(255, (int)Math.Round(color.R + (255 - color.R) * 0.32));
            var g = Math.Min(255, (int)Math.Round(color.G + (255 - color.G) * 0.32));
            var b = Math.Min(255, (int)Math.Round(color.B + (255 - color.B) * 0.32));
            return Color.FromArgb(r, g, b);
        }

        return color;
    }

    public static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        if (diameter <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>
/// Resolved WinForms fonts and 96-DPI metrics for a tray menu size preset.
/// </summary>
internal readonly record struct TrayMenuMetrics(
    TrayMenuSizeSpec Spec,
    Font Font,
    Font BoldFont);

/// <summary>
/// Semantic color tone for right-aligned count/status text in the tray mailbox menu.
/// </summary>
internal enum TrayMenuCountTone
{
    Default = 0,
    Muted = 1,
    Error = 2
}

/// <summary>
/// Тёмный рендерер контекстного меню трея в палитре shadcn zinc.
/// </summary>
internal sealed class CleanMenuRenderer : ToolStripProfessionalRenderer
{
    public CleanMenuRenderer()
        : base(new CleanMenuColorTable())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(Theme.Surface);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var rect = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        using var pen = new Pen(Theme.BorderStrong, 1f);
        e.Graphics.DrawRectangle(pen, rect);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Enabled)
        {
            return;
        }

        if (e.Item.Selected || e.Item.Pressed)
        {
            var g = e.Graphics;
            var prevSmoothing = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var dpi = e.ToolStrip?.DeviceDpi ?? 96;
            var insetX = Theme.Scale(4, dpi);
            var insetY = Theme.Scale(1, dpi);
            var radius = Theme.Scale(4, dpi);

            var rect = new RectangleF(
                insetX,
                insetY,
                Math.Max(1f, e.Item.Width - insetX * 2f - 1f),
                Math.Max(1f, e.Item.Height - insetY * 2f - 1f));
            using var path = Theme.CreateRoundedRectPath(rect, radius);
            using var fill = new SolidBrush(e.Item.Pressed ? Theme.SurfacePressed : Theme.SurfaceHover);
            g.FillPath(fill, path);

            g.SmoothingMode = prevSmoothing;
        }
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        var dpi = e.ToolStrip?.DeviceDpi ?? 96;
        var insetX = Theme.Scale(8, dpi);
        var y = e.Item.Height / 2;
        using var pen = new Pen(Theme.Border, 1f);
        e.Graphics.DrawLine(pen, insetX, y, Math.Max(insetX, e.Item.Width - insetX), y);
    }

    protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
    {
        if (e.Image is null)
        {
            base.OnRenderItemImage(e);
            return;
        }

        var rect = e.ImageRectangle;
        var centeredY = (e.Item.Height - rect.Height) / 2;
        var centeredRect = new Rectangle(rect.X, centeredY, rect.Width, rect.Height);
        base.OnRenderItemImage(new ToolStripItemImageRenderEventArgs(
            e.Graphics,
            e.Item,
            e.Image,
            centeredRect));
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var g = e.Graphics;
        var prevSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var bounds = e.ImageRectangle;
        var size = Math.Min(bounds.Width, bounds.Height);
        var cx = bounds.X + bounds.Width / 2f;
        var cy = e.Item.Height / 2f;
        var r = Math.Max(3.5f, size * 0.34f);
        var strokeWidth = Math.Max(1.35f, size * 0.10f);

        using var pen = new Pen(Theme.TextPrimary, strokeWidth)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        g.DrawLines(pen,
        [
            new PointF(cx - r * 0.72f, cy + r * 0.05f),
            new PointF(cx - r * 0.16f, cy + r * 0.62f),
            new PointF(cx + r * 0.80f, cy - r * 0.56f)
        ]);

        g.SmoothingMode = prevSmoothing;
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Enabled == true ? Theme.TextSecondary : Theme.TextDisabled;
        if (e.Item is not null)
        {
            var rect = e.ArrowRectangle;
            e.ArrowRectangle = new Rectangle(rect.X, 0, rect.Width, e.Item.Height);
        }

        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        if (e.Item is ToolStripMenuItem menuItem)
        {
            // WinForms lays out text against the unpadded menu row. Use its column
            // bounds but center both the label and shortcut in the full item height.
            var column = e.TextRectangle;
            e.TextRectangle = new Rectangle(column.X, 0, column.Width, menuItem.Height);
            e.TextFormat = (e.TextFormat & ~TextFormatFlags.Bottom)
                | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;

            var isShortcutText = !string.IsNullOrEmpty(menuItem.ShortcutKeyDisplayString) &&
                                 string.Equals(e.Text, menuItem.ShortcutKeyDisplayString, StringComparison.Ordinal);

            if (!menuItem.Enabled)
            {
                e.TextColor = Theme.IsMenuBoldFont(menuItem.Font)
                    ? Theme.TextSecondary
                    : Theme.TextDisabled;
            }
            else if (isShortcutText)
            {
                if (menuItem.Tag is TrayMenuCountTone tone)
                {
                    e.TextColor = tone switch
                    {
                        TrayMenuCountTone.Error => Theme.ErrorText,
                        TrayMenuCountTone.Muted => Theme.TextMuted,
                        _ => Theme.TextPrimary
                    };
                }
                else if (e.Text is not null && (
                    e.Text.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                    e.Text.Contains("ошибка", StringComparison.OrdinalIgnoreCase) ||
                    e.Text.Contains("(!)", StringComparison.Ordinal)))
                {
                    e.TextColor = Theme.ErrorText;
                }
                else if (e.Text is "0" or "off" or "выкл" or "…")
                {
                    e.TextColor = Theme.TextMuted;
                }
                else
                {
                    e.TextColor = Theme.TextPrimary;
                }
            }
            else
            {
                e.TextColor = menuItem.Tag is TrayMenuCountTone.Muted ? Theme.TextSecondary : Theme.TextPrimary;
            }
        }
        else
        {
            e.TextColor = Theme.TextPrimary;
        }

        base.OnRenderItemText(e);
    }

    private sealed class CleanMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Surface;
        public override Color ImageMarginGradientBegin => Theme.Surface;
        public override Color ImageMarginGradientMiddle => Theme.Surface;
        public override Color ImageMarginGradientEnd => Theme.Surface;
        public override Color MenuBorder => Theme.BorderStrong;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Theme.SurfaceHover;
        public override Color MenuItemSelectedGradientBegin => Theme.SurfaceHover;
        public override Color MenuItemSelectedGradientEnd => Theme.SurfaceHover;
        public override Color MenuItemPressedGradientBegin => Theme.SurfacePressed;
        public override Color MenuItemPressedGradientEnd => Theme.SurfacePressed;
        public override Color SeparatorDark => Theme.Border;
        public override Color SeparatorLight => Theme.Surface;
        public override Color CheckBackground => Color.Transparent;
        public override Color CheckSelectedBackground => Color.Transparent;
        public override Color CheckPressedBackground => Color.Transparent;
    }
}
