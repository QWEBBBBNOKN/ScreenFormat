using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Forms = System.Windows.Forms;

namespace ScreenFormat;

/// <summary>Что выделителю нужно от остальной программы: папка, последний формат, буфер обмена.</summary>
internal sealed record SelectorOptions(
    Func<string> GetFolder,
    Func<string> GetLastFormat,
    Action<string> SetLastFormat,
    Action<BitmapSource> CopyImage,
    Action<string> CopyText,
    Action<System.Drawing.Rectangle> Record,
    bool VideoOnly, Settings AudioSettings);

/// <summary>
/// Собственная область выделения с мини-редактором. Снимок экрана замораживается, поверх него рисуется
/// затемнение с «вырезом». После выделения рядом с рамкой появляется панель: пометки, форматы с размерами
/// файлов, копирование, закрепление и распознавание текста.
/// На каждый монитор открывается своё окно, так масштаб (DPI) у каждого верный.
/// </summary>
public partial class SelectorWindow : Window
{
    private const int EscHotkeyId = 20;
    private const double MinSide = 6;   // меньше этого размера считаем случайным кликом

    private static readonly List<SelectorWindow> Active = new();
    private static SelectorOptions? _options;
    private static IntPtr _escHwnd;

    public static bool IsSelecting => Active.Count > 0;

    private readonly BitmapSource _shot;
    private readonly int _bx, _by, _bw, _bh;   // положение и размер монитора в пикселях
    private readonly bool _showHint;
    private readonly ImageBrush _loupeBrush;
    private Point _start;
    private Rect _selection;
    private bool _dragging;
    private bool _closing;

    // ------------------------------------------------------------ запуск

    internal static void Begin(SelectorOptions options)
    {
        if (IsSelecting) return;
        _options = options;

        try
        {
            // Сначала снимаем ВСЕ мониторы, и только потом показываем окна, иначе в кадр попадут они сами.
            var cursorScreen = Forms.Screen.FromPoint(Forms.Cursor.Position);
            var shots = Forms.Screen.AllScreens
                .Select(s => (Screen: s, Shot: ScreenCapture.Capture(s.Bounds.Left, s.Bounds.Top, s.Bounds.Width, s.Bounds.Height)))
                .ToList();

            foreach (var (screen, shot) in shots)
            {
                var b = screen.Bounds;
                Active.Add(new SelectorWindow(shot, b.Left, b.Top, b.Width, b.Height,
                    showHint: screen.DeviceName == cursorScreen.DeviceName));
            }

            foreach (var window in Active) window.ShowOnScreen();

            // Esc ловим глобально, пока идёт выделение: у только что показанного окна фокуса может не быть
            var primary = Active.FirstOrDefault(w => w._showHint) ?? Active[0];
            _escHwnd = new WindowInteropHelper(primary).Handle;
            Native.RegisterHotKey(_escHwnd, EscHotkeyId, Native.MOD_NOREPEAT, 0x1B);
            primary.Activate();
        }
        catch (Exception)
        {
            // не оставляем на экране полупоказанные окна, а ошибку отдаём вызывающему
            foreach (var window in Active.ToArray())
            {
                try { window.Close(); } catch { }
            }
            Active.Clear();
            _options = null;
            throw;
        }
    }

    private SelectorWindow(BitmapSource shot, int x, int y, int width, int height, bool showHint)
    {
        _shot = shot;
        _bx = x; _by = y; _bw = width; _bh = height;
        _showHint = showHint;

        InitializeComponent();
        Shot.Source = shot;
        if (_options?.VideoOnly == true)
            ((TextBlock)HintPill.Child).Text = "Выделите область для записи видео • Esc — отмена";

        // кисть лупы показывает маленький кусочек снимка (21 пиксель в ширину), растянутый на круг
        _loupeBrush = new ImageBrush(shot) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute };
        LoupeView.Fill = _loupeBrush;

        FullRect.Rect = Rect.Empty;
        SelRect.Rect = Rect.Empty;
        SizeChanged += (_, _) => FullRect.Rect = new Rect(0, 0, Root.ActualWidth, Root.ActualHeight);

        // «бегущие муравьи»: штрихи рамки медленно едут по кругу
        Frame.BeginAnimation(Shape.StrokeDashOffsetProperty,
            new DoubleAnimation(0, 6, TimeSpan.FromMilliseconds(600)) { RepeatBehavior = RepeatBehavior.Forever });

