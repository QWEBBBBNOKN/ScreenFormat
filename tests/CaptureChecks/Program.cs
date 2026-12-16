using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenFormat;
using SkiaSharp;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var folder = Directory.CreateTempSubdirectory("ScreenFormat-capture-");
        try
        {
            var pixels = new byte[101 * 65 * 4];
            new Random(23).NextBytes(pixels);
            var image = BitmapSource.Create(101, 65, 96, 96, PixelFormats.Bgra32, null, pixels, 404);
            image.Freeze();

            foreach (var ext in new[] { "png", "jpg", "bmp", "webp" })
            {
                long estimate = FormatSizes.Measure(image, ext);
                string file = ImageSaver.Save(image, folder.FullName, ext);
                using var decoded = SKBitmap.Decode(file);
                if (decoded == null || decoded.Width != 101 || decoded.Height != 65)
                    throw new Exception($"Invalid {ext} image.");
                if (ext is "png" or "webp" && decoded.GetPixel(10, 10).Alpha != pixels[10 * 404 + 43])
                    throw new Exception($"Lost {ext} alpha.");
                long actual = new FileInfo(file).Length;
                Console.WriteLine($"{ext} {estimate}/{actual}");
                if (actual != estimate) throw new Exception($"Wrong size for {ext}.");
            }

            using var png = new MemoryStream();
            ImageSaver.Encode(image, "png", png);
            var data = new System.Windows.DataObject("PNG", png);
            var copy = ClipboardImage.ReadPng(data);
            if (copy == null || !copy.IsFrozen || copy.PixelWidth != 101 || copy.PixelHeight != 65)
                throw new Exception("PNG clipboard image not decoded.");
            var invalid = new System.Windows.DataObject("PNG", new MemoryStream(new byte[] { 1, 2, 3 }));
            if (ClipboardImage.ReadPng(invalid) != null) throw new Exception("Invalid clipboard PNG accepted.");

            var paths = new string[32];
            Parallel.For(0, paths.Length, i => paths[i] = ImageSaver.Save(image, folder.FullName, "png"));
            if (paths.Distinct().Count() != paths.Length || folder.GetFiles().Length != paths.Length + 4)
                throw new Exception("Parallel saves overwrote a file.");
            try
            {
                ImageSaver.Save(image, folder.FullName, "invalid");
                throw new Exception("Unsupported format accepted.");
            }
            catch (ArgumentException) { }
            if (folder.GetFiles("*.invalid").Length != 0) throw new Exception("Partial image left behind.");
            Console.WriteLine("Capture checks passed.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
