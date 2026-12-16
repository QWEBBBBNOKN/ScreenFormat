using System;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace ScreenFormat;

internal static class ImageSaver
{
    public static string Save(BitmapSource source, string folder, string ext)
    {
        Directory.CreateDirectory(folder);

        string stem = DateTime.Now.ToString("'Screenshot' yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
        string path = Path.Combine(folder, $"{stem}.{ext}");
        for (int n = 1; File.Exists(path); n++)
            path = Path.Combine(folder, $"{stem} ({n}).{ext}");

        try
        {
            using var file = File.Create(path);
            Encode(source, ext, file);
        }
        catch
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            throw;
        }
        return path;
    }

    public static void Encode(BitmapSource source, string ext, Stream output)
    {
        switch (ext)
        {
            case "png":
                EncodeWpf(new PngBitmapEncoder(), Normalize(source, HasAlpha(source) ? PixelFormats.Bgra32 : PixelFormats.Bgr24), output);
                break;
            case "jpg":
                EncodeWpf(new JpegBitmapEncoder { QualityLevel = 92 }, Normalize(source, PixelFormats.Bgr24), output);
                break;
            case "bmp":
                EncodeWpf(new BmpBitmapEncoder(), Normalize(source, PixelFormats.Bgr24), output);
                break;
            case "webp":
                EncodeWebp(source, output);
                break;
            default:
                throw new ArgumentException("Неизвестный формат: " + ext);
        }
    }

    private static bool HasAlpha(BitmapSource source) =>
        source.Format == PixelFormats.Bgra32 || source.Format == PixelFormats.Pbgra32 ||
        source.Format == PixelFormats.Rgba64 || source.Format == PixelFormats.Prgba64;

    // Копируем пиксели без метаданных и цветового профиля для совместимости с кодировщиками WPF.
    private static BitmapSource Normalize(BitmapSource source, PixelFormat format)
    {
        BitmapSource converted = source.Format == format
            ? source
            : new FormatConvertedBitmap(source, format, null, 0);

        int stride = (converted.PixelWidth * format.BitsPerPixel + 7) / 8;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        return BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96, format, null, pixels, stride);
    }

    private static void EncodeWpf(BitmapEncoder encoder, BitmapSource source, Stream output)
    {
        encoder.Frames.Add(BitmapFrame.Create(source));
        encoder.Save(output);
    }

    private static void EncodeWebp(BitmapSource source, Stream output)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        int width = bgra.PixelWidth, height = bgra.PixelHeight, stride = width * 4;
        var pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);

        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var image = SKImage.FromPixelCopy(info, pixels, stride);
        using var data = image.Encode(SKEncodedImageFormat.Webp, 90)
                         ?? throw new InvalidOperationException("Не удалось закодировать WebP");
        data.SaveTo(output);
    }
}
