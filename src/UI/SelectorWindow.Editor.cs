using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ScreenFormat;

/// <summary>Вторая половина окна выделения: панель у рамки, мини-редактор, сохранение, закрепление, текст.</summary>
public partial class SelectorWindow
{
    private enum Tool { None, Arrow, Rect, Text, Blur }

    private sealed class Chip
    {
        public string Ext = "";
        public TextBlock Size = null!;
    }

    private const int PixelBlock = 12;   // размер «пикселей» при размытии

    private static readonly (string Label, string Ext)[] FormatList =
    {
        ("PNG", "png"), ("JPG", "jpg"), ("WEBP", "webp"), ("BMP", "bmp"),
    };

    private static readonly Color[] Palette =
    {
        Color.FromRgb(0xFF, 0x4D, 0x4F),   // красный
        Color.FromRgb(0xFF, 0xD4, 0x3B),   // жёлтый
        Color.FromRgb(0x4A, 0xDE, 0x80),   // зелёный
        Color.FromRgb(0x4D, 0xA3, 0xFF),   // синий
        Color.FromRgb(0xFF, 0xFF, 0xFF),   // белый
    };

    private readonly List<ToggleButton> _toolButtons = new();
    private readonly List<(Color Color, Ellipse Ring)> _swatches = new();
    private readonly List<Chip> _chips = new();
    private readonly List<UIElement> _annots = new();        // всё, что нарисовано, по порядку (для отмены)
    private readonly DispatcherTimer _sizeTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private bool _editing;
    private bool _busy;
    private Tool _tool = Tool.None;
    private Color _color = Palette[0];
    private Int32Rect _cropPx;
    private BitmapSource? _cropped;
    private BitmapSource? _pixelSource;
    private Shape? _drawing;
    private Point _drawStart, _drawEnd;
    private TextBox? _activeText;
    private int _sizeToken;

    // ------------------------------------------------------------ панель

    private void BuildPanel()
    {
        AddTool(Tool.Arrow, "M 4,19 L 19,4 M 9,4 L 19,4 L 19,14", "Стрелка (A)");
        AddTool(Tool.Rect, "M 4.5,6.5 H 19.5 V 17.5 H 4.5 Z", "Рамка (R)");
        AddTool(Tool.Text, "M 5,6 H 19 M 12,6 V 19", "Текст (T)");
        AddTool(Tool.Blur,
            "M 5,5 h5 v5 h-5 z M 14,5 h5 v5 h-5 z M 9.5,10 h5 v5 h-5 z M 5,15 h5 v4 h-5 z M 14,15 h5 v4 h-5 z",
            "Размытие (B)", filled: true);

        ToolsRow.Children.Add(Separator());
        foreach (var color in Palette) ToolsRow.Children.Add(MakeSwatch(color));
        ToolsRow.Children.Add(Separator());

        var undo = new Button
        {
            Style = (Style)FindResource("IconBtn"),
            Content = MakeIcon("M 6,10 H 14 A 4,4 0 0 1 14,18 H 8 M 6,10 L 9.5,6.5 M 6,10 L 9.5,13.5"),
            ToolTip = "Отменить (Ctrl+Z)",
        };
        undo.Click += (_, _) => Undo();
        ToolsRow.Children.Add(undo);

        VideoButton.Click += (_, _) => StartVideo(_cropPx);
        var settings = _options!.AudioSettings;
        SystemCheck.IsChecked = settings.SystemAudio;
        MicCheck.IsChecked = settings.Microphone;
        void SaveAudio(object sender, RoutedEventArgs e)
        {
            settings.SystemAudio = SystemCheck.IsChecked == true;
            settings.Microphone = MicCheck.IsChecked == true;
            settings.Save();
        }
        SystemCheck.Click += SaveAudio;
        MicCheck.Click += SaveAudio;

        CloseButton.Content = MakeIcon("M 6,6 L 18,18 M 18,6 L 6,18");
        CloseButton.Click += (_, _) => CloseAll();

        string last = _options?.GetLastFormat() ?? "png";
        for (int i = 0; i < FormatList.Length; i++)
        {
            var (label, ext) = FormatList[i];
            FormatsRow.Children.Add(MakeChip(i, label, ext, ext == last));
        }

        AddAction("Копировать", "Скопировать картинку (Ctrl+C)", CopyOnly);
        AddAction("Закрепить", "Закрепить поверх экрана (P)", PinIt);
        AddAction("Текст", "Распознать текст и скопировать (O)", Ocr);

        _sizeTimer.Tick += (_, _) =>
        {
            _sizeTimer.Stop();
            RefreshSizes();
        };
        SetSwatchRing(_color);
    }

