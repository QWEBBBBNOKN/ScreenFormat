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
        for (int n = 0; ; n++)
        {
            string name = n == 0 ? stem : $"{stem} ({n})";
            string path = Path.Combine(folder, $"{name}.{ext}");
            FileStream file;
            try
            {
                file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 80 or 183)
            {
                // Имя уже занято. Не открываем и не удаляем чужой файл.
                continue;
            }

            try
            {
                using (file) Encode(source, ext, file);
                return path;
            }
            catch
            {
                try { File.Delete(path); } catch (Exception ex) { ErrorLog.Write(ex); }
                throw;
            }
        }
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