        BuildPanel();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook(HwndHook);
    }

    private void ShowOnScreen()
    {
        Show();
        IntPtr hwnd = new WindowInteropHelper(this).Handle;

        // Сначала переносим крошечное окно на нужный монитор: оно примет его масштаб (DPI),
        // и только потом растягиваем на весь монитор. Так WPF не пересчитает размер на лету.
        Native.SetWindowPos(hwnd, IntPtr.Zero, _bx, _by, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        Native.SetWindowPos(hwnd, IntPtr.Zero, _bx, _by, _bw, _bh,
            Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        UpdateLayout();
        FullRect.Rect = new Rect(0, 0, Root.ActualWidth, Root.ActualHeight);

        // затемнение «наплывает», а подсказка появляется чуть позже
        Dim.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        if (_showHint)
        {
            HintPill.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(120) });
        }
    }

    // ------------------------------------------------------------ мышь

    private Point Clamp(Point p) =>
        new(Math.Max(0, Math.Min(Root.ActualWidth, p.X)), Math.Max(0, Math.Min(Root.ActualHeight, p.Y)));

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        var pos = Clamp(e.GetPosition(Root));

        if (_editing)
        {
            if (_busy) return;
            if (_selection.Contains(pos))
            {
                if (_tool != Tool.None) BeginAnnotation(pos);
                return;
            }
            LeaveEditMode();   // клик за пределами выделения: выделяем заново
        }

        _start = pos;
        _dragging = true;
        CaptureMouse();

        HLine.Visibility = Visibility.Collapsed;
        VLine.Visibility = Visibility.Collapsed;
        HintPill.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        var p = Clamp(e.GetPosition(Root));

        if (_editing)
        {
            if (_drawing != null) UpdateAnnotation(p);
            return;
        }

        UpdateLoupe(p);
        if (!_dragging)
        {
            ShowGuides(p);
            return;
        }
        ApplySelection(new Rect(_start, p));
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_editing)
        {
            if (_drawing != null) EndAnnotation();
            return;
        }

        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();

        if (_selection.Width < MinSide || _selection.Height < MinSide)
        {
            ResetSelection();   // случайный клик: начинаем заново
            return;
        }

        // из координат окна (DIP) в пиксели снимка
        double sx = _shot.PixelWidth / Root.ActualWidth;
        double sy = _shot.PixelHeight / Root.ActualHeight;
        int x = Math.Max(0, (int)Math.Round(_selection.X * sx));
        int y = Math.Max(0, (int)Math.Round(_selection.Y * sy));
        int w = Math.Min(_shot.PixelWidth - x, (int)Math.Round(_selection.Width * sx));
        int h = Math.Min(_shot.PixelHeight - y, (int)Math.Round(_selection.Height * sy));
        if (w < 1 || h < 1)
        {
            ResetSelection();
            return;
        }

        if (_options?.VideoOnly == true)
        {
            StartVideo(new Int32Rect(x, y, w, h));
            return;
        }

        // вспышка «как у фотоаппарата» на выделенном участке
        Canvas.SetLeft(Flash, _selection.X);
        Canvas.SetTop(Flash, _selection.Y);
        Flash.Width = _selection.Width;
        Flash.Height = _selection.Height;
        Flash.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 0, TimeSpan.FromMilliseconds(280))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });

        EnterEditMode(new Int32Rect(x, y, w, h));
    }

    private void StartVideo(Int32Rect crop)
    {
        if (_busy || _closing || _options == null) return;
        var record = _options.Record;
        CloseAll();
        record(new System.Drawing.Rectangle(_bx + crop.X, _by + crop.Y, crop.Width, crop.Height));
    }

    private void OnCancel(object sender, MouseButtonEventArgs e) => CloseAll();

    /// <summary>Клики по самой панели не должны начинать выделение или рисование.</summary>
    private void OnPanelMouse(object sender, MouseButtonEventArgs e) => e.Handled = true;

    // ------------------------------------------------------------ рисование выделения

    /// <summary>Лупа: крупно показывает пиксели вокруг курсора и цвет пикселя под ним.</summary>
    private void UpdateLoupe(Point p)
    {
        double sx = _shot.PixelWidth / Root.ActualWidth;
        double sy = _shot.PixelHeight / Root.ActualHeight;
        int px = Math.Clamp((int)(p.X * sx), 0, _shot.PixelWidth - 1);
        int py = Math.Clamp((int)(p.Y * sy), 0, _shot.PixelHeight - 1);

        _loupeBrush.Viewbox = new Rect(px - 10, py - 10, 21, 21);

        var pixel = new byte[4];   // порядок байт в снимке: синий, зелёный, красный, пустой
        _shot.CopyPixels(new Int32Rect(px, py, 1, 1), pixel, 4, 0);
        Swatch.Fill = new SolidColorBrush(Color.FromRgb(pixel[2], pixel[1], pixel[0]));
        LoupeText.Text = $"{px}, {py}   #{pixel[2]:X2}{pixel[1]:X2}{pixel[0]:X2}";

        // справа внизу от курсора, а у краёв экрана переворачиваем в другую сторону
        double left = p.X + 26, top = p.Y + 26;
        if (left + Loupe.Width > Root.ActualWidth - 8) left = p.X - 26 - Loupe.Width;
        if (top + Loupe.Height > Root.ActualHeight - 8) top = p.Y - 26 - Loupe.Height;
        Canvas.SetLeft(Loupe, left);
        Canvas.SetTop(Loupe, top);
        Loupe.Visibility = Visibility.Visible;
    }

    private void ShowGuides(Point p)
    {
        HLine.Visibility = Visibility.Visible;
        VLine.Visibility = Visibility.Visible;
        HLine.X1 = 0; HLine.X2 = Root.ActualWidth; HLine.Y1 = HLine.Y2 = p.Y;
        VLine.Y1 = 0; VLine.Y2 = Root.ActualHeight; VLine.X1 = VLine.X2 = p.X;
    }

    private void ApplySelection(Rect rect)
    {
        _selection = rect;
        SelRect.Rect = rect;   // вырез в затемнении

        Frame.Visibility = Visibility.Visible;
        Canvas.SetLeft(Frame, rect.X);
        Canvas.SetTop(Frame, rect.Y);
        Frame.Width = rect.Width;
        Frame.Height = rect.Height;

        Corners.Visibility = Visibility.Visible;
        Corners.Data = BuildCorners(rect);

        // размер показываем в реальных пикселях экрана, а не в условных единицах WPF
        double sx = _shot.PixelWidth / Root.ActualWidth;
        double sy = _shot.PixelHeight / Root.ActualHeight;
        SizeText.Text = $"{Math.Round(rect.Width * sx)} × {Math.Round(rect.Height * sy)}";
        SizePill.Visibility = Visibility.Visible;
        SizePill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        double pillW = SizePill.DesiredSize.Width, pillH = SizePill.DesiredSize.Height;
        double left = Math.Max(8, Math.Min(rect.X, Root.ActualWidth - pillW - 8));
        double top = rect.Y - pillH - 10;
        if (top < 8) top = rect.Y + 10;   // не помещается сверху, кладём внутрь
        Canvas.SetLeft(SizePill, left);
        Canvas.SetTop(SizePill, top);
    }

    private void ResetSelection()
    {
        _selection = Rect.Empty;
        SelRect.Rect = Rect.Empty;
        Frame.Visibility = Visibility.Collapsed;
        Corners.Visibility = Visibility.Collapsed;
        SizePill.Visibility = Visibility.Collapsed;
    }

    /// <summary>Четыре угловых «скобки» вместо сплошной рамки.</summary>
    private static Geometry BuildCorners(Rect r)
    {
        double a = Math.Min(18, Math.Min(r.Width, r.Height) / 2);
        var geometry = new StreamGeometry();
        using (var c = geometry.Open())
        {
            void Corner(Point from, Point corner, Point to)
            {
                c.BeginFigure(from, false, false);
                c.LineTo(corner, true, true);
                c.LineTo(to, true, true);
            }
            Corner(new Point(r.Left, r.Top + a), r.TopLeft, new Point(r.Left + a, r.Top));
            Corner(new Point(r.Right - a, r.Top), r.TopRight, new Point(r.Right, r.Top + a));
            Corner(new Point(r.Right, r.Bottom - a), r.BottomRight, new Point(r.Right - a, r.Bottom));
            Corner(new Point(r.Left + a, r.Bottom), r.BottomLeft, new Point(r.Left, r.Bottom - a));
        }
        geometry.Freeze();
        return geometry;
    }

    // ------------------------------------------------------------ закрытие

    private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == EscHotkeyId)
        {
            handled = true;
            CloseAll();
        }
        return IntPtr.Zero;
    }

    /// <summary>Снимает глобальный Esc: в режиме правки отмену ловит само окно.</summary>
    private static void ReleaseEscHotkey()
    {
        if (_escHwnd == IntPtr.Zero) return;
        Native.UnregisterHotKey(_escHwnd, EscHotkeyId);
        _escHwnd = IntPtr.Zero;
    }

    /// <summary>Закрывает все окна выделения.</summary>
    internal static void CloseAll()
    {
        if (!IsSelecting) return;
        var windows = Active.ToArray();
        Active.Clear();
        ReleaseEscHotkey();
        _options = null;
        foreach (var window in windows) window.FadeAndClose();
    }

    private void FadeAndClose()
    {
        if (_closing) return;
        _closing = true;
        IsEnabled = false;
        Loupe.Visibility = Visibility.Collapsed;
        HintPill.BeginAnimation(OpacityProperty, null);
        HintPill.Opacity = 0;

        const int durationMs = 180;
        AnnotLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(durationMs)));
        UiLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(durationMs)));

        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(durationMs));
        fade.Completed += (_, _) => Close();
        Layer.BeginAnimation(OpacityProperty, fade);
    }
}
