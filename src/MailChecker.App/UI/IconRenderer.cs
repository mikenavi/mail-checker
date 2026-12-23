using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace MailChecker.App.UI;

/// <summary>
/// Векторный генератор иконок для системного трея, меню трея и окна приложения в тёмной палитре shadcn zinc.
/// </summary>
internal static class IconRenderer
{
    private const string AppIconResourceName = "MailChecker.App.Assets.MailChecker.ico";

    /// <summary>
    /// Рисует иконку трея: контрастный светлый конверт + бейдж с общим числом непрочитанных (или индикатор ошибки).
    /// Возвращает собственный экземпляр Icon, которым безопасно владеет вызывающий код.
    /// </summary>
    public static Icon CreateTrayIcon(int totalUnread, bool hasErrors, bool isChecking, int size = 32)
    {
        var pixelSize = Math.Clamp(size, 16, 64);
        using var bitmap = new Bitmap(pixelSize, pixelSize);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);

        DrawEnvelopeGlyph(
            g,
            new RectangleF(pixelSize * 0.06f, pixelSize * 0.14f, pixelSize * 0.88f, pixelSize * 0.68f),
            hasUnread: totalUnread > 0,
            hasErrors: hasErrors,
            isChecking: isChecking);

        if (totalUnread > 0)
        {
            var badgeText = totalUnread > 99 ? "99+" : totalUnread.ToString();
            DrawUnreadBadge(g, pixelSize, badgeText);
        }
        else if (hasErrors)
        {
            DrawWarningDot(g, pixelSize);
        }

        return CreateOwnedIcon(bitmap);
    }

    /// <summary>
    /// Возвращает статическую иконку окна приложения (из встроенного MailChecker.ico с резервной векторной отрисовкой).
    /// </summary>
    public static Icon CreateAppWindowIcon()
    {
        try
        {
            using var iconStream = typeof(IconRenderer).Assembly.GetManifestResourceStream(AppIconResourceName);
            if (iconStream is not null)
            {
                return new Icon(iconStream);
            }
        }
        catch
        {
            // Откатываемся на динамическую отрисовку, если встроенный ресурс недоступен.
        }

        using var bitmap = new Bitmap(48, 48);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        var bgRect = new RectangleF(2.5f, 2.5f, 43f, 43f);
        using (var path = Theme.CreateRoundedRectPath(bgRect, 10f))
        using (var brush = new SolidBrush(Theme.SurfaceHover))
        using (var border = new Pen(Theme.BorderHover, 1.5f))
        {
            g.FillPath(brush, path);
            g.DrawPath(border, path);
        }

        using var pen = new Pen(Theme.TextPrimary, 2.5f)
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };

        var envRect = new RectangleF(10.5f, 14.5f, 27f, 19f);
        using (var envPath = Theme.CreateRoundedRectPath(envRect, 3f))
        {
            g.DrawPath(pen, envPath);
        }

        g.DrawLines(pen,
        [
            new PointF(envRect.Left + 2f, envRect.Top + 2f),
            new PointF(envRect.Left + envRect.Width / 2f, envRect.Top + envRect.Height * 0.56f),
            new PointF(envRect.Right - 2f, envRect.Top + 2f)
        ]);

        return CreateOwnedIcon(bitmap);
    }

    /// <summary>
    /// Рисует мини-индикатор для пункта контекстного меню трея (точка цвета провайдера / статуса).
    /// </summary>
    public static Bitmap CreateMenuDotBitmap(Color dotColor, bool isError, int size = 16)
    {
        var pixelSize = Math.Clamp(size, 10, 64);
        var scale = pixelSize / 16f;
        var bmp = new Bitmap(pixelSize, pixelSize);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        if (isError)
        {
            using var brush = new SolidBrush(Theme.WarningDot);
            using var pen = new Pen(Theme.WarningBadgeFg, Math.Max(1.2f, 1.5f * scale))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            using var dotBrush = new SolidBrush(Theme.WarningBadgeFg);
            g.FillEllipse(brush, 2.5f * scale, 2.5f * scale, 11f * scale, 11f * scale);
            g.DrawLine(pen, 8f * scale, 5.2f * scale, 8f * scale, 8.6f * scale);
            g.FillEllipse(dotBrush, 7.1f * scale, 10.2f * scale, 1.8f * scale, 1.8f * scale);
        }
        else
        {
            var dotDiameter = pixelSize * 0.5f;
            var dotOffset = (pixelSize - dotDiameter) / 2f;
            using var brush = new SolidBrush(dotColor);
            g.FillEllipse(brush, dotOffset, dotOffset, dotDiameter, dotDiameter);
        }

        return bmp;
    }

    private static void DrawEnvelopeGlyph(
        Graphics g,
        RectangleF rect,
        bool hasUnread,
        bool hasErrors,
        bool isChecking)
    {
        var fillColor = hasUnread
            ? Theme.PrimaryBg
            : Color.FromArgb(228, 228, 231); // zinc-200: чётко виден и на тёмной, и на светлой панели задач

        var strokeColor = hasErrors
            ? Theme.WarningDot
            : (isChecking ? Color.FromArgb(59, 130, 246) : Theme.Surface);

        var strokeWidth = Math.Max(1.6f, rect.Width * 0.085f);

        using var envPath = Theme.CreateRoundedRectPath(rect, Math.Max(2f, rect.Width * 0.1f));
        using var fillBrush = new SolidBrush(fillColor);
        using var strokePen = new Pen(strokeColor, strokeWidth)
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };

        g.FillPath(fillBrush, envPath);
        g.DrawPath(strokePen, envPath);

        g.DrawLines(strokePen,
        [
            new PointF(rect.Left + strokeWidth * 0.6f, rect.Top + strokeWidth * 0.6f),
            new PointF(rect.Left + rect.Width / 2f, rect.Top + rect.Height * 0.56f),
            new PointF(rect.Right - strokeWidth * 0.6f, rect.Top + strokeWidth * 0.6f)
        ]);
    }

    private static void DrawUnreadBadge(Graphics g, int size, string text)
    {
        var badgeH = size * 0.58f;
        var badgeW = text.Length switch
        {
            1 => size * 0.58f,
            2 => size * 0.72f,
            _ => size * 0.90f
        };

        var rect = new RectangleF(size - badgeW - 0.5f, size - badgeH - 0.5f, badgeW, badgeH);

        using var path = Theme.CreateRoundedRectPath(rect, badgeH / 2f);
        using var bgBrush = new SolidBrush(Theme.UnreadBg);
        using var borderPen = new Pen(Theme.PrimaryBg, Math.Max(1.1f, size * 0.045f));

        g.FillPath(bgBrush, path);
        g.DrawPath(borderPen, path);

        var fontSize = text.Length switch
        {
            1 => size * 0.34f,
            2 => size * 0.30f,
            _ => size * 0.24f
        };

        using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var sf = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var textBrush = new SolidBrush(Theme.UnreadFg);

        var textRect = new RectangleF(rect.X, rect.Y + size * 0.02f, rect.Width, rect.Height);
        g.DrawString(text, font, textBrush, textRect, sf);
    }

    private static void DrawWarningDot(Graphics g, int size)
    {
        var d = size * 0.42f;
        var rect = new RectangleF(size - d - 1f, size - d - 1f, d, d);

        using var fill = new SolidBrush(Theme.WarningDot);
        using var outline = new Pen(Theme.Surface, Math.Max(1.2f, size * 0.05f));
        g.FillEllipse(fill, rect);
        g.DrawEllipse(outline, rect);
    }

    private static Icon CreateOwnedIcon(Bitmap bitmap)
    {
        var hIcon = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
