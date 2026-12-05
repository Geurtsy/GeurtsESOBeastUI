using System.Drawing.Drawing2D;

namespace GeurtsESOBeastUI;

internal static class InstallerTheme
{
    internal static readonly Color Background = Color.FromArgb(9, 16, 17);
    internal static readonly Color Frame = Color.FromArgb(12, 24, 19);
    internal static readonly Color Surface = Color.FromArgb(9, 19, 15);
    internal static readonly Color Field = Color.FromArgb(6, 14, 11);
    internal static readonly Color Line = Color.FromArgb(37, 66, 51);
    internal static readonly Color Edge = Color.FromArgb(73, 102, 83);
    internal static readonly Color Text = Color.FromArgb(228, 238, 232);
    internal static readonly Color Muted = Color.FromArgb(160, 181, 168);
    internal static readonly Color Green = Color.FromArgb(116, 244, 164);
    internal static readonly Color Cyan = Color.FromArgb(121, 199, 230);
    internal static readonly Color Amber = Color.FromArgb(239, 205, 128);

    internal static Font Mono(float size, FontStyle style = FontStyle.Regular) => new("Consolas", size, style);

    internal static void DrawCorners(Graphics graphics, Rectangle bounds, int length, Color color)
    {
        using var pen = new Pen(color);
        var left = bounds.Left;
        var top = bounds.Top;
        var right = bounds.Right - 1;
        var bottom = bounds.Bottom - 1;
        graphics.DrawLines(pen, [new Point(left, top + length), new(left, top), new(left + length, top)]);
        graphics.DrawLines(pen, [new Point(right - length, top), new(right, top), new(right, top + length)]);
        graphics.DrawLines(pen, [new Point(left, bottom - length), new(left, bottom), new(left + length, bottom)]);
        graphics.DrawLines(pen, [new Point(right - length, bottom), new(right, bottom), new(right, bottom - length)]);
    }
}

internal sealed class InstallerBackdrop : Panel
{
    private readonly Bitmap scene;

    internal InstallerBackdrop()
    {
        DoubleBuffered = true;
        using var stream = typeof(InstallerBackdrop).Assembly.GetManifestResourceStream("GeurtsESOBeastUI.Riften.jpg")!;
        using var source = Image.FromStream(stream);
        scene = new Bitmap(source);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (ClientSize.Width == 0 || ClientSize.Height == 0) return;
        var zoom = 1.1f * Math.Max((float)Width / scene.Width, (float)Height / scene.Height);
        var width = Width / zoom;
        var height = Height / zoom;
        var crop = new RectangleF((scene.Width - width) / 2, (scene.Height - height) / 2, width, height);
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.DrawImage(scene, ClientRectangle, crop, GraphicsUnit.Pixel);
        using var dim = new SolidBrush(Color.FromArgb(151, InstallerTheme.Background));
        e.Graphics.FillRectangle(dim, ClientRectangle);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) scene.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class HudPanel(bool brackets = false) : Panel
{
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 2 || Height < 2) return;
        using var pen = new Pen(brackets ? InstallerTheme.Edge : InstallerTheme.Line);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        if (brackets && Width > 36 && Height > 36)
            InstallerTheme.DrawCorners(e.Graphics, Rectangle.Inflate(ClientRectangle, -6, -6), 15, InstallerTheme.Green);
    }
}

internal sealed class HudMark : Control
{
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var size = Math.Min(Width, Height) - 4;
        if (size < 16) return;
        var x = Width / 2;
        var y = Height / 2;
        var r = size / 3;
        InstallerTheme.DrawCorners(e.Graphics, new Rectangle(x - size / 2, y - size / 2, size, size), size / 4, InstallerTheme.Edge);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var outer = new Pen(InstallerTheme.Green);
        using var inner = new Pen(InstallerTheme.Edge);
        using var dot = new SolidBrush(InstallerTheme.Green);
        e.Graphics.DrawPolygon(outer, [new Point(x, y - r), new(x + r, y), new(x, y + r), new(x - r, y)]);
        e.Graphics.DrawEllipse(inner, x - r / 2, y - r / 2, r, r);
        e.Graphics.FillEllipse(dot, x - 2, y - 2, 5, 5);
    }
}

internal sealed class HudTitle : Control
{
    private const string Title = "ESOBeast Installer";

    internal HudTitle()
    {
        AccessibleName = Title;
        AccessibleRole = AccessibleRole.StaticText;
        Font = InstallerTheme.Mono(27, FontStyle.Bold);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        var unbounded = new Size(int.MaxValue, int.MaxValue);
        Size Measure(string text, Font font) => TextRenderer.MeasureText(e.Graphics, text, font, unbounded, flags);
        using var compact = Measure(Title, Font).Width > Width ? InstallerTheme.Mono(21, FontStyle.Bold) : null;
        var font = compact ?? Font;
        var x = 0;
        var y = Math.Max(0, (Height - Measure(Title, font).Height) / 2);
        foreach (var (text, color) in new[]
        {
            ("ESO", InstallerTheme.Text), ("Beast", InstallerTheme.Green), (" Installer", InstallerTheme.Text),
        })
        {
            TextRenderer.DrawText(e.Graphics, text, font, new Point(x, y), color, flags);
            x += Measure(text, font).Width;
        }
    }
}

internal sealed class HudMeter : Control
{
    private int value;

    internal void SetValue(int progress)
    {
        value = progress;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        const int segmentCount = 20;
        using var track = new SolidBrush(InstallerTheme.Line);
        using var fill = new SolidBrush(InstallerTheme.Green);
        var filledWidth = Width * value / 100;
        for (var segment = 0; segment < segmentCount; segment++)
        {
            var start = Width * segment / segmentCount;
            var end = Width * (segment + 1) / segmentCount - 2;
            if (end <= start) continue;
            e.Graphics.FillRectangle(track, start, 0, end - start, Height);
            if (filledWidth > start)
                e.Graphics.FillRectangle(fill, start, 0, Math.Min(filledWidth, end) - start, Height);
        }
    }
}
