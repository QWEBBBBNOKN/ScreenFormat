using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace ScreenFormat;

internal sealed partial class TrayController : IDisposable
{
    private const int ScreenshotHotkeyId = 100;
    private const uint ScreenshotKey = 0x53;

    private readonly Application _app;
    private readonly Settings _settings = Settings.Load();
    private readonly PopupWindow _popup;
    private readonly DispatcherTimer _debounce;
    private readonly HwndSource _sink;
    private readonly Forms.NotifyIcon _tray;
    private readonly ShortcutHook _shortcutHook;
    private bool _enabled = true;
    private bool _selecting;
    private uint _ownClipboardSequence;

    public TrayController(Application app)
    {
        _app = app;
        _popup = new PopupWindow(_settings.ResolveFolder);

        // Окно HWND_MESSAGE принимает уведомления буфера обмена и горячих клавиш.
        _sink = new HwndSource(new HwndSourceParameters("ScreenFormatSink") { ParentWindow = new IntPtr(-3) });
        _sink.AddHook(WndProc);
        Native.AddClipboardFormatListener(_sink.Handle);

        bool hotkeyOk = Native.RegisterHotKey(_sink.Handle, ScreenshotHotkeyId,
            Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, ScreenshotKey);

        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _debounce.Tick += OnClipboardSettled;

        _shortcutHook = new ShortcutHook(() => _ = StartSelectionAsync(0))
        {
            WinShiftS = _settings.ReplaceSystemShortcut,
            PrintScreen = _settings.ReplacePrintScreen,
        };
        bool hookOk = !_shortcutHook.Active || _shortcutHook.Install();

        _videoKey = Native.RegisterHotKey(_sink.Handle, VideoHotkeyId,
            Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, 0x52);
        _tray = BuildTray();
        if (!hotkeyOk)
        {
            _tray.ShowBalloonTip(4000, "ScreenFormat",
                "Сочетание Ctrl+Alt+S занято другой программой. Свой выбор области доступен из меню в трее.",
                Forms.ToolTipIcon.Warning);
        }
        else if (!hookOk)
        {
            _tray.ShowBalloonTip(4000, "ScreenFormat",
                "Не удалось перехватить Win+Shift+S. Работает Ctrl+Alt+S и меню в трее.",
                Forms.ToolTipIcon.Warning);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_CLIPBOARDUPDATE)
        {
            _debounce.Stop();  // Одна операция копирования может вызвать несколько уведомлений.
            _debounce.Start();
        }
        else if (msg == Native.WM_HOTKEY && wParam.ToInt32() == ScreenshotHotkeyId)
        {
            handled = true;
            _ = StartSelectionAsync(0);
        }
        else if (msg == Native.WM_HOTKEY && wParam.ToInt32() == VideoHotkeyId)
        {
            handled = true;
            if (_recording != null) StopVideo();
            else _ = StartSelectionAsync(0, true);
        }
        else if (msg == Native.WM_HOTKEY && wParam.ToInt32() == PauseId)
        {
            handled = true;
            TogglePause();
        }
        return IntPtr.Zero;
    }

    private void OnClipboardSettled(object? sender, EventArgs e)
    {
        _debounce.Stop();
        if (_recording != null || !_enabled || _selecting || SelectorWindow.IsSelecting) return;
        if (_ownClipboardSequence != 0 && Native.GetClipboardSequenceNumber() == _ownClipboardSequence) return;

        var image = ClipboardImage.TryRead();
        if (image != null) _popup.ShowFor(image);
    }

    private async Task StartSelectionAsync(int delayMs, bool videoOnly = false)
    {
        if (_recording != null || _selecting || SelectorWindow.IsSelecting) return;
        _selecting = true;
        try
        {
            _debounce.Stop();
            if (_popup.IsVisible)
            {
                _popup.HideNow();
                delayMs = Math.Max(delayMs, 130);
            }
            if (delayMs > 0) await Task.Delay(delayMs);

            SelectorWindow.Begin(BuildSelectorOptions(videoOnly));
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            _tray.ShowBalloonTip(6000, "ScreenFormat", "Не удалось запустить выделение: " + ex.Message, Forms.ToolTipIcon.Error);
        }
        finally
        {
            _selecting = false;
        }
    }

    private SelectorOptions BuildSelectorOptions(bool videoOnly) => new(
        _settings.ResolveFolder,
        () => _settings.LastFormat,
        ext =>
        {
            _settings.LastFormat = ext;
            _settings.Save();
        },
        CopyImageToClipboard,
        CopyTextToClipboard,
        area => _ = RecordAsync(area),
        videoOnly, _settings);

