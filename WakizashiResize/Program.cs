using System.Threading;
using WakizashiResize.Classifier;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace WakizashiResize;

    /// <summary>
/// Static context — WndProc is static for AOT, so shared state lives here.
/// </summary>
internal static class App
{
    internal static CursorMonitor? Monitor { get; set; }
    internal static TrayManager? Tray { get; set; }
}

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        // Mutex to prevent multiple instances
        using var _instanceMutex = new Mutex(true, "WakizashiResize_InstanceMutex", out bool createdNew);

        // If this instance didn't create the mutex, another instance is already running
        if (!createdNew)
        {
            System.Diagnostics.Debug.WriteLine("[Program] Another instance is already running, exiting.");
            return 0;
        }

        try
        {
            var cfg = ConfigLoader.Load();
            AppLog.Initialize(cfg.LoggingEnabled);
            AppLog.WriteLine("[Program] Startup.");

            ILlmClassifier llm = cfg.LlmProvider switch
            {
                "ollama" => new OllamaClassifier(cfg),
                _        => NullClassifier.Instance,
            };

            // Register Win32 window class once
            OverlayWindow.Register();

            using var overlay = new OverlayWindow(cfg);

            var monitor = new CursorMonitor(cfg);
            App.Monitor = monitor;

            // Wire events
            monitor.ResizeCursorActive += overlay.OnResizeCursorActive;
            monitor.ResizeCursorGone   += overlay.OnResizeCursorGone;

            // Detection timer fires WM_TIMER on the overlay HWND → WndProc → App.Monitor.OnTick()
            monitor.Start(overlay.Handle);

            var tray = new TrayManager(cfg, overlay.Handle);
            App.Tray = tray;
            tray.Show();

            // Win32 message pump
            Windows.Win32.UI.WindowsAndMessaging.MSG msg = default;
            AppLog.WriteLine("[Program] Message loop started.");
            while (PInvoke.GetMessage(out msg, HWND.Null, 0, 0))
            {
                PInvoke.TranslateMessage(msg);
                PInvoke.DispatchMessage(msg);
            }

            monitor.Stop(overlay.Handle);
            tray.Remove();
            App.Tray = null;

            return (int)msg.wParam.Value;
        }
        finally
        {
            AppLog.WriteLine("[Program] Shutdown.");
            AppLog.Shutdown();
            // Release the mutex when the application exits
            _instanceMutex.Dispose();
        }
    }
}
