using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace ScreenFormat;

internal sealed partial class TrayController
{
    private const int VideoHotkeyId = 101;
    private readonly bool _videoKey;
    private readonly Forms.ToolStripMenuItem _region = new("Записать область");
    private readonly Forms.ToolStripMenuItem _full = new("Записать весь экран");
    private readonly Forms.ToolStripMenuItem _stop = new("Остановить запись") { Visible = false };
    private readonly Icon _normalIcon = TrayIcon.Create();
    private readonly Icon _recordIcon = CreateRecordIcon();
    private const int PauseId = 102;
    private readonly Forms.ToolStripMenuItem _sound = new("Звук ПК") { CheckOnClick = true };
    private readonly Forms.ToolStripMenuItem _mic = new("Микрофон") { CheckOnClick = true };
    private readonly Forms.ToolStripMenuItem _pause = new("Пауза") { Visible = false };
    private readonly Icon _pausedIcon = CreateRecordIcon(true);
    private bool _pauseKey;
    private RecordingSession? _recording;
    private bool _quitAfterVideo;

    private static Icon CreateRecordIcon(bool paused = false)
    {
        using var bitmap = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.FillEllipse(Brushes.White, 1, 1, 30, 30);
        g.FillEllipse(paused ? Brushes.DarkOrange : Brushes.Crimson, 3, 3, 26, 26);
        if (paused)
        {
            g.FillRectangle(Brushes.White, 10, 9, 4, 14);
            g.FillRectangle(Brushes.White, 18, 9, 4, 14);
        }
        else g.FillRectangle(Brushes.White, 11, 11, 10, 10);
        var handle = bitmap.GetHicon();
        try { using var icon = Icon.FromHandle(handle); return (Icon)icon.Clone(); }
        finally { Native.DestroyIcon(handle); }
    }

    private void ConfigureVideoMenu()
    {
        if (_videoKey) _region.Text += " (Ctrl+Alt+R)";
        _region.Click += (_, _) => _ = StartSelectionAsync(260, true);
        _sound.Click += (_, _) => { _settings.SystemAudio = _sound.Checked; _settings.Save(); };
        _mic.Click += (_, _) => { _settings.Microphone = _mic.Checked; _settings.Save(); };
        _pause.Click += (_, _) => TogglePause();
        _stop.Click += (_, _) => StopVideo();
        var monitors = Forms.Screen.AllScreens;
        if (monitors.Length == 1)
            _full.Click += (_, _) => _ = RecordAsync(Forms.Screen.PrimaryScreen!.Bounds);
        else
        {
            _full.DropDownOpening += (_, _) =>
            {
                _full.DropDownItems.Clear();
                int index = 0;
                foreach (var screen in Forms.Screen.AllScreens)
                {
                    var b = screen.Bounds;
                    string label = $"Монитор {++index} • {b.Width} × {b.Height}" + (screen.Primary ? " (основной)" : "");
                    _full.DropDownItems.Add(label, null, (_, _) => _ = RecordAsync(b));
                }
            };
        }
    }

    private void TogglePause()
    {
        if (_recording == null || _recording.Token.IsCancellationRequested) return;
        _recording.Toggle();
        UpdateVideoStatus();
    }

    private void UpdateVideoStatus()
    {
        if (_recording == null || _recording.Token.IsCancellationRequested) return;
        bool paused = _recording.Paused;
        _tray.Icon = paused ? _pausedIcon : _recordIcon;
        _tray.Text = $"ScreenFormat • {(paused ? "Пауза" : "Запись")} {_recording.Elapsed:hh\\:mm\\:ss}";
        _pause.Text = (paused ? "Продолжить" : "Пауза") + (_pauseKey ? " (Ctrl+Alt+P)" : "");
    }

    private void StopVideo()
    {
        _recording?.Cancel();
        _pause.Enabled = _stop.Enabled = false;
        _stop.Text = "Сохранение видео…";
    }

    private async Task RecordAsync(Rectangle area)
    {
        if (_recording != null || _selecting || SelectorWindow.IsSelecting) return;
        using var stop = new RecordingSession(_settings.SystemAudio, _settings.Microphone);
        _recording = stop;
        _region.Visible = _full.Visible = _sound.Visible = _mic.Visible = false;
        _pause.Visible = _pause.Enabled = _stop.Visible = _stop.Enabled = true;
        _pauseKey = Native.RegisterHotKey(_sink.Handle, PauseId,
            Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, 0x50);
        _stop.Text = "Остановить запись" + (_videoKey ? " (Ctrl+Alt+R)" : "");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => UpdateVideoStatus();
        UpdateVideoStatus();
        try
        {
            if (_popup.IsVisible) _popup.HideNow();
            await Task.Delay(350, stop.Token);
            timer.Start();
            string folder = _settings.ResolveFolder();
            string file = await Task.Run(() => VideoRecorder.RecordAsync(area, folder, stop));
            if (stop.Warning != null) _tray.ShowBalloonTip(6500, "Видео сохранено", stop.Warning, Forms.ToolTipIcon.Warning);
            else _tray.ShowBalloonTip(4500, "Видео сохранено", Path.GetFileName(file), Forms.ToolTipIcon.Info);
        }
        catch (OperationCanceledException) when (stop.Token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            _tray.ShowBalloonTip(6000, "Ошибка записи видео", ex.Message, Forms.ToolTipIcon.Error);
        }
        finally
        {
            timer.Stop();
            if (_pauseKey) Native.UnregisterHotKey(_sink.Handle, PauseId);
            _recording = null;
            _tray.Icon = _normalIcon;
            _tray.Text = "ScreenFormat";
            _region.Visible = _full.Visible = _sound.Visible = _mic.Visible = true;
            _pause.Visible = _stop.Visible = false;
            if (_quitAfterVideo) _app.Shutdown();
        }
    }
}
