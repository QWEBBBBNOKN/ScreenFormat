using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;

namespace ScreenFormat;

internal static class VideoRecorder
{
    private const int Fps = 30;

    public static async Task<string> RecordAsync(Rectangle area, string folder, RecordingSession session)
    {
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
                await EncodeAsync(area, output, session);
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

    private static async Task EncodeAsync(Rectangle area, Windows.Storage.Streams.IRandomAccessStream output, RecordingSession session)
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


        long audioFrames = 0;
        var interval = TimeSpan.FromSeconds(1d / Fps);
        TimeSpan next = TimeSpan.Zero;
        Exception? failure = null;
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
                next = time + interval;
                // Media Foundation читает RGB снизу вверх. Рисуем сразу в буфер кадра.
                int stride = area.Width * 4;
                var bytes = GC.AllocateArray<byte>(stride * area.Height, pinned: true);
                var bottom = System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(bytes, bytes.Length - stride);
                using (var bitmap = new Bitmap(area.Width, area.Height, -stride, PixelFormat.Format32bppRgb, bottom))
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.CopyFromScreen(area.Location, Point.Empty, area.Size);
                    var pos = System.Windows.Forms.Cursor.Position;
                    System.Windows.Forms.Cursors.Default.Draw(g, new Rectangle(pos.X - area.X, pos.Y - area.Y, 32, 32));
                }
                var sample = MediaStreamSample.CreateFromBuffer(bytes.AsBuffer(), time);
                sample.Duration = interval;
                args.Request.Sample = sample;
            }
            catch (Exception ex)
            {
                failure = ex;
                args.Request.Sample = null;
            }
        };
        var encoder = new MediaTranscoder { HardwareAccelerationEnabled = false };
        var job = await encoder.PrepareMediaStreamSourceTranscodeAsync(source, output, profile);
        if (!job.CanTranscode)
            throw new InvalidOperationException($"Windows не может создать MP4 ({job.FailureReason}). Попробуйте меньшую область.");
        audio.Start();
        await job.TranscodeAsync();
        session.Warning = audio.Warning;
        if (failure != null) throw failure;
        if (next == TimeSpan.Zero || output.Size == 0) throw new IOException("Видео не записано.");
        GC.KeepAlive(source);
    }
}
