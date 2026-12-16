using System;
using System.Collections.Generic;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ScreenFormat;

internal sealed class RecordingAudio : IDisposable
{
    public const int Rate = 48000;
    private readonly List<WasapiCapture> _devices = new();
    private readonly List<ISampleProvider> _sources = new();
    private readonly RecordingSession _session;
    public volatile string? Warning;

    public RecordingAudio(RecordingSession session) => _session = session;

    public void Start()
    {
        if (_session.SystemAudio) Open(true);
        if (_session.Microphone) Open(false);
    }

    private void Open(bool loopback)
    {
        string name = loopback ? "Системный звук" : "Микрофон";
        try
        {
            WasapiCapture capture = loopback ? new WasapiLoopbackCapture() : new WasapiCapture();
            _devices.Add(capture);
            var buffer = new BufferedWaveProvider(capture.WaveFormat)
            {
                BufferDuration = TimeSpan.FromMilliseconds(500),
                DiscardOnBufferOverflow = true,
                ReadFully = true
            };
            ISampleProvider input = buffer.ToSampleProvider();
            if (input.WaveFormat.Channels == 1) input = new MonoToStereoSampleProvider(input);
            if (input.WaveFormat.Channels > 2)
            {
                var stereo = new MultiplexingSampleProvider(new[] { input }, 2);
                stereo.ConnectInputToOutput(0, 0);
                stereo.ConnectInputToOutput(1, 1);
                input = stereo;
            }
            if (input.WaveFormat.SampleRate != Rate) input = new WdlResamplingSampleProvider(input, Rate);
            int generation = _session.Generation;
            capture.DataAvailable += (_, e) =>
            {
                // Первый пакет после продолжения может содержать звук с паузы.
                int current = _session.Generation;
                if (_session.Paused || generation != current || _session.Elapsed == TimeSpan.Zero)
                {
                    generation = current;
                    buffer.ClearBuffer();
                    return;
                }
                buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
            };
            capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null) Warning = name + " недоступен. Проверьте устройство и разрешения Windows.";
            };
            capture.StartRecording();
            _sources.Add(input);
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            Warning = name + " недоступен. Проверьте устройство и разрешения Windows.";
        }
    }

    public byte[] Read(int frames)
    {
        var mix = new float[frames * 2];
        var samples = new float[mix.Length];
        foreach (var source in _sources)
        {
            int read = source.Read(samples, 0, samples.Length);
            for (int i = 0; i < read; i++) mix[i] += samples[i];
        }
        var pcm = new byte[mix.Length * 2];
        var output = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(pcm);
        for (int i = 0; i < mix.Length; i++)
            output[i] = (short)(Math.Clamp(mix[i], -1f, 1f) * 32767);
        return pcm;
    }

    public void Dispose()
    {
        foreach (var device in _devices) device.Dispose();
    }
}
