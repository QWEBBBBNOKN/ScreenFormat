using ScreenFormat;

var folder = Directory.CreateTempSubdirectory("ScreenFormat-check-");
var area = new Rectangle(0, 0, 641, 481);
var timeout = TimeSpan.FromSeconds(15);

try
{
    await CheckFailure();
    await CheckCancellation(false);
    await CheckCancellation(true);
    await CheckPause(false);
    await CheckPause(true);
    if (args.Contains("--stress"))
    {
        for (int i = 0; i < 30; i++) await CheckPause(i % 2 == 0);
        Console.WriteLine("30 recording cycles passed.");
    }
    Console.WriteLine("Recording checks passed.");
}
finally
{
    folder.Delete(recursive: true);
}

async Task CheckCancellation(bool pauseFirst)
{
    using var session = new RecordingSession(false, false);
    if (pauseFirst) session.Toggle();
    else session.Cancel();

    var job = VideoRecorder.RecordAsync(area, folder.FullName, session,
        (_, _) => throw new InvalidOperationException("Unexpected frame before start."));
    if (pauseFirst)
    {
        await Task.Delay(700);
        session.Cancel();
    }

    try
    {
        await job.WaitAsync(timeout);
        throw new Exception("Expected cancellation.");
    }
    catch (OperationCanceledException) when (session.Token.IsCancellationRequested)
    {
        if (folder.GetFiles().Length != 0) throw new Exception("Cancelled recording left files.");
    }
}

async Task CheckPause(bool stopWhilePaused)
{
    using var session = new RecordingSession(false, false);
    var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var job = VideoRecorder.RecordAsync(area, folder.FullName, session, (graphics, bounds) =>
    {
        if (bounds.Width != 640 || bounds.Height != 480) throw new Exception("Invalid video dimensions.");
        graphics.Clear(session.Generation == 0 ? Color.Blue : Color.Red);
        first.TrySetResult();
        if (session.Generation == 2) resumed.TrySetResult();
    });
    try
    {
        await Task.WhenAny(first.Task, job).WaitAsync(timeout);
        if (job.IsCompleted) await job;
        await first.Task.WaitAsync(timeout);
        await Task.Delay(250);
        session.Toggle();
        var pausedAt = session.Elapsed;
        await Task.Delay(300);
        if (session.Elapsed != pausedAt) throw new Exception("Clock advanced during pause.");
        if (!stopWhilePaused)
        {
            session.Toggle();
            await resumed.Task.WaitAsync(timeout);
            await Task.Delay(200);
        }
    }
    finally
    {
        session.Cancel();
    }
    var path = await job.WaitAsync(timeout);
    if (new FileInfo(path).Length == 0 || folder.GetFiles("*.partial").Length != 0)
        throw new Exception("Video was not finalized.");
    File.Delete(path);
}

async Task CheckFailure()
{
    using var session = new RecordingSession(false, false);
    var error = new IOException("Synthetic frame failure");
    try
    {
        await VideoRecorder.RecordAsync(area, folder.FullName, session, (_, _) => throw error).WaitAsync(timeout);
        throw new Exception("Failed frame was reported as success.");
    }
    catch (IOException ex) when (ReferenceEquals(ex, error)) { }
    if (folder.GetFiles().Length != 0) throw new Exception("Failed recording left files.");
}
