using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace AirBridge.Services;

public static class IconGenerator
{
    private static readonly Lazy<byte[]> CachedAppleTouchIconPng = new(() =>
        TryReadEmbeddedBytes("AirBridge.Assets.AirBridge_180_fullbleed.png") ?? RenderAppIconPng(180));

    private static readonly Lazy<byte[]> CachedPwaIcon192Png = new(() =>
        TryReadEmbeddedBytes("AirBridge.Assets.AirBridge_192_fullbleed.png") ?? RenderAppIconPng(192));

    private static readonly Lazy<byte[]> CachedSquircleLogoPng = new(() =>
        TryReadEmbeddedBytes("AirBridge.Assets.AirBridge_256.png") ?? RenderAppIconPng(256));

    private static readonly Lazy<byte[]> CachedFaviconIco = new(() =>
        TryReadEmbeddedBytes("AirBridge.Assets.AirBridge.ico") ?? Array.Empty<byte>());

    public static byte[] GetAppleTouchIconPng() => CachedAppleTouchIconPng.Value;
    public static byte[] GetPwaIcon192Png() => CachedPwaIcon192Png.Value;
    public static byte[] GetSquircleLogoPng() => CachedSquircleLogoPng.Value;
    public static byte[] GetFaviconIco() => CachedFaviconIco.Value;

    public static Icon CreateTrayIcon()
    {
        byte[] icoBytes = GetFaviconIco();
        if (icoBytes.Length > 0)
        {
            try
            {
                using var ms = new MemoryStream(icoBytes);
                // Select crisp 32x32 frame from multi-res ICO for HiDPI Windows 11 system tray
                return new Icon(ms, new Size(32, 32));
            }
            catch
            {
                // Fall back to procedural icon below
            }
        }

        using var bmp = RenderAppBitmap(64, rounded: true);
        IntPtr hIcon = bmp.GetHicon();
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

    private static byte[]? TryReadEmbeddedBytes(string resourceName)
    {
        try
        {
            using Stream? s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
            if (s == null) return null;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static byte[] RenderAppIconPng(int size)
    {
        using var bmp = RenderAppBitmap(size, rounded: false);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static Bitmap RenderAppBitmap(int size, bool rounded)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        var bounds = rounded ? new RectangleF(2, 2, size - 4, size - 4) : new RectangleF(0, 0, size, size);
        using var clipPath = rounded ? CreateRoundedRectPath(bounds, size * 0.25f) : null;
        if (clipPath != null) g.SetClip(clipPath);

        // Rich multi-stop Aurora Cobalt -> Indigo -> Violet gradient
        using (var bgBrush = new LinearGradientBrush(
                   new PointF(0, 0),
                   new PointF(size, size),
                   Color.FromArgb(255, 14, 165, 255),
                   Color.FromArgb(255, 108, 71, 255)))
        {
            var cb = new ColorBlend(3)
            {
                Colors = new[]
                {
                    Color.FromArgb(255, 18, 184, 255),  // Luminous Cyan-Blue
                    Color.FromArgb(255, 10, 132, 255),  // Apple Electric Blue
                    Color.FromArgb(255, 110, 72, 255)   // Deep Aurora Violet
                },
                Positions = new[] { 0f, 0.52f, 1f }
            };
            bgBrush.InterpolationColors = cb;
            g.FillRectangle(bgBrush, bounds);
        }

        // Top-left luminous specular orb highlight
        using (var glowPath = new GraphicsPath())
        {
            glowPath.AddEllipse(-size * 0.15f, -size * 0.25f, size * 0.95f, size * 0.95f);
            using var pgb = new PathGradientBrush(glowPath)
            {
                CenterColor = Color.FromArgb(88, 255, 255, 255),
                SurroundColors = new[] { Color.FromArgb(0, 255, 255, 255) }
            };
            g.FillPath(pgb, glowPath);
        }

        // Subtle inner glass ring
        if (clipPath != null)
        {
            g.ResetClip();
            using var rimPen = new Pen(Color.FromArgb(95, 255, 255, 255), Math.Max(1.2f, size * 0.025f));
            g.DrawPath(rimPen, clipPath);
            g.SetClip(clipPath);
        }

        // Soft shadow behind transfer arrows for 3D depth
        float stroke = Math.Max(3.2f, size * 0.088f);
        float shadowOffset = Math.Max(1f, size * 0.022f);
        DrawTransferArrows(g, size, stroke, Color.FromArgb(60, 10, 20, 60), 0, shadowOffset);
        DrawTransferArrows(g, size, stroke, Color.White, 0, 0);

        g.ResetClip();
        return bmp;
    }

    private static void DrawTransferArrows(Graphics g, int size, float stroke, Color color, float dx, float dy)
    {
        using var pen = new Pen(color, stroke)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        float y1 = size * 0.355f + dy;
        float y2 = size * 0.645f + dy;
        float xLeft = size * 0.23f + dx;
        float xRight = size * 0.77f + dx;
        float head = size * 0.135f;

        // Top arrow (->)
        g.DrawLine(pen, xLeft, y1, xRight, y1);
        g.DrawLine(pen, xRight - head, y1 - head, xRight, y1);
        g.DrawLine(pen, xRight - head, y1 + head, xRight, y1);

        // Bottom arrow (<-)
        g.DrawLine(pen, xRight, y2, xLeft, y2);
        g.DrawLine(pen, xLeft + head, y2 - head, xLeft, y2);
        g.DrawLine(pen, xLeft + head, y2 + head, xLeft, y2);
    }

    private static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