    private void CopyImageToClipboard(BitmapSource image)
    {
        Clipboard.SetImage(image);
        _ownClipboardSequence = Native.GetClipboardSequenceNumber();
    }

    private static void CopyTextToClipboard(string text) => Clipboard.SetText(text);

    private Forms.NotifyIcon BuildTray()
    {
        var shoot = new Forms.ToolStripMenuItem("Сделать скриншот (Ctrl+Alt+S)");
        shoot.Click += (_, _) => _ = StartSelectionAsync(260);

        var replace = new Forms.ToolStripMenuItem("Свой выделитель вместо Win+Shift+S")
        {
            CheckOnClick = true,
            Checked = _settings.ReplaceSystemShortcut,
        };
        replace.CheckedChanged += (_, _) =>
        {
            _settings.ReplaceSystemShortcut = replace.Checked;
            _settings.Save();
            _shortcutHook.WinShiftS = replace.Checked;
            UpdateHook();
        };

        var printScreen = new Forms.ToolStripMenuItem("Свой выделитель вместо PrtScn")
        {
            CheckOnClick = true,
            Checked = _settings.ReplacePrintScreen,
        };
        printScreen.CheckedChanged += (_, _) =>
        {
            _settings.ReplacePrintScreen = printScreen.Checked;
            _settings.Save();
            _shortcutHook.PrintScreen = printScreen.Checked;
            UpdateHook();
        };

        var enabled = new Forms.ToolStripMenuItem("Окно формата для картинок из буфера") { CheckOnClick = true, Checked = true };
        enabled.CheckedChanged += (_, _) => _enabled = enabled.Checked;

        var autostart = new Forms.ToolStripMenuItem("Запускать вместе с Windows");
        try { autostart.Checked = Autostart.IsEnabled(); }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            autostart.Enabled = false;
        }
        autostart.Click += (_, _) => RunTrayAction("Не удалось изменить автозапуск", () =>
        {
            Autostart.Set(!autostart.Checked);
            autostart.Checked = !autostart.Checked;
        });

        var chooseFolder = new Forms.ToolStripMenuItem("Папка сохранения…");
        chooseFolder.Click += (_, _) => RunTrayAction("Не удалось выбрать папку", ChooseFolder);

        var openFolder = new Forms.ToolStripMenuItem("Открыть папку сохранения");
        openFolder.Click += (_, _) => RunTrayAction("Не удалось открыть папку", OpenFolder);

        var quit = new Forms.ToolStripMenuItem("Выход");
        quit.Click += (_, _) =>
        {
            if (_recording == null) _app.Shutdown();
            else { _quitAfterVideo = true; StopVideo(); }
        };
        ConfigureVideoMenu();

        var menu = new Forms.ContextMenuStrip();
        menu.Items.AddRange(new Forms.ToolStripItem[]
        {
            shoot, _region, _full, _sound, _mic, _pause, _stop, new Forms.ToolStripSeparator(),
            replace, printScreen, enabled, autostart, chooseFolder, openFolder,
            new Forms.ToolStripSeparator(), quit,
        });

        menu.Opening += (_, _) =>
        {
            shoot.Enabled = chooseFolder.Enabled = _recording == null;
            _sound.Checked = _settings.SystemAudio;
            _mic.Checked = _settings.Microphone;
        };
        return new Forms.NotifyIcon
        {
            Icon = _normalIcon,
            Text = "ScreenFormat",
            ContextMenuStrip = menu,
            Visible = true,
        };
    }

    private void UpdateHook()
    {
        if (_shortcutHook.Active) _shortcutHook.Install();
        else _shortcutHook.Uninstall();
    }

    private void RunTrayAction(string message, Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            _tray.ShowBalloonTip(6000, message, ex.Message, Forms.ToolTipIcon.Error);
        }
    }

    private void ChooseFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Папка для скриншотов и видео" };
        string current = _settings.ResolveFolder();
        if (Directory.Exists(current)) dialog.InitialDirectory = current;

        if (dialog.ShowDialog() == true)
        {
            _settings.Folder = dialog.FolderName;
            _settings.Save();
        }
    }

    private void OpenFolder()
    {
        string folder = _settings.ResolveFolder();
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    public void Dispose()
    {
        _debounce.Stop();
        _shortcutHook.Dispose();
        Native.UnregisterHotKey(_sink.Handle, ScreenshotHotkeyId);
        if (_videoKey) Native.UnregisterHotKey(_sink.Handle, VideoHotkeyId);
        Native.RemoveClipboardFormatListener(_sink.Handle);
        _sink.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _normalIcon.Dispose();
        _recordIcon.Dispose();
        _pausedIcon.Dispose();
    }
}
