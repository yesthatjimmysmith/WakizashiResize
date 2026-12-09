using System.Drawing;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace WakizashiResize;

/// <summary>
/// Polls the system cursor state at the configured interval.
/// Raises ResizeCursorActive while the cursor sits on a resize handle,
/// ResizeCursorGone when it moves away.
/// </summary>
internal sealed unsafe class CursorMonitor
{
    private readonly AppConfig _cfg;
    private readonly HCURSOR[] _resizeCursors;

    private bool _wasActive;
    private System.Threading.Timer? _pollTimer;
    private int _isTicking;
    private HWND _targetWindow;
    private Point _lastActivePoint;
    private bool _lastActiveDirection;
    private nint _lastCursorHandle;
    private bool _hasLastCursorHandle;
    private bool _cursorInfoFailureLogged;
    private readonly object _sync = new();
    private nuint _generation;
    private bool _suspended;
    private bool _waitingForMovement;
    private bool _hasPostDragPosition;
    private bool _movedAfterDrag;
    private Point _postDragPosition;
    private long _lastMovementMs;

    // ── Events ────────────────────────────────────────────────────────────────
    public event Action<Point, bool>? ResizeCursorActive; // (pos, isVertical)
    public event Action? ResizeCursorGone;

    // ── Current resize direction (for button orientation) ─────────────────────
    public bool IsVerticalSplitter { get; private set; }

    private readonly HCURSOR _cursorNS;
    private readonly HCURSOR _cursorWE;


