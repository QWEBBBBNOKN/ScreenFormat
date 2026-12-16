using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;

namespace ScreenFormat;

internal static class VideoRecorder
{
    private const int Fps = 30;

    public static Task<string> RecordAsync(Rectangle area, string folder, RecordingSession session) =>
        RecordAsync(area, folder, session, CaptureFrame);

    private static void CaptureFrame(Graphics graphics, Rectangle area)
    {
        graphics.CopyFromScreen(area.Location, Point.Empty, area.Size);
        var pos = System.Windows.Forms.Cursor.Position;
        System.Windows.Forms.Cursors.Default.Draw(graphics, new Rectangle(pos.X - area.X, pos.Y - area.Y, 32, 32));
    }

    internal static async Task<string> RecordAsync(Rectangle area, string folder, RecordingSession session,
        Action<Graphics, Rectangle> drawFrame)
    {
        session.Token.ThrowIfCancellationRequested();

        // H.264 требует чётные размеры. Не захватываем пиксели вне выделения.
        area.Width &= ~1;
        area.Height &= ~1;
        if (area.Width < 64 || area.Height < 64)
            throw new ArgumentException("Выделите область не меньше 64 × 64 пикселей.");

        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"Video_{DateTime.Now:yyyy-MM-dd_HH-mm-ss_fff}.mp4");
        string temp = path + ".partial";
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            try
            {
                using var output = file.AsRandomAccessStream();
                await EncodeAsync(area, output, session, drawFrame);
            }
            catch
            {
                file.Dispose();
                try { File.Delete(temp); } catch (IOException) { }
                throw;
            }
        }
        File.Move(temp, path);
        return path;
    }

    private static async Task EncodeAsync(Rectangle area, Windows.Storage.Streams.IRandomAccessStream output,
        RecordingSession session, Action<Graphics, Rectangle> drawFrame)
    {
        uint w = (uint)area.Width, h = (uint)area.Height;
        var raw = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, w, h);
        raw.FrameRate.Numerator = Fps;
        raw.FrameRate.Denominator = 1;
        bool sound = session.SystemAudio || session.Microphone;
        using var audio = new RecordingAudio(session);
        var video = new VideoStreamDescriptor(raw);
        var source = sound ? new MediaStreamSource(video, new AudioStreamDescriptor(
            AudioEncodingProperties.CreatePcm(RecordingAudio.Rate, 2, 16))) : new MediaStreamSource(video);
        source.BufferTime = TimeSpan.Zero;
        source.CanSeek = false;
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
        profile.Audio = sound ? AudioEncodingProperties.CreateAac(RecordingAudio.Rate, 2, 160000) : null;
        profile.Video = VideoEncodingProperties.CreateH264();
        profile.Video.Width = w;
        profile.Video.Height = h;
        profile.Video.Bitrate = Math.Clamp(w * h * 5, 800000u, 48000000u);
        profile.Video.FrameRate.Numerator = Fps;
        profile.Video.FrameRate.Denominator = 1;

        var buffers = new ConcurrentStack<byte[]>();
        int stride = area.Width * 4;
        int frameSize = checked(stride * area.Height);
        long audioFrames = 0;
        var interval = TimeSpan.FromSeconds(1d / Fps);
        TimeSpan next = TimeSpan.Zero;
        ExceptionDispatchInfo? failure = null;
        source.Starting += (_, args) => args.Request.SetActualStartPosition(TimeSpan.Zero);
        source.SampleRequested += (_, args) =>
        {
            try
            {
                bool isAudio = args.Request.StreamDescriptor is AudioStreamDescriptor;
                var target = isAudio ? TimeSpan.FromSeconds((double)audioFrames / RecordingAudio.Rate) : next;
                if (failure != null || !session.WaitUntil(isAudio ? target + TimeSpan.FromMilliseconds(20) : target))
                {
                    args.Request.Sample = null;
                    return;
                }
                if (isAudio)
                {
                    // Запросы двух дорожек могут приходить по очереди с разной частотой.
                    int frames = Math.Clamp((int)((session.Elapsed - target).TotalSeconds * RecordingAudio.Rate),
                        1, RecordingAudio.Rate);
                    var chunk = MediaStreamSample.CreateFromBuffer(audio.Read(frames).AsBuffer(), target);
                    chunk.Duration = TimeSpan.FromSeconds((double)frames / RecordingAudio.Rate);
                    audioFrames += frames;
                    args.Request.Sample = chunk;
                    return;
                }
                var time = next == TimeSpan.Zero ? TimeSpan.Zero : session.Elapsed;
                // Задержка таймера не должна сдвигать расписание всех следующих кадров.
                next += interval;
                if (next <= time) next = time + interval;
                // Media Foundation читает RGB снизу вверх. Рисуем сразу в буфер кадра.
                if (!buffers.TryPop(out var bytes))
                    bytes = GC.AllocateArray<byte>(frameSize, pinned: true);
                var bottom = Marshal.UnsafeAddrOfPinnedArrayElement(bytes, bytes.Length - stride);
                using (var bitmap = new Bitmap(area.Width, area.Height, -stride, PixelFormat.Format32bppRgb, bottom))
                using (var g = Graphics.FromImage(bitmap))
                    drawFrame(g, area);

                var sample = MediaStreamSample.CreateFromBuffer(bytes.AsBuffer(), time);
                // Кодировщик может читать кадр после возврата из SampleRequested.
                sample.Processed += ReturnBuffer;
                void ReturnBuffer(MediaStreamSample sender, object args)
                {
                    sender.Processed -= ReturnBuffer;
                    if (buffers.Count < 3) buffers.Push(bytes);
                }
                sample.Duration = interval;
                args.Request.Sample = sample;
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
                args.Request.Sample = null;
            }
        };
        var encoder = new MediaTranscoder { HardwareAccelerationEnabled = false };
        var job = await encoder.PrepareMediaStreamSourceTranscodeAsync(source, output, profile);
        if (!job.CanTranscode)
            throw new InvalidOperationException($"Windows не может создать MP4 ({job.FailureReason}). Попробуйте меньшую область.");
        session.Token.ThrowIfCancellationRequested();
        audio.Start();
        try
        {
            await job.TranscodeAsync();
        }
        catch (COMException) when (failure != null)
        {
            // При пустом потоке Media Foundation может скрыть исходную ошибку захвата.
            failure.Throw();
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0xC00D4A44)
            && session.Token.IsCancellationRequested && next == TimeSpan.Zero && failure == null)
        {
            // При остановке до первого кадра Media Foundation получает пустой поток.
            throw new OperationCanceledException("Запись отменена до первого кадра.", ex, session.Token);
        }
        if (next == TimeSpan.Zero && failure == null) session.Token.ThrowIfCancellationRequested();
        session.Warning = audio.Warning;
        failure?.Throw();
        if (next == TimeSpan.Zero || output.Size == 0) throw new IOException("Видео не записано.");
        GC.KeepAlive(source);
    }
}
