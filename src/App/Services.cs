using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SkiaSharp;

namespace ScreenFormat;

/// <summary>Настройки в %APPDATA%\ScreenFormat\settings.json.</summary>
internal sealed class Settings
{
    public bool SystemAudio { get; set; } = true;
    public bool Microphone { get; set; }
    public string? Folder { get; set; }

    /// <summary>Последний выбранный формат: он подсвечивается, и по Enter сохраняется именно он.</summary>
    public string LastFormat { get; set; } = "png";

    /// <summary>Перехватывать Win+Shift+S и показывать вместо ножниц свою область выделения.</summary>
    public bool ReplaceSystemShortcut { get; set; } = true;

    /// <summary>Перехватывать PrtScn и открывать свой выделитель.</summary>
    public bool ReplacePrintScreen { get; set; } = true;

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ScreenFormat", "settings.json");

    public string ResolveFolder() => string.IsNullOrWhiteSpace(Folder) ? DefaultFolder : Folder;

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { /* битый файл настроек не повод падать */ }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch { }
    }
}

internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ScreenFormat";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) != null;
    }

    public static void Set(bool on)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                        ?? Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}

internal static class ClipboardImage
{
    /// <summary>Достаёт картинку из буфера. Буфер иногда занят другой программой, поэтому несколько попыток.</summary>
    public static BitmapSource? TryRead()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try { return Read(); }
            catch (ExternalException) { Thread.Sleep(40); }
            catch (Exception) { return null; }
        }
        return null;
    }

    private static BitmapSource? Read()
    {
        if (!Clipboard.ContainsImage()) return null;

        // Формат PNG точнее, чем DIB: без чёрного фона и потерянной прозрачности.
        if (Clipboard.GetDataObject() is { } data && data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream ms)
        {
            try
            {
                ms.Position = 0;
                var frame = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                frame.Freeze();
                return frame;
            }
            catch { /* упадём на обычный путь ниже */ }
        }

        var image = Clipboard.GetImage();
        image?.Freeze();
        return image;
    }
}

internal static class ErrorLog
{
    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ScreenFormat", "error.log");

    /// <summary>Пишет ошибку в %APPDATA%\ScreenFormat\error.log, чтобы было что показать при разборе.</summary>
    public static void Write(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }
}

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
            try { if (File.Exists(path)) File.Delete(path); } catch { }   // не оставляем пустой файл
            throw;
        }
        return path;
    }

    /// <summary>Кодирует картинку в нужный формат и пишет в любой поток (файл или память).</summary>
    public static void Encode(BitmapSource source, string ext, Stream output)
    {
        switch (ext)
        {
            case "png":
                // прозрачность сохраняем, только если она есть в исходнике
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

    /// <summary>Чистая копия в нужном формате пикселей, без метаданных и цветовых профилей исходника.
    /// Кодировщики WPF капризны к «нестандартным» источникам, а с такой копией работают ровно.</summary>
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

    // В WPF нет WebP-кодировщика, поэтому для него берём SkiaSharp.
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

/// <summary>Сколько будет весить файл в каждом формате (показывается на кнопках).</summary>
internal static class FormatSizes
{
    public static long Measure(BitmapSource source, string ext)
    {
        if (ext == "bmp")
        {
            // BMP без сжатия: размер считается формулой, кодировать незачем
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
