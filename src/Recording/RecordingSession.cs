using System;
using System.Diagnostics;
using System.Threading;

namespace ScreenFormat;

internal sealed class RecordingSession : IDisposable
{
    private readonly Stopwatch _clock = new();
    private readonly object _sync = new();
    private readonly CancellationTokenSource _stop = new();
    private bool _started, _paused;
    private int _generation;
    public int Generation { get { lock (_sync) return _generation; } }
    public string? Warning;
    public bool SystemAudio { get; }
    public bool Microphone { get; }
    public CancellationToken Token => _stop.Token;
    public bool Paused { get { lock (_sync) return _paused; } }
    public TimeSpan Elapsed { get { lock (_sync) return _clock.Elapsed; } }

    public RecordingSession(bool systemAudio, bool microphone)
    {
        SystemAudio = systemAudio;
        Microphone = microphone;
    }

    public void Toggle()
    {
        lock (_sync)
        {
            _paused = !_paused;
            _generation++;
            if (_paused) _clock.Stop();
            else if (_started) _clock.Start();
            Monitor.PulseAll(_sync);
        }
    }

    public void Cancel()
    {
        _stop.Cancel();
        lock (_sync) { _clock.Stop(); Monitor.PulseAll(_sync); }
    }

    public bool WaitUntil(TimeSpan target)
    {
        lock (_sync)
        {
            while (!_stop.IsCancellationRequested)
            {
                if (_paused) { Monitor.Wait(_sync); continue; }
                if (!_started) { _started = true; _clock.Start(); }
                var wait = target - _clock.Elapsed;
                if (wait <= TimeSpan.Zero) return true;
                Monitor.Wait(_sync, Math.Max(1, (int)Math.Ceiling(wait.TotalMilliseconds)));
            }
            return false;
        }
    }

    public void Dispose() => _stop.Dispose();
}
