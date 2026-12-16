using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;

namespace ScreenFormat;

internal static class TrayIcon
{
    public static Icon Create()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico");
            if (stream != null)
            {
                return new Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
            }
        }
        catch (Exception)
        {

        }
        return DrawFallback();
    }

    private static Icon DrawFallback()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using var body = RoundedRect(new RectangleF(2, 2, 28, 28), 14);
            using var fill = new SolidBrush(Color.FromArgb(0x9C, 0xC9, 0xFF));
            g.FillPath(fill, body);

            using var pen = new Pen(Color.FromArgb(18, 20, 26), 2.5f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            foreach (var (x, y, dx, dy) in new[] { (9f, 9f, 1f, 1f), (23f, 9f, -1f, 1f), (9f, 23f, 1f, -1f), (23f, 23f, -1f, -1f) })
            {
                g.DrawLines(pen, new[]
                {
                    new PointF(x + dx * 6, y),
                    new PointF(x, y),
                    new PointF(x, y + dy * 6),
                });
            }
        }

        IntPtr handle = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            Native.DestroyIcon(handle);
        }
    }

    private static GraphicsPath RoundedRect(RectangleF r, float d)
    {
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
