using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace ScreenFormat;

public partial class PopupWindow : Window
{
    private const bool UseBackdropBlur = true;
    private const bool UseHotkeys = true;
    private const int TimeoutMs = 6000;
    private const int SlideDip = 18;

    private static readonly (string Label, string Ext, string Caption)[] Formats =
    {
        ("PNG", "png", "без потерь"),
        ("JPG", "jpg", "меньше размер"),
        ("WEBP", "webp", "самый лёгкий"),
        ("BMP", "bmp", "без сжатия"),
    };

    private static readonly Color LabelColor = Color.FromRgb(0xEE, 0xF1, 0xF6);
    private static readonly Color CaptionColor = Color.FromArgb(0x8C, 0xEE, 0xF1, 0xF6);
    private static readonly Color DarkLabel = Color.FromRgb(0x12, 0x14, 0x1A);
    private static readonly Color DarkCaption = Color.FromArgb(0xB4, 0x12, 0x14, 0x1A);

    private sealed record ButtonParts(
        string Ext, Button Button, Border Chosen, Border Badge, SolidColorBrush Label, SolidColorBrush Caption, TextBlock CaptionText);

    private readonly Func<string> _getFolder;
    private readonly bool _backdrop;
    private readonly List<ButtonParts> _parts = new();
    private readonly ScaleTransform _lifeScale = new(1, 1);
    private readonly DispatcherTimer _closeTimer = new();
    private AnimationClock? _lifeClock;
    private BitmapSource? _image;
    private bool _saved;
    private bool _hiding;
    private bool _hotkeysOn;
    private int _animToken;
    private int _pickId;

    private UIElement FadeTarget => _backdrop ? Body : Card;

