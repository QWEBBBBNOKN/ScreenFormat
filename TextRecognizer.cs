using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace ScreenFormat;

/// <summary>Распознавание текста встроенным в Windows движком (интернет не нужен).</summary>
internal static class TextRecognizer
{
    public static async Task<string> RecognizeAsync(BitmapSource source)
    {
        // язык берётся из профиля пользователя: для русского текста нужен установленный русский язык Windows
        var engine = OcrEngine.TryCreateFromUserProfileLanguages()
                     ?? OcrEngine.TryCreateFromLanguage(new Language("en-US"))
                     ?? throw new InvalidOperationException("В Windows нет языка для распознавания текста.");

        // мелкий текст читается лучше, если картинку увеличить, а слишком большую движок не принимает
        int maxSide = Math.Max(source.PixelWidth, source.PixelHeight);
        double scale = maxSide < 1200 ? 2.0 : 1.0;
        if (maxSide * scale > OcrEngine.MaxImageDimension)
            scale = OcrEngine.MaxImageDimension / (double)maxSide;

        BitmapSource input = source;
        if (Math.Abs(scale - 1.0) > 0.01)
            input = new TransformedBitmap(source, new ScaleTransform(scale, scale));

        using var memory = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(input));
        encoder.Save(memory);
        memory.Position = 0;

        using var randomAccess = memory.AsRandomAccessStream();
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(randomAccess);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(bitmap);
        return result.Text;
    }
}