    internal CursorMonitor(AppConfig cfg)
    {
        _cfg = cfg;

        // Load system resize cursor handles once — used for identity comparison
        _resizeCursors =
        [
            PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_SIZEWE),   // ↔ horizontal drag
            PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_SIZENS),   // ↕ vertical drag
            PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_SIZENWSE), // ↘ diagonal
            PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_SIZENESW), // ↙ diagonal
            PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_SIZEALL),  // ✥ move
        ];

        // Store for orientation detection — same handles, named for clarity
        _cursorWE = _resizeCursors[0]; // IDC_SIZEWE  ↔
        _cursorNS = _resizeCursors[1]; // IDC_SIZENS  ↕

        AppLog.WriteLine(
            $"[CursorMonitor] Resize handles: SIZEWE=0x{(nint)_resizeCursors[0].Value:X}, " +
            $"SIZENS=0x{(nint)_resizeCursors[1].Value:X}, " +
            $"SIZENWSE=0x{(nint)_resizeCursors[2].Value:X}, " +
            $"SIZENESW=0x{(nint)_resizeCursors[3].Value:X}, " +
            $"SIZEALL=0x{(nint)_resizeCursors[4].Value:X}");
    }

    internal void Start(HWND targetWindow)
    {
        _targetWindow = targetWindow;
        AppLog.WriteLine(
            $"[CursorMonitor] Polling started: interval={Math.Max(1, _cfg.PollIntervalMs)}ms, " +
            $"requireCursorChange={_cfg.RequireCursorChange}, useBorderDetection={_cfg.UseBorderDetection}");
        _pollTimer = new System.Threading.Timer(
            _ => OnTick(),
            null,
            0,
            Math.Max(1, _cfg.PollIntervalMs));
    }

    internal void Stop(HWND targetWindow)
    {
        _pollTimer?.Dispose();
        _pollTimer = null;
        _targetWindow = HWND.Null;
        AppLog.WriteLine("[CursorMonitor] Polling stopped.");
    }

    internal void SuspendForDrag()
    {
        lock (_sync)
        {
            _suspended = true;
            _generation++;
            _wasActive = false;
        }
    }

    internal void ResumeAfterDrag()
    {
        lock (_sync)
        {
            _waitingForMovement = true;
            _hasPostDragPosition = PInvoke.GetCursorPos(out _postDragPosition);
            if (!_hasPostDragPosition)
                AppLog.WriteLine($"[CursorMonitor] GetCursorPos failed after drag: {Marshal.GetLastWin32Error()}");
            _movedAfterDrag = false;
            _suspended = false;
        }
    }

    internal bool IsCurrentMessage(nuint flags)
    {
        lock (_sync)
            return !_suspended && !_waitingForMovement &&
                (flags >> OverlayMessage.GenerationShift) == _generation;
    }

    /// <summary>Called by the polling timer.</summary>
    internal void OnTick()
    {
        if (Interlocked.Exchange(ref _isTicking, 1) == 1) return;

        try
        {
            lock (_sync)
                OnTickCore();
        }
        finally
        {
            Volatile.Write(ref _isTicking, 0);
        }
    }

    private void OnTickCore()
    {
        if (_suspended) return;

        if (_waitingForMovement)
        {
            if (!PInvoke.GetCursorPos(out Point position))
            {
                if (!_cursorInfoFailureLogged)
                {
                    AppLog.WriteLine($"[CursorMonitor] GetCursorPos failed: {Marshal.GetLastWin32Error()}");
                    _cursorInfoFailureLogged = true;
                }
                return;
            }
            _cursorInfoFailureLogged = false;
            if (!_hasPostDragPosition)
            {
                _postDragPosition = position;
                _hasPostDragPosition = true;
                return;
            }
            if (position != _postDragPosition)
            {
                _postDragPosition = position;
                _movedAfterDrag = true;
                _lastMovementMs = Environment.TickCount64;
                return;
            }
            // Allow the target window to update its cursor after pointer movement.
            if (!_movedAfterDrag || Environment.TickCount64 - _lastMovementMs < 50)
                return;
            _waitingForMovement = false;
        }

        if (IsMouseButtonDown())
        {
            if (_wasActive && !IsPointerOverOverlay())
                Deactivate();
            return;
        }

        PInvoke.GetCursorPos(out Point pt);

        CURSORINFO ci = default;
        unsafe
        {
            ci.cbSize = (uint)sizeof(CURSORINFO);
        }
        if (!PInvoke.GetCursorInfo(ref ci))
        {
            if (!_cursorInfoFailureLogged)
            {
                AppLog.WriteLine("[CursorMonitor] GetCursorInfo failed.");
                _cursorInfoFailureLogged = true;
            }
            return;
        }
        _cursorInfoFailureLogged = false;

        bool borderHover = TryGetBorderHover(pt, out bool isVerticalFromBorder);
        bool cursorMatch = IsResizeCursor(ci.hCursor);
        bool active = borderHover || cursorMatch;
        nint cursorHandle = (nint)ci.hCursor.Value;

        if (!_hasLastCursorHandle || cursorHandle != _lastCursorHandle)
        {
            _lastCursorHandle = cursorHandle;
            _hasLastCursorHandle = true;
            AppLog.WriteLine(
                $"[CursorMonitor] Cursor changed: handle=0x{cursorHandle:X}, " +
                $"resizeMatch={cursorMatch}, borderHover={borderHover}, active={active}, " +
                $"position=({pt.X},{pt.Y})");
        }

        if (active)
        {
            unsafe
            {
                // nint cast avoids void* equality issues
                bool isVertical = isVerticalFromBorder || (nint)ci.hCursor.Value == (nint)_cursorNS.Value;
                if (!_wasActive)
                {
                    AppLog.WriteLine(
                        $"[CursorMonitor] Resize cursor detected at ({pt.X},{pt.Y}), " +
                        $"vertical={isVertical}, handle=0x{cursorHandle:X}");
                }
                if (!_wasActive || pt != _lastActivePoint || isVertical != _lastActiveDirection)
                {
                    _lastActivePoint = pt;
                    _lastActiveDirection = isVertical;
                    RaiseResizeCursorActive(pt, isVertical);
                }
                _wasActive = true;
                IsVerticalSplitter = isVertical;
            }
        }
        else if (_wasActive)
        {
            Deactivate();
        }
    }


    private void Deactivate()
    {
        _wasActive = false;
        AppLog.WriteLine("[CursorMonitor] Resize cursor deactivated.");
        RaiseResizeCursorGone();
    }

    private void RaiseResizeCursorActive(Point pt, bool isVertical)
    {
        if (_targetWindow != HWND.Null)
        {
            nint packedPoint = ((pt.Y & 0xFFFF) << 16) | (pt.X & 0xFFFF);
            nuint resizeFlags = (_generation << OverlayMessage.GenerationShift) |
                OverlayMessage.FromMonitorFlag | (isVertical ? 1u : 0u);
            PInvoke.PostMessage(_targetWindow, OverlayMessage.ResizeActive, new WPARAM(resizeFlags), new LPARAM(packedPoint));
            return;
        }

        ResizeCursorActive?.Invoke(pt, isVertical);
    }

    private void RaiseResizeCursorGone()
    {
        if (_targetWindow != HWND.Null)
        {
            nuint flags = (_generation << OverlayMessage.GenerationShift) | OverlayMessage.FromMonitorFlag;
            PInvoke.PostMessage(_targetWindow, OverlayMessage.ResizeGone, new WPARAM(flags), default);
            return;
        }

        ResizeCursorGone?.Invoke();
    }


    private bool IsResizeCursor(HCURSOR cursor)
    {
        unsafe
        {
            if (!_cfg.RequireCursorChange) return true;
            nint v = (nint)cursor.Value;
            foreach (var rc in _resizeCursors)
                if ((nint)rc.Value == v) return true;
            return false;
        }
    }

    private static bool IsMouseButtonDown() =>
        ((short)PInvoke.GetKeyState((int)VIRTUAL_KEY.VK_LBUTTON) & 0x8000) != 0;

    private bool IsPointerOverOverlay()
    {
        if (_targetWindow == HWND.Null)
            return false;

        PInvoke.GetCursorPos(out Point pt);
        HWND hover = PInvoke.WindowFromPoint(pt);
        return hover == _targetWindow;
    }

    private bool TryGetBorderHover(Point pt, out bool isVertical)
    {
        isVertical = false;

        // Border detection is optional - disabled by default for instant response
        if (!_cfg.UseBorderDetection || _cfg.HoverZoneWidthPx <= 0) return false;

        HWND hwnd = PInvoke.WindowFromPoint(pt);
        HWND foreground = PInvoke.GetForegroundWindow();

        if (hwnd != HWND.Null)
        {
            hwnd = PInvoke.GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_ROOT);
        }

        if (IsPointInWindowBorder(foreground, pt, out isVertical)) return true;
        if (foreground != hwnd && IsPointInWindowBorder(hwnd, pt, out isVertical)) return true;
        if (TryFindVisibleBorderWindow(pt, out isVertical)) return true;

        return false;
    }

    private bool TryFindVisibleBorderWindow(Point pt, out bool isVertical)
    {
        bool found = false;
        bool foundVertical = false;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;

            if (IsPointInWindowBorder(new HWND(hwnd), pt, out bool vertical))
            {
                found = true;
                foundVertical = vertical;
                return false;
            }

            return true;
        }, 0);

        isVertical = foundVertical;
        return found;
    }

    private bool IsPointInWindowBorder(HWND hwnd, Point pt, out bool isVertical)
    {
        isVertical = false;

        if (hwnd == HWND.Null) return false;

        if (!PInvoke.GetWindowRect(hwnd, out RECT rect)) return false;

        int width = rect.right - rect.left;
        int height = rect.bottom - rect.top;
        if (width <= 0 || height <= 0) return false;

        int zone = Math.Min(_cfg.HoverZoneWidthPx, Math.Min(width, height) / 3);
        bool nearLeft = pt.X >= rect.left && pt.X < rect.left + zone;
        bool nearRight = pt.X <= rect.right && pt.X > rect.right - zone;
        bool nearTop = pt.Y >= rect.top && pt.Y < rect.top + zone;
        bool nearBottom = pt.Y <= rect.bottom && pt.Y > rect.bottom - zone;

        if (nearTop || nearBottom)
        {
            isVertical = true;
            return true;
        }

        return nearLeft || nearRight;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hWnd);
}

internal static class TimerId
{
    internal const nuint Detection = 1;
    internal const nuint Animation = 2;
}

internal static class OverlayMessage
{
    internal const uint ResizeActive = 0x8000 + 2;
    internal const uint ResizeGone = 0x8000 + 3;
    internal const uint ResizeDragFinished = 0x8000 + 4;
    internal const nuint FromMonitorFlag = 1u << 8;
    internal const int GenerationShift = 9;
}
