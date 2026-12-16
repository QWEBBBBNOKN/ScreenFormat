using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace ScreenFormat;

/// <summary>Скриншот, «приколотый» поверх всех окон. Таскается мышью, колесо меняет прозрачность,
/// двойной клик, правая кнопка или крестик закрывают.</summary>
internal sealed class PinWindow : Window
{
    private const double Shadow = 16;   // запас вокруг картинки под тень

    private PinWindow(BitmapSource image)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;
        Width = 1;
        Height = 1;

        var picture = new Image { Source = image, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);

        var frame = new Border
        {
            Margin = new Thickness(Shadow),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x70, 0x8E, 0xC5, 0xFF)),
            Child = picture,
            Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 3, Opacity = 0.55, Color = Colors.Black },
        };

        var close = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x12, 0x14, 0x1A)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, Shadow - 8, Shadow - 8, 0),
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
            Child = new Path
            {
                Data = Geometry.Parse("M 0,0 L 8,8 M 8,0 L 0,8"),
                Stroke = new SolidColorBrush(Color.FromRgb(0xEE, 0xF1, 0xF6)),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Width = 8,
                Height = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        close.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            Close();
        };

        var root = new Grid();
        root.Children.Add(frame);
        root.Children.Add(close);
        Content = root;

        MouseEnter += (_, _) => close.Visibility = Visibility.Visible;
        MouseLeave += (_, _) => close.Visibility = Visibility.Collapsed;
        MouseRightButtonUp += (_, _) => Close();
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                Close();
                return;
            }
            try { DragMove(); } catch (InvalidOperationException) { }
        };
        MouseWheel += (_, e) => Opacity = Math.Clamp(Opacity + (e.Delta > 0 ? 0.1 : -0.1), 0.2, 1.0);
    }

    /// <summary>Показывает картинку ровно на том месте экрана, где она была снята (x, y в пикселях).</summary>
    public static void Pin(BitmapSource image, int x, int y)
    {
        var window = new PinWindow(image);
        window.Show();
        IntPtr hwnd = new WindowInteropHelper(window).Handle;

        // Сначала на нужный монитор: окно примет его масштаб (DPI), и только потом растягиваем до размера картинки.
        Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        double scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        window.Width = image.PixelWidth / scale + Shadow * 2;
        window.Height = image.PixelHeight / scale + Shadow * 2;

        int pad = (int)Math.Round(Shadow * scale);
        Native.SetWindowPos(hwnd, IntPtr.Zero, x - pad, y - pad, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }
}
