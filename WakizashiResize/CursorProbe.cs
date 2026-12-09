using System.Drawing;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

static class CursorProbe
{
    // Build a set of system cursor handles for comparison
    static readonly IReadOnlySet<IntPtr> ResizeCursors = BuildResizeCursors();

    static HashSet<IntPtr> BuildResizeCursors()
    {
        var set = new HashSet<IntPtr>
        {
            (IntPtr)PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_SIZEWE),
            (IntPtr)PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_SIZENS),
            (IntPtr)PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_SIZENWSE),
            (IntPtr)PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_SIZENESW),
            (IntPtr)PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_SIZEALL),
        };

        return set;
    }

    public static async Task<bool> IsResizeHandleAsync(Point pt, ProbeOptions opts)
    {
        // Save original cursor position
        PInvoke.GetCursorPos(out Point original);

        // Move cursor to probe location
        PInvoke.SetCursorPos(pt.X, pt.Y);

        await Task.Delay(opts.SettleMs);

        var cursor = PInvoke.GetCursor();

        // Restore original position
        PInvoke.SetCursorPos(original.X, original.Y);

        return opts.RequireCursorChange
            ? ResizeCursors.Contains(cursor)
            : true;
    }
}
