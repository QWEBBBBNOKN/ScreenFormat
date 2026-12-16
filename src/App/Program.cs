using System;
using System.Threading;
using System.Windows;

namespace ScreenFormat;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        using var mutex = new Mutex(true, "ScreenFormat.SingleInstance", out bool isFirst);
        if (!isFirst) return 0;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var tray = new TrayController(app);
        app.Run();
        return 0;
    }
}
