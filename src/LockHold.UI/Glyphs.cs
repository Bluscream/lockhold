using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace LockHold;

/// <summary>Toolbar/list icons rendered from the Windows icon font (Fluent on 11, MDL2 on 10).</summary>
internal static class Glyphs
{
    internal const char AddFile = '';
    internal const char AddFolder = '';
    internal const char Edit = '';
    internal const char Delete = '';
    internal const char Undo = '';
    internal const char Play = '';
    internal const char Stop = '';
    internal const char Restart = '';
    internal const char Lock = '';
    internal const char Clock = '';
    internal const char Warning = '';
    internal const char Info = '';
    internal const char Paste = '';
    internal const char Log = '';

    internal static readonly Color Green = Color.FromArgb(0x10, 0x7C, 0x10);
    internal static readonly Color Red = Color.FromArgb(0xC4, 0x2B, 0x1C);
    internal static readonly Color Amber = Color.FromArgb(0x9D, 0x5D, 0x00);

    private static readonly string FontName =
        new InstalledFontCollection().Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    internal static Bitmap Render(char glyph, int size, Color color)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font(FontName, size * 0.72f, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph.ToString(), font, brush, new RectangleF(0, 0, size, size), format);
        return bmp;
    }
}
