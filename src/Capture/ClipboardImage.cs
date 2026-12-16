using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;

namespace ScreenFormat;

internal static class ClipboardImage
{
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

        // Предпочитаем PNG, поскольку DIB может потерять прозрачность.
        if (Clipboard.GetDataObject() is { } data && data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream ms)
        {
            try
            {
                ms.Position = 0;
                var frame = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                frame.Freeze();
                return frame;
            }
            catch { /* Используем стандартный формат буфера обмена. */ }
        }

        var image = Clipboard.GetImage();
        image?.Freeze();
        return image;
    }
}