    private static Path MakeIcon(string data, bool filled = false)
    {
        var brush = new SolidColorBrush(Color.FromRgb(0xEE, 0xF1, 0xF6));
        return new Path
        {
            Data = Geometry.Parse(data),
            Stroke = brush,
            Fill = filled ? brush : null,
            StrokeThickness = filled ? 0.6 : 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 24,
            Height = 24,
        };
    }

    private static Rectangle Separator() => new()
    {
        Width = 1,
        Height = 20,
        Fill = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)),
        Margin = new Thickness(5, 0, 7, 0),
    };

    private void AddTool(Tool tool, string icon, string tip, bool filled = false)
    {
        var button = new ToggleButton
        {
            Style = (Style)FindResource("ToolToggle"),
            Content = MakeIcon(icon, filled),
            ToolTip = tip,
            Tag = tool,
        };
        button.Click += (_, _) => SelectTool(button.IsChecked == true ? tool : Tool.None);
        _toolButtons.Add(button);
        ToolsRow.Children.Add(button);
    }

    private void SelectTool(Tool tool)
    {
        CommitActiveText();
        _tool = tool;
        foreach (var button in _toolButtons) button.IsChecked = (Tool)button.Tag == tool;
    }

    private void ToggleTool(Tool tool) => SelectTool(_tool == tool ? Tool.None : tool);

    private Button MakeSwatch(Color color)
    {
        var ring = new Ellipse
        {
            Width = 24,
            Height = 24,
            Stroke = new SolidColorBrush(Color.FromRgb(0xEE, 0xF1, 0xF6)),
            StrokeThickness = 2,
            Opacity = 0,
        };
        var dot = new Ellipse { Width = 16, Height = 16, Fill = new SolidColorBrush(color) };
        var grid = new Grid { Width = 26, Height = 26 };
        grid.Children.Add(ring);
        grid.Children.Add(dot);

        var button = new Button { Style = (Style)FindResource("IconBtn"), Width = 28, Content = grid };
        button.Click += (_, _) =>
        {
            _color = color;
            SetSwatchRing(color);
        };
        _swatches.Add((color, ring));
        return button;
    }

    private void SetSwatchRing(Color color)
    {
        foreach (var (c, ring) in _swatches) ring.Opacity = c == color ? 1 : 0;
    }

    private Button MakeChip(int index, string label, string ext, bool primary)
    {
        var size = new TextBlock
        {
            Text = "…",
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromArgb(0xB4, 0xEE, 0xF1, 0xF6)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 1, 0, 0),
        };
        var texts = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xEE, 0xF1, 0xF6)),
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        texts.Children.Add(size);

        // маленькая «клавиша» в углу: подсказка, какую цифру нажать
        var badge = new Border
        {
            Width = 17,
            Height = 17,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromArgb(0x1C, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 5, 5, 0),
            Child = new TextBlock
            {
                Text = (index + 1).ToString(),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(0xB4, 0xEE, 0xF1, 0xF6)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var layout = new Grid();
        layout.Children.Add(texts);
        layout.Children.Add(badge);

        var button = new Button
        {
            Style = (Style)FindResource(primary ? "ChipPrimary" : "Chip"),
            Content = layout,
            ToolTip = $"Сохранить как {label}",
        };
        button.Click += (_, _) => SaveAs(ext);
        _chips.Add(new Chip { Ext = ext, Size = size });
        return button;
    }

    private void AddAction(string text, string tip, Action action)
    {
        var button = new Button { Style = (Style)FindResource("Ghost"), Content = text, ToolTip = tip };
        button.Click += (_, _) => action();
        ActionsRow.Children.Add(button);
    }

    private void SetStatus(string text) => StatusText.Text = text;

    // ------------------------------------------------------------ вход и выход из режима правки

    private void EnterEditMode(Int32Rect px)
    {
        _editing = true;
        _cropPx = px;
        _cropped = new CroppedBitmap(_shot, px);
        _cropped.Freeze();

        // окна остальных мониторов больше не нужны
        foreach (var other in Active.ToArray())
        {
            if (ReferenceEquals(other, this)) continue;
            Active.Remove(other);
            other.FadeAndClose();
        }
        ReleaseEscHotkey();   // дальше Esc ловит само окно, а не вся система

        Loupe.Visibility = Visibility.Collapsed;
        HLine.Visibility = Visibility.Collapsed;
        VLine.Visibility = Visibility.Collapsed;
        SizePill.Visibility = Visibility.Collapsed;
        SetStatus(SizeText.Text);   // размер выделения теперь показывается в панели

        AnnotLayer.Clip = new RectangleGeometry(_selection);   // рисовать можно только внутри выделения
        SelectTool(Tool.None);

        PositionPanel();
        RefreshSizes();
        Activate();
    }

    private void LeaveEditMode()
    {
        _sizeToken++;
        _sizeTimer.Stop();
        _activeText = null;
        foreach (var element in _annots) AnnotLayer.Children.Remove(element);
        AnnotLayer.Children.Clear();
        _annots.Clear();
        _drawing = null;

        EditPanel.BeginAnimation(OpacityProperty, null);
        EditPanel.Opacity = 0;
        EditPanel.Visibility = Visibility.Collapsed;
        SelectTool(Tool.None);
        SetStatus("");

        _editing = false;
        _busy = false;
        ResetSelection();
    }

    private void PositionPanel()
    {
        EditPanel.Visibility = Visibility.Visible;
        EditPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = EditPanel.Width;
        double height = EditPanel.DesiredSize.Height;

        double left = Math.Max(8, Math.Min(_selection.X, Root.ActualWidth - width - 8));
        double top = _selection.Bottom + 12;                       // сначала пробуем под рамкой
        if (top + height > Root.ActualHeight - 8)
        {
            top = _selection.Y - height - 12;                      // не влезло: над рамкой
            if (top < 8) top = Math.Max(8, _selection.Bottom - height - 12);   // нигде нет места: внутри
        }
        Canvas.SetLeft(EditPanel, left);
        Canvas.SetTop(EditPanel, top);

        EditPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        PanelShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    // ------------------------------------------------------------ пометки

    private void BeginAnnotation(Point pos)
    {
        CommitActiveText();
        var brush = new SolidColorBrush(_color);

        switch (_tool)
        {
            case Tool.Text:
                StartText(pos);
                return;
            case Tool.Arrow:
                _drawing = new Path
                {
                    Stroke = brush,
                    Fill = brush,
                    StrokeThickness = 4,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                };
                break;
            case Tool.Rect:
                _drawing = new Rectangle { Stroke = brush, StrokeThickness = 3, RadiusX = 4, RadiusY = 4 };
                break;
            case Tool.Blur:
                _pixelSource ??= MakePixelSource();
                _drawing = new Rectangle
                {
                    Fill = new ImageBrush(_pixelSource)
                    {
                        Stretch = Stretch.Fill,
                        ViewboxUnits = BrushMappingMode.Absolute,
                        Viewbox = new Rect(0, 0, 1, 1),
                    },
                };
                RenderOptions.SetBitmapScalingMode(_drawing, BitmapScalingMode.NearestNeighbor);   // чёткие квадраты
                break;
            default:
                return;
        }

        _drawing.IsHitTestVisible = false;
        _drawStart = pos;
        _drawEnd = pos;
        AnnotLayer.Children.Add(_drawing);
        CaptureMouse();
    }

    private void UpdateAnnotation(Point p)
    {
        if (_drawing == null) return;

        // не выходим за границы выделения
        p = new Point(
            Math.Max(_selection.Left, Math.Min(_selection.Right, p.X)),
            Math.Max(_selection.Top, Math.Min(_selection.Bottom, p.Y)));
        _drawEnd = p;

        if (_drawing is Path arrow)
        {
            arrow.Data = ArrowGeometry(_drawStart, p);
            return;
        }

        var rect = new Rect(_drawStart, p);
        Canvas.SetLeft(_drawing, rect.X);
        Canvas.SetTop(_drawing, rect.Y);
        _drawing.Width = rect.Width;
        _drawing.Height = rect.Height;

        if (_drawing.Fill is ImageBrush brush)
        {
            // показываем кусочек уменьшенного снимка ровно под этим прямоугольником
            double sx = _shot.PixelWidth / Root.ActualWidth / PixelBlock;
            double sy = _shot.PixelHeight / Root.ActualHeight / PixelBlock;
            brush.Viewbox = new Rect(rect.X * sx, rect.Y * sy, Math.Max(0.01, rect.Width * sx), Math.Max(0.01, rect.Height * sy));
        }
    }

    private void EndAnnotation()
    {
        ReleaseMouseCapture();
        var shape = _drawing;
        _drawing = null;
        if (shape == null) return;

        bool tooSmall = shape is Path
            ? (_drawEnd - _drawStart).Length < 8
            : double.IsNaN(shape.Width) || double.IsNaN(shape.Height) || shape.Width < 6 || shape.Height < 6;
        if (tooSmall)
        {
            AnnotLayer.Children.Remove(shape);
            return;
        }

        _annots.Add(shape);
        ScheduleSizeRefresh();
    }

    /// <summary>Стрелка: линия и треугольный наконечник на конце.</summary>
    private static Geometry ArrowGeometry(Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        var geometry = new StreamGeometry();
        if (length < 1) return geometry;

        double ux = dx / length, uy = dy / length;      // единичный вектор вдоль стрелки
        double head = Math.Min(22, length * 0.7);       // длина наконечника
        double baseX = b.X - ux * head, baseY = b.Y - uy * head;
        double wing = head * 0.45;                      // половина ширины наконечника

        using (var c = geometry.Open())
        {
            c.BeginFigure(a, false, false);
            c.LineTo(new Point(baseX, baseY), true, false);

            c.BeginFigure(b, true, true);
            c.LineTo(new Point(baseX - uy * wing, baseY + ux * wing), true, false);
            c.LineTo(new Point(baseX + uy * wing, baseY - ux * wing), true, false);
        }
        geometry.Freeze();
        return geometry;
    }

    /// <summary>Уменьшенная копия снимка. Растянутая назад без сглаживания, она даёт эффект «квадратиков».</summary>
    private BitmapSource MakePixelSource()
    {
        var small = new TransformedBitmap(_shot, new ScaleTransform(1.0 / PixelBlock, 1.0 / PixelBlock));
        small.Freeze();
        return small;
    }

    private void StartText(Point pos)
    {
        var brush = new SolidColorBrush(_color);
        var box = new TextBox
        {
            MinWidth = 60,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = brush,
            CaretBrush = brush,
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0, 0, 0)),
            BorderBrush = brush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 2, 4, 2),
            AcceptsReturn = false,
        };
        Canvas.SetLeft(box, pos.X);
        Canvas.SetTop(box, pos.Y);
        AnnotLayer.Children.Add(box);
        _activeText = box;

        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter || e.Key == Key.Escape)
            {
                e.Handled = true;
                CommitActiveText();
            }
        };
        box.LostKeyboardFocus += (_, _) => CommitActiveText();
        Dispatcher.InvokeAsync(() =>
        {
            box.Focus();
            Keyboard.Focus(box);
        }, DispatcherPriority.Input);
    }

    /// <summary>Превращает набираемый текст в обычную надпись (или убирает, если пусто).</summary>
    private void CommitActiveText()
    {
        var box = _activeText;
        if (box == null) return;
        _activeText = null;

        int index = AnnotLayer.Children.IndexOf(box);
        if (index < 0) return;

        if (string.IsNullOrWhiteSpace(box.Text))
        {
            AnnotLayer.Children.RemoveAt(index);
            return;
        }

        var label = new TextBlock
        {
            Text = box.Text,
            FontSize = box.FontSize,
            FontWeight = box.FontWeight,
            Foreground = box.Foreground,
            Background = new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)),   // подложка, чтобы читалось на любом фоне
            Padding = new Thickness(5, 3, 5, 3),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(label, Canvas.GetLeft(box));
        Canvas.SetTop(label, Canvas.GetTop(box));
        AnnotLayer.Children.RemoveAt(index);
        AnnotLayer.Children.Insert(index, label);
        _annots.Add(label);
        ScheduleSizeRefresh();
    }

    private void Undo()
    {
        if (_activeText != null)
        {
            AnnotLayer.Children.Remove(_activeText);   // набираемый текст просто отменяем
            _activeText = null;
            return;
        }
        if (_annots.Count == 0) return;

        var last = _annots[^1];
        _annots.RemoveAt(_annots.Count - 1);
        AnnotLayer.Children.Remove(last);
        ScheduleSizeRefresh();
    }

    // ------------------------------------------------------------ готовая картинка и размеры файлов

    /// <summary>Вырезанная область вместе с пометками, в реальных пикселях.</summary>
    private BitmapSource RenderComposite()
    {
        CommitActiveText();
        var crop = _cropped!;
        if (_annots.Count == 0) return crop;

        double sx = _shot.PixelWidth / Root.ActualWidth;
        double sy = _shot.PixelHeight / Root.ActualHeight;
        double layerW = Root.ActualWidth, layerH = Root.ActualHeight;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(crop, new Rect(0, 0, crop.PixelWidth, crop.PixelHeight));
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, crop.PixelWidth, crop.PixelHeight)));
            dc.PushTransform(new ScaleTransform(sx, sy));                            // из условных единиц в пиксели
            dc.PushTransform(new TranslateTransform(-_cropPx.X / sx, -_cropPx.Y / sy)); // начало координат в угол выделения
            var brush = new VisualBrush(AnnotLayer)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, layerW, layerH),
                Stretch = Stretch.Fill,
            };
            dc.DrawRectangle(brush, null, new Rect(0, 0, layerW, layerH));
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }

        var result = new RenderTargetBitmap(crop.PixelWidth, crop.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return result;
    }

    private void ScheduleSizeRefresh()
    {
        _sizeToken++;
        foreach (var chip in _chips) chip.Size.Text = "…";
        _sizeTimer.Stop();
        _sizeTimer.Start();   // пересчёт через 0,4 с после последнего изменения, а не на каждое движение
    }

    private void RefreshSizes()
    {
        int token = ++_sizeToken;
        BitmapSource image;
        try { image = RenderComposite(); }
        catch (Exception) { return; }

        foreach (var chip in _chips)
        {
            chip.Size.Text = "…";
            _ = MeasureAsync(chip, image, token);
        }
    }

    private async Task MeasureAsync(Chip chip, BitmapSource image, int token)
    {
        try
        {
            long bytes = await Task.Run(() => FormatSizes.Measure(image, chip.Ext));
            if (token == _sizeToken) chip.Size.Text = FormatSizes.Format(bytes);
        }
        catch (Exception)
        {
            if (token == _sizeToken) chip.Size.Text = "?";
        }
    }

    // ------------------------------------------------------------ действия

    private async void SaveAs(string ext)
    {
        if (_busy || !_editing) return;
        var options = _options;
        if (options == null) return;

        BitmapSource image;
        try { image = RenderComposite(); }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            SetStatus("Ошибка: " + ex.Message);
            return;
        }

        _busy = true;
        SetStatus("Сохраняю…");
        string folder = options.GetFolder();
        try
        {
            // кодирование идёт в фоне, окно не зависает
            string path = await Task.Run(() => ImageSaver.Save(image, folder, ext));
            options.SetLastFormat(ext);
            options.CopyImage(image);
            SetStatus("Сохранено: " + System.IO.Path.GetFileName(path));
            await Task.Delay(900);
            CloseAll();
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            SetStatus("Ошибка: " + ex.Message);
            _busy = false;
        }
    }

    private async void CopyOnly()
    {
        if (_busy || !_editing) return;
        var options = _options;
        if (options == null) return;

        try
        {
            options.CopyImage(RenderComposite());
            SetStatus("Скопировано");
            _busy = true;
            await Task.Delay(500);
            CloseAll();
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            SetStatus("Ошибка: " + ex.Message);
            _busy = false;
        }
    }

    private void PinIt()
    {
        if (_busy || !_editing) return;
        try
        {
            var image = RenderComposite();
            PinWindow.Pin(image, _bx + _cropPx.X, _by + _cropPx.Y);   // ровно на то место, где была область
            CloseAll();
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            SetStatus("Ошибка: " + ex.Message);
        }
    }

    private async void Ocr()
    {
        if (_busy || !_editing || _cropped == null) return;
        var options = _options;
        if (options == null) return;

        CommitActiveText();
        _busy = true;
        SetStatus("Распознаю текст…");
        var source = _cropped;   // распознаём исходную картинку, без стрелок и размытия
        try
        {
            string text = (await Task.Run(() => TextRecognizer.RecognizeAsync(source))).Trim();
            if (text.Length == 0)
            {
                SetStatus("Текст не найден");
                _busy = false;
                return;
            }
            options.CopyText(text);
            SetStatus($"Текст скопирован ({text.Length} симв.)");
            await Task.Delay(1200);
            CloseAll();
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            SetStatus("Ошибка: " + ex.Message);
            _busy = false;
        }
    }

    // ------------------------------------------------------------ клавиши

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;   // идёт набор текста, клавиши не трогаем

        if (!_editing)
        {
            if (e.Key == Key.Escape) CloseAll();
            return;
        }

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        switch (e.Key)
        {
            case Key.Escape: CloseAll(); break;
            case Key.D1: case Key.NumPad1: SaveAs("png"); break;
            case Key.D2: case Key.NumPad2: SaveAs("jpg"); break;
            case Key.D3: case Key.NumPad3: SaveAs("webp"); break;
            case Key.D4: case Key.NumPad4: SaveAs("bmp"); break;
            case Key.Enter: SaveAs(_options?.GetLastFormat() ?? "png"); break;
            case Key.Z when ctrl: Undo(); break;
            case Key.C when ctrl: CopyOnly(); break;
            case Key.A: ToggleTool(Tool.Arrow); break;
            case Key.R: ToggleTool(Tool.Rect); break;
            case Key.T: ToggleTool(Tool.Text); break;
            case Key.B: ToggleTool(Tool.Blur); break;
            case Key.V: StartVideo(_cropPx); break;
            case Key.P: PinIt(); break;
            case Key.O: Ocr(); break;
        }
    }
}
