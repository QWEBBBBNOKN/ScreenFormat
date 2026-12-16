using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace ScreenFormat;

internal static class FormatSizes
{
    public static long Measure(BitmapSource source, string ext)
    {
        if (ext == "bmp")
        {
            // У 24-битного BMP заголовок занимает 54 байта, строки выровнены по 4 байта.
            long rowBytes = ((long)source.PixelWidth * 3 + 3) / 4 * 4;
            return 54 + rowBytes * source.PixelHeight;
        }
        using var memory = new MemoryStream();
        ImageSaver.Encode(source, ext, memory);
        return memory.Length;
    }

    public static string Format(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1048576.0:0.0} МБ" : $"{Math.Max(1, bytes / 1024)} КБ";
}