    public PopupWindow(Func<string> getFolder)
    {
        _getFolder = getFolder;
        // Системный акрил доступен с Windows 11 22H2.
        _backdrop = UseBackdropBlur && Environment.OSVersion.Version.Build >= 22621;

        InitializeComponent();

        // До первого расчёта позиции окно остаётся за пределами экрана.
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;

        if (_backdrop)
        {
            // DWM не применяет акрил к многослойным окнам.
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(0),
                GlassFrameThickness = new Thickness(-1),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false,
            });
            Card.Background = new SolidColorBrush(Color.FromArgb(0x70, 18, 20, 26));
            Sheen.CornerRadius = new CornerRadius(8, 8, 0, 0);
        }
        else
        {
            AllowsTransparency = true;
            Card.CornerRadius = new CornerRadius(18);
            Card.Background = new SolidColorBrush(Color.FromArgb(0xE1, 18, 20, 26));
            Sheen.CornerRadius = new CornerRadius(17, 17, 0, 0);
        }

        Thumb.Clip = new RectangleGeometry(new Rect(0, 0, 84, 52), 10, 10);
        Life.RenderTransformOrigin = new Point(0, 0.5);
        Life.RenderTransform = _lifeScale;

        _closeTimer.Tick += (_, _) => HidePopup();

        for (int i = 0; i < Formats.Length; i++)
        {
            var parts = MakeButton(i, Formats[i].Label, Formats[i].Ext, Formats[i].Caption);
            _parts.Add(parts);
            ButtonsRow.Children.Add(parts.Button);
        }
    }

    private ButtonParts MakeButton(int index, string label, string ext, string caption)
    {
        var labelBrush = new SolidColorBrush(LabelColor);
        var captionBrush = new SolidColorBrush(CaptionColor);

        var texts = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = labelBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        var captionText = new TextBlock
        {
            Text = caption,
            FontSize = 11,
            Foreground = captionBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 1, 0, 0),
        };
        texts.Children.Add(captionText);

        var badge = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromArgb(0x1C, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 6, 0),
            Child = new TextBlock
            {
                Text = (index + 1).ToString(),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(0xB4, 0xEE, 0xF1, 0xF6)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var layout = new Grid();
        layout.Children.Add(texts);
        layout.Children.Add(badge);

        var button = new Button { Style = (Style)FindResource("FormatButton"), Content = layout };
        button.ApplyTemplate();
        var chosen = (Border)button.Template.FindName("Chosen", button);
        button.Click += (_, _) => Pick(ext);

        return new ButtonParts(ext, button, chosen, badge, labelBrush, captionBrush, captionText);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(hwnd)!;
        source.AddHook(HwndHook);

        Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW);

        if (_backdrop)
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
            SetDwm(hwnd, 20, 1);  // DWMWA_USE_IMMERSIVE_DARK_MODE
            SetDwm(hwnd, 33, 2);  // DWMWA_WINDOW_CORNER_PREFERENCE
            SetDwm(hwnd, 38, 3);  // DWMWA_SYSTEMBACKDROP_TYPE
        }
    }

    private static void SetDwm(IntPtr hwnd, int attribute, int value) =>
        Native.DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    public void ShowFor(BitmapSource image)
    {
        _image = image;
        _saved = false;
        _hiding = false;
        _pickId++;
        _closeTimer.Stop();
        ResetVisualState();

        TitleText.Text = "Сохранить скриншот как";
        SubText.Text = $"{image.PixelWidth}×{image.PixelHeight}";
        Thumb.Source = image;

        bool fresh = !IsVisible;
        if (fresh)
        {
            FadeTarget.Opacity = 0;
            Show();
        }
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        var (x, y, offset) = Place(hwnd);

        if (fresh)
        {
            Move(hwnd, x, y + offset);
            Run(260, EaseOutCubic, p =>
            {
                FadeTarget.Opacity = p;
                Move(hwnd, x, y + (int)Math.Round((1 - p) * offset));
            });
        }
        else
        {
            _animToken++;
            FadeTarget.Opacity = 1;
            Move(hwnd, x, y);
        }

        if (UseHotkeys) RegisterHotkeys(hwnd);
        StartLife();
        _ = ShowSizesAsync(image, _pickId);
    }

    public void HideNow()
    {
        _animToken++;
        _closeTimer.Stop();
        StopLife();
        UnregisterHotkeys();
        ClearPreview();
    }

    private void ClearPreview()
    {
        _pickId++;
        _hiding = false;
        Hide();
        _image = null;
        Thumb.Source = null;
    }

    private async Task ShowSizesAsync(BitmapSource image, int id)
    {
        foreach (var part in _parts)
        {
            if (id != _pickId || _saved) return;
            string ext = part.Ext;
            try
            {
                long bytes = await Task.Run(() => FormatSizes.Measure(image, ext));
                if (id == _pickId && !_saved) part.CaptionText.Text = FormatSizes.Format(bytes);
            }
            catch (Exception) { }
        }
    }

    private void HidePopup()
    {
        _closeTimer.Stop();
        StopLife();
        UnregisterHotkeys();
        if (!IsVisible || _hiding) return;
        _hiding = true;

        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        Native.GetWindowRect(hwnd, out var rect);
        int x = rect.Left, y = rect.Top;
        int offset = (int)(SlideDip / 2.0 * VisualTreeHelper.GetDpi(this).DpiScaleY);

        Run(160, EaseInQuad, p =>
        {
            FadeTarget.Opacity = 1 - p;
            Move(hwnd, x, y + (int)Math.Round(p * offset));
        }, ClearPreview);
    }

    private (int X, int Y, int Offset) Place(IntPtr hwnd)
    {
        var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;

        // Переносим окно на нужный монитор до расчёта размеров с учётом DPI.
        Move(hwnd, area.Left, area.Top);
        Native.GetWindowRect(hwnd, out var rect);
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;

        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        return (area.Left + (area.Width - width) / 2,
                area.Bottom - height - (int)(48 * scale),
                (int)(SlideDip * scale));
    }

    private static void Move(IntPtr hwnd, int x, int y) =>
        Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);

    private static Duration Ms(int ms) => new(TimeSpan.FromMilliseconds(ms));
    private static double EaseOutCubic(double t) => 1 - Math.Pow(1 - t, 3);
    private static double EaseInQuad(double t) => t * t;

    private void Run(int durationMs, Func<double, double> ease, Action<double> step, Action? done = null)
    {
        int token = ++_animToken;
        var clock = Stopwatch.StartNew();
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (token != _animToken)
            {
                CompositionTarget.Rendering -= handler;
                return;
            }
            double t = Math.Min(1.0, clock.ElapsedMilliseconds / (double)durationMs);
            step(ease(t));
            if (t >= 1.0)
            {
                CompositionTarget.Rendering -= handler;
                done?.Invoke();
            }
        };
        CompositionTarget.Rendering += handler;
    }

    private static void SetOpacity(UIElement element, double value)
    {
        element.BeginAnimation(OpacityProperty, null);
        element.Opacity = value;
    }

    private void ResetVisualState()
    {
        foreach (var p in _parts)
        {
            SetOpacity(p.Button, 1);
            SetOpacity(p.Chosen, 0);
            SetOpacity(p.Badge, 1);
            p.Label.BeginAnimation(SolidColorBrush.ColorProperty, null);
            p.Label.Color = LabelColor;
            p.Caption.BeginAnimation(SolidColorBrush.ColorProperty, null);
            p.Caption.Color = CaptionColor;
            p.CaptionText.Text = Array.Find(Formats, f => f.Ext == p.Ext).Caption;
        }
        SetOpacity(TextStack, 1);
        SetOpacity(ThumbDim, 0);
        SetOpacity(CheckBadge, 0);
        CheckScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        CheckScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        CheckScale.ScaleX = 0.5;
        CheckScale.ScaleY = 0.5;
        ButtonsRow.IsEnabled = true;
    }

    private void HighlightChosen(string ext)
    {
        foreach (var p in _parts)
        {
            if (p.Ext == ext)
            {
                p.Chosen.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(160)));
                p.Badge.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(120)));
                p.Label.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(DarkLabel, Ms(160)));
                p.Caption.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(DarkCaption, Ms(160)));
            }
            else
            {
                p.Button.BeginAnimation(OpacityProperty, new DoubleAnimation(0.28, Ms(200)));
            }
        }
    }

    private async Task SwapTextAsync(int pickId, string title, string sub)
    {
        TextStack.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(90)));
        await Task.Delay(90);
        if (pickId != _pickId) return;
        TitleText.Text = title;
        SubText.Text = sub;
        TextStack.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(170)));
    }

    private void ShowCheck()
    {
        ThumbDim.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(220)));
        CheckBadge.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(140)));
        var pop = new DoubleAnimation(0.5, 1, Ms(300))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 },
        };
        CheckScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        CheckScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    private void StartLife()
    {
        var clock = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(TimeoutMs)).CreateClock();
        _lifeClock = clock;
        clock.Completed += (_, _) =>
        {
            if (ReferenceEquals(_lifeClock, clock) && !_saved) HidePopup();
        };
        _lifeScale.ApplyAnimationClock(ScaleTransform.ScaleXProperty, clock);
    }

    private void StopLife()
    {
        _lifeClock = null;
        _lifeScale.ApplyAnimationClock(ScaleTransform.ScaleXProperty, null);
        _lifeScale.ScaleX = 0;
    }

    private void OnMouseEnter(object sender, MouseEventArgs e)
    {
        if (_saved) return;
        try { _lifeClock?.Controller?.Pause(); } catch (InvalidOperationException) { }
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (_saved) return;
        try { _lifeClock?.Controller?.Resume(); } catch (InvalidOperationException) { }
    }

    private async void Pick(string ext)
    {
        if (_image == null || _saved) return;
        _saved = true;
        UnregisterHotkeys();
        int pickId = _pickId;
        StopLife();
        ButtonsRow.IsEnabled = false;
        HighlightChosen(ext);

        var image = _image;
        string folder = _getFolder();
        var minimumPause = Task.Delay(380);

        try
        {
            string path = await Task.Run(() => ImageSaver.Save(image, folder, ext));
            await minimumPause;
            if (pickId != _pickId) return;  // За время кодирования мог измениться текущий снимок.

            await SwapTextAsync(pickId, "Сохранено", Path.GetFileName(path));
            if (pickId != _pickId) return;
            ShowCheck();
            _closeTimer.Interval = TimeSpan.FromMilliseconds(1300);
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            if (pickId != _pickId) return;
            string reason = ex.Message.Replace('\r', ' ').Replace('\n', ' ');
            await SwapTextAsync(pickId, "Не удалось сохранить", reason);
            if (pickId != _pickId) return;
            _closeTimer.Interval = TimeSpan.FromMilliseconds(6000);
        }

        if (pickId == _pickId) _closeTimer.Start();
    }

    // Окно не забирает фокус, поэтому на время показа нужны глобальные сочетания.
    private void RegisterHotkeys(IntPtr hwnd)
    {
        if (_hotkeysOn) return;
        for (int i = 0; i < 4; i++)
        {
            Native.RegisterHotKey(hwnd, 1 + i, Native.MOD_NOREPEAT, (uint)(0x31 + i));
            Native.RegisterHotKey(hwnd, 5 + i, Native.MOD_NOREPEAT, (uint)(0x61 + i));
        }
        Native.RegisterHotKey(hwnd, 9, Native.MOD_NOREPEAT, 0x1B);
        _hotkeysOn = true;
    }

    private void UnregisterHotkeys()
    {
        if (!_hotkeysOn) return;
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        for (int id = 1; id <= 9; id++) Native.UnregisterHotKey(hwnd, id);
        _hotkeysOn = false;
    }

    private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY)
        {
            handled = true;
            int id = wParam.ToInt32();
            if (id >= 1 && id <= 4) Pick(Formats[id - 1].Ext);
            else if (id >= 5 && id <= 8) Pick(Formats[id - 5].Ext);
            else if (id == 9 && !_saved) HidePopup();
        }
        return IntPtr.Zero;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.D1: case Key.NumPad1: Pick(Formats[0].Ext); break;
            case Key.D2: case Key.NumPad2: Pick(Formats[1].Ext); break;
            case Key.D3: case Key.NumPad3: Pick(Formats[2].Ext); break;
            case Key.D4: case Key.NumPad4: Pick(Formats[3].Ext); break;
            case Key.Escape: if (!_saved) HidePopup(); break;
        }
    }
}
