using System.Drawing;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WakizashiResize;

/// <summary>
/// Always-on-top layered Win32 window that renders two ghost arrow buttons
/// near a detected resize handle. Fully click-through except on the buttons.
/// </summary>
internal sealed unsafe class OverlayWindow : IDisposable
{
    // ── Static WndProc plumbing (AOT requires static; use s_instance) ─────────
    private static readonly WNDPROC s_wndProc = WndProc;
    private static OverlayWindow? s_instance;
    private const string ClassName = "WakizashiResize.Overlay";

    // ── Config + state ────────────────────────────────────────────────────────
    private readonly AppConfig _cfg;
    private HWND _hwnd;

    // Window geometry (computed from config, const per run)
    private readonly int _winW, _winH;
    private readonly int _margin;

    // Button rects in window-local coordinates
    private RECT _leftBtn, _rightBtn;

    // Pixel buffer — BGRA, pre-multiplied alpha (required by UpdateLayeredWindow)
    private readonly byte[] _pixels;

    // Animation state
    private enum AnimState { Hidden, SpringIn, Visible, FadeOut }
    private AnimState _state = AnimState.Hidden;
    private float _opacity;         // 0.0 → 1.0
    private bool  _active;          // resize cursor currently detected?
    private bool  _animationTickLogged;
    private bool  _visibleRenderLogged;
    private long  _lostTickMs;      // Environment.TickCount64 when cursor left

    // Splitter tracking
    private Point _splitterPos;
    private Point _windowPosition;
    private bool  _isVertical;      // IDC_SIZENS (up/down) vs IDC_SIZEWE (left/right)
    private (byte r, byte g, byte b) _btnColor = (255, 255, 255); // adaptive
    private int _pressedButton;
    private bool _dragInProgress;

    public HWND Handle => _hwnd;

    // ── Registration (call once before creating any instance) ─────────────────

    public static void Register()
    {
        HCURSOR buttonCursor = PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_HAND);
        if (buttonCursor.Value == null)
            AppLog.WriteLine($"[OverlayWindow] Failed to load hand cursor: {Marshal.GetLastWin32Error()}");

        fixed (char* cls = ClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize    = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc   = s_wndProc,
                hInstance = HINSTANCE.Null,
                lpszClassName = cls,
                hCursor   = buttonCursor,
            };
            PInvoke.RegisterClassEx(wc);
        }
    }

    // ── Constructor ───────────────────────────────────────────────────────────

    public OverlayWindow(AppConfig cfg)
    {
        _cfg    = cfg;
        s_instance = this;
        _margin = cfg.ButtonMarginPx;

        // Window wide enough to contain: [margin][btnW][offset·2][btnW][margin]
        _winW = _margin + cfg.ButtonWidthPx + cfg.ButtonOffsetPx * 2 + cfg.ButtonWidthPx + _margin;
        _winH = _margin + cfg.ButtonHeightPx + _margin;
        _pixels = new byte[_winW * _winH * 4];

        _leftBtn = new RECT
        {
            left   = _margin,
            top    = _margin,
            right  = _margin + cfg.ButtonWidthPx,
            bottom = _margin + cfg.ButtonHeightPx,
        };
        _rightBtn = new RECT
        {
            left   = _margin + cfg.ButtonWidthPx + cfg.ButtonOffsetPx * 2,
            top    = _margin,
            right  = _margin + cfg.ButtonWidthPx * 2 + cfg.ButtonOffsetPx * 2,
            bottom = _margin + cfg.ButtonHeightPx,
        };

        fixed (char* cls = ClassName)
        {
            _hwnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_LAYERED |
                WINDOW_EX_STYLE.WS_EX_TOPMOST |
                WINDOW_EX_STYLE.WS_EX_NOACTIVATE |
                WINDOW_EX_STYLE.WS_EX_TOOLWINDOW,
                cls, null,
                WINDOW_STYLE.WS_POPUP,
                0, 0, _winW, _winH,
                HWND.Null, HMENU.Null,
                HINSTANCE.Null, null);
        }
    }

    // ── Public API called by CursorMonitor events ─────────────────────────────

    public void OnResizeCursorActive(Point pt, bool isVertical) =>
        OnResizeCursorActiveCore(pt, isVertical, fromMonitor: false);

    private void OnResizeCursorActiveCore(Point pt, bool isVertical, bool fromMonitor)
    {
        AppLog.WriteLine($"[OverlayWindow] OnResizeCursorActive: pos=({pt.X},{pt.Y}) isVertical={isVertical} state={_state} active={_active} fromMonitor={fromMonitor}");

        bool wasActive = _active;
        bool refreshAnchor = !fromMonitor || !wasActive || _state is AnimState.Hidden or AnimState.FadeOut;
        if (refreshAnchor)
        {
            _splitterPos = pt;
            _isVertical  = isVertical;
        }

        _active = true;

        // Reposition window — centred on the cursor, offset around the splitter
        int winX = pt.X - _cfg.ButtonOffsetPx - _cfg.ButtonWidthPx - _margin;
        int winY = pt.Y - _winH / 2;

        if (_state == AnimState.Hidden)
        {
            _windowPosition = new Point(winX, winY);

            // Sample what's behind us before we appear
            if (_cfg.AdaptiveColor)
            {
                try
                {
                    _btnColor = SampleAdaptiveColor(winX, winY);
                }
                catch
                {
                    _btnColor = (255, 255, 255);
                }
            }

            PInvoke.SetWindowPos(_hwnd, new HWND(-1) /* HWND_TOPMOST */,
                _windowPosition.X, _windowPosition.Y, _winW, _winH,
                SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
            PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_SHOWNA);

            _state = AnimState.SpringIn;
            _opacity = Math.Max(_opacity, 0.01f);
            Render();
            if (PInvoke.SetTimer(_hwnd, TimerId.Animation, 16, null) == 0)
                AppLog.WriteLine("[OverlayWindow] Failed to start animation timer.");
            AppLog.WriteLine($"[OverlayWindow] Window shown at ({winX},{winY}) size=({_winW},{_winH})");
        }
        else if (_state == AnimState.FadeOut)
        {
            _state = AnimState.SpringIn; // reverse the fade
            AppLog.WriteLine("[OverlayWindow] Reversed fade-out to spring-in");
        }
        if (_state != AnimState.Hidden && !wasActive && _windowPosition != new Point(winX, winY))
        {
            _windowPosition = new Point(winX, winY);
            PInvoke.SetWindowPos(_hwnd, new HWND(-1), winX, winY, _winW, _winH,
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
            Render();
        }
    }

    public void OnResizeCursorGone()
    {
        AppLog.WriteLine($"[OverlayWindow] OnResizeCursorGone: active={_active} state={_state}");
        if (!_active) return;
        _active      = false;
        _lostTickMs  = Environment.TickCount64;
    }

    // ── Animation tick (WM_TIMER / Animation) ─────────────────────────────────

    public void StepAnimation()
    {
        if (_pressedButton != 0) return;

        if (!_animationTickLogged)
        {
            AppLog.WriteLine("[OverlayWindow] Animation timer tick received.");
            _animationTickLogged = true;
        }

        switch (_state)
        {
            case AnimState.SpringIn:
                // Exponential approach to 1.0 — feels snappy without linear-in feel
                _opacity += _cfg.SpringAlphaPerTick + (1f - _opacity) * _cfg.SpringAlphaPerTick;
                if (_opacity >= 1f) { _opacity = 1f; _state = AnimState.Visible; }
                Render();
                break;

            case AnimState.Visible:
                if (!_active &&
                    Environment.TickCount64 - _lostTickMs >= _cfg.FadeDelayMs)
                {
                    AppLog.WriteLine($"[OverlayWindow] Fading out after {_cfg.FadeDelayMs}ms idle");
                    _state = AnimState.FadeOut;
                }
                break;

            case AnimState.FadeOut:
                _opacity -= _cfg.FadeAlphaPerTick;
                if (_opacity <= 0f)
                {
                    _opacity = 0f;
                    _state   = AnimState.Hidden;
                    PInvoke.KillTimer(_hwnd, TimerId.Animation);
                    PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_HIDE);
                    AppLog.WriteLine("[OverlayWindow] Window hidden");
                    return;
                }
                Render();
                break;
        }
    }

    // ── Rendering ─────────────────────────────────────────────────────────────

    private void Render()
    {
        // Clear to fully transparent
        Array.Clear(_pixels);

        // Left button = shrink, Right button = grow (always)
        // For horizontal: left=‹ (shrink), right=› (grow)
        // For vertical:   left=⋀ (shrink/up), right=⋁ (grow/down)
        DrawButton(_leftBtn, isLeft: true);   // shrink
        DrawButton(_rightBtn, isLeft: false); // grow

        CommitLayeredWindow();
    }

    private void DrawButton(RECT btn, bool isLeft)
    {
        byte bA = (byte)(_cfg.BorderAlpha * _opacity); // border alpha
        byte fA = (byte)(_cfg.FillAlpha   * _opacity); // fill alpha
        for (int y = btn.top; y < btn.bottom; y++)
        for (int x = btn.left; x < btn.right; x++)
        {
            bool border = x == btn.left  || x == btn.right  - 1
                       || y == btn.top   || y == btn.bottom - 1;
            byte a = border ? bA : fA;
            SetPixelPremul(x, y, _btnColor.r, _btnColor.g, _btnColor.b, a);
            SetPixelPremul(x, y, 0, 0, 0, (byte)(_cfg.ContrastAlpha * _opacity));
        }

        DrawContrastChevron(btn, isLeft, bA);
    }

    private void DrawContrastChevron(RECT btn, bool isLeft, byte foregroundAlpha)
    {
        byte outlineAlpha = (byte)(Math.Max(foregroundAlpha, _cfg.ContrastAlpha) * _opacity);
        DrawChevron(btn, 0, 0, 0, outlineAlpha, isLeft, offset: -1);
        DrawChevron(btn, 0, 0, 0, outlineAlpha, isLeft, offset: 1);
        DrawChevron(btn, 255, 255, 255, foregroundAlpha, isLeft);
    }

    /// <summary>
    /// Two-line chevron centred in the button rect.
    /// For horizontal splitters: isLeft=true → ‹ (shrink/left), isLeft=false → › (grow/right)
    /// For vertical splitters:   isLeft=true → ⋀ (shrink/up),   isLeft=false → ⋁ (grow/down)
    /// </summary>
    private void DrawChevron(RECT btn, byte r, byte g, byte b, byte a, bool isLeft, int offset = 0)
    {
        int cx   = (btn.left + btn.right)  / 2 + offset;
        int cy   = (btn.top  + btn.bottom) / 2 + offset;
        int arm  = Math.Max(3, _cfg.ButtonHeightPx / 5);
        
        if (_isVertical)
        {
            // Vertical splitter: draw up/down chevrons
            // isLeft=true → up arrow (shrink), isLeft=false → down arrow (grow)
            int tipY    = isLeft ? cy - 2 : cy + 2;
            int baseY   = isLeft ? cy + 2 : cy - 2;
            
            // Left arm: base → tip
            DrawLine(cx - arm, baseY, cx, tipY, r, g, b, a);
            // Right arm: tip → base
            DrawLine(cx, tipY, cx + arm, baseY, r, g, b, a);
        }
        else
        {
            // Horizontal splitter: draw left/right chevrons
            // isLeft=true → left arrow (shrink), isLeft=false → right arrow (grow)
            int tipX    = isLeft ? cx - 2 : cx + 2;
            int baseX   = isLeft ? cx + 2 : cx - 2;
            
            // Top arm: base → tip
            DrawLine(baseX, cy - arm, tipX, cy, r, g, b, a);
            // Bottom arm: tip → base
            DrawLine(tipX, cy, baseX, cy + arm, r, g, b, a);
        }
    }

    // Bresenham line into the BGRA pixel buffer
    private void DrawLine(int x1, int y1, int x2, int y2, byte r, byte g, byte b, byte a)
    {
        int dx = Math.Abs(x2 - x1), dy = Math.Abs(y2 - y1);
        int sx = x1 < x2 ? 1 : -1, sy = y1 < y2 ? 1 : -1;
        int err = dx - dy;

        while (true)
        {
            SetPixelPremul(x1, y1, r, g, b, a);
            if (x1 == x2 && y1 == y2) break;
            int e2 = 2 * err;
            if (e2 > -dy) { err -= dy; x1 += sx; }
            if (e2 <  dx) { err += dx; y1 += sy; }
        }
    }

    // Write one pre-multiplied BGRA pixel (required by ULW_ALPHA)
    private void SetPixelPremul(int x, int y, byte r, byte g, byte b, byte a)
    {
        if ((uint)x >= (uint)_winW || (uint)y >= (uint)_winH) return;
        int i = (y * _winW + x) * 4;
        _pixels[i    ] = (byte)(b * a / 255); // B pre-mul
        _pixels[i + 1] = (byte)(g * a / 255); // G pre-mul
        _pixels[i + 2] = (byte)(r * a / 255); // R pre-mul
        _pixels[i + 3] = a;                   // A
    }

    // Push the pixel buffer to the OS via UpdateLayeredWindow
    private void CommitLayeredWindow()
    {
        HDC screenDC = PInvoke.GetDC(HWND.Null);
        HDC memDC    = PInvoke.CreateCompatibleDC(screenDC);

        var bmi = new BITMAPINFOHEADER
        {
            biSize        = (uint)sizeof(BITMAPINFOHEADER),
            biWidth       = _winW,
            biHeight      = -_winH, // negative = top-down scan order
            biPlanes      = 1,
            biBitCount    = 32,
            biCompression = 0,      // BI_RGB
        };

        void* pvBits;
        var bmiWrapper = new BITMAPINFO { bmiHeader = bmi };
        HBITMAP hBmp = PInvoke.CreateDIBSection(memDC, &bmiWrapper,
            DIB_USAGE.DIB_RGB_COLORS, &pvBits, HANDLE.Null, 0);

        HGDIOBJ prev = PInvoke.SelectObject(memDC, hBmp);

        // Copy our managed pixel buffer into the DIB bits
        fixed (byte* src = _pixels)
            Buffer.MemoryCopy(src, pvBits, _pixels.Length, _pixels.Length);

        var blend = new BLENDFUNCTION
        {
            BlendOp             = 0,   // AC_SRC_OVER
            BlendFlags          = 0,
            SourceConstantAlpha = 255, // use per-pixel alpha
            AlphaFormat         = 1,   // AC_SRC_ALPHA
        };

        Point dst  = _windowPosition;
        Point src0 = default;
        SIZE  sz   = new() { cx = _winW, cy = _winH };
        COLORREF cf = default;

        bool updated = PInvoke.UpdateLayeredWindow(_hwnd, screenDC, dst, sz,
            memDC, src0, cf, blend, UPDATE_LAYERED_WINDOW_FLAGS.ULW_ALPHA);
        if (!updated)
        {
            AppLog.WriteLine($"[OverlayWindow] UpdateLayeredWindow failed: {Marshal.GetLastWin32Error()}");
        }
        else if (!_visibleRenderLogged)
        {
            int probeY = _leftBtn.top + (_leftBtn.bottom - _leftBtn.top) / 2;
            int leftProbeIndex = (probeY * _winW + _leftBtn.left) * 4 + 3;
            int rightProbeIndex = (probeY * _winW + _rightBtn.left) * 4 + 3;
            byte leftAlpha = _pixels[leftProbeIndex];
            byte rightAlpha = _pixels[rightProbeIndex];
            if (leftAlpha > 0 && rightAlpha > 0)
            {
                AppLog.WriteLine(
                    $"[OverlayWindow] Both button borders submitted: leftAlpha={leftAlpha}, rightAlpha={rightAlpha}, opacity={_opacity:F2}, position=({dst.X},{dst.Y})");
                _visibleRenderLogged = true;
            }
        }

        PInvoke.SelectObject(memDC, prev);
        PInvoke.DeleteObject(hBmp);
        PInvoke.DeleteDC(memDC);
        PInvoke.ReleaseDC(HWND.Null, screenDC);
    }

    // ── Adaptive colour (sample screen before appearing) ──────────────────────

    private (byte r, byte g, byte b) SampleAdaptiveColor(int screenX, int screenY)
    {
        // Window is still hidden / fully transparent, so we see the true background
        HDC dc = PInvoke.GetDC(HWND.Null);
        int x = screenX + _margin + _cfg.ButtonWidthPx / 2;
        int y = screenY + _margin + _cfg.ButtonHeightPx / 2;
        uint c = PInvoke.GetPixel(dc, x, y); // COLORREF: 0x00BBGGRR
        PInvoke.ReleaseDC(HWND.Null, dc);

        // Dark background → white buttons; light background → dark buttons
        int luma = ((byte)c * 299 + (byte)(c >> 8) * 587 + (byte)(c >> 16) * 114) / 1000;
        byte v = luma > 128 ? (byte)20 : (byte)255;
        return (v, v, v);
    }

    // ── WndProc ───────────────────────────────────────────────────────────────

    private static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        var self = s_instance;
        if (self is null) return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);

        if (msg == TrayManager.CallbackMessage)
        {
            App.Tray?.HandleCallback(lParam);
            return new LRESULT(0);
        }

        switch (msg)
        {
            // ── Click-through except on button hit regions ─────────────────────
            case PInvoke.WM_NCHITTEST:
            {
                // lParam encodes screen position
                int sx = (short)(lParam.Value & 0xFFFF);
                int sy = (short)(lParam.Value >> 16);
                Point sp = new() { X = sx, Y = sy };

                // Convert screen → client
                PInvoke.ScreenToClient(hwnd, ref sp);

                return self.HitTest(sp)
                    ? new LRESULT(1)   // HTCLIENT — receives clicks
                    : new LRESULT(-1); // HTTRANSPARENT — falls through to app below
            }

            // ── Button clicked ────────────────────────────────────────────────
            case PInvoke.WM_LBUTTONDOWN:
            {
                int cx = (short)(lParam.Value & 0xFFFF);
                int cy = (short)(lParam.Value >> 16);
                self._pressedButton = self.PointInRect(self._leftBtn, cx, cy) ? -1
                    : self.PointInRect(self._rightBtn, cx, cy) ? 1 : 0;
                AppLog.WriteLine($"[OverlayWindow] Resize button down: position=({cx},{cy}), button={self._pressedButton}");
                if (self._pressedButton != 0)
                {
                    PInvoke.SetCapture(hwnd);
                    if (PInvoke.GetCapture() != hwnd)
                    {
                        self._pressedButton = 0;
                        AppLog.WriteLine("[OverlayWindow] Failed to capture the mouse for the resize button.");
                    }
                }
                return new LRESULT(0);
            }

            case PInvoke.WM_LBUTTONUP:
            {
                int button = self._pressedButton;
                self._pressedButton = 0;
                AppLog.WriteLine($"[OverlayWindow] Resize button up: button={button}");
                if (button == 0) return new LRESULT(0);

                PInvoke.ReleaseCapture();
                int cx = (short)(lParam.Value & 0xFFFF);
                int cy = (short)(lParam.Value >> 16);
                RECT buttonRect = button < 0 ? self._leftBtn : self._rightBtn;
                if (!self.PointInRect(buttonRect, cx, cy)) return new LRESULT(0);

                // Shift = small chunk, Ctrl = large chunk, else default
                int chunk = self._cfg.ChunkDefaultPx;
                if (((short)PInvoke.GetKeyState((int)VIRTUAL_KEY.VK_SHIFT) & 0x8000) != 0)
                    chunk = self._cfg.ChunkShiftPx;
                else if (((short)PInvoke.GetKeyState((int)VIRTUAL_KEY.VK_CONTROL) & 0x8000) != 0)
                    chunk = self._cfg.ChunkCtrlPx;

                // Left button = shrink; right button = grow
                int delta = button * chunk;

                AppLog.WriteLine(
                    $"[OverlayWindow] Resize button clicked: side={(button < 0 ? "left" : "right")}, delta={delta}, splitter=({self._splitterPos.X},{self._splitterPos.Y}), vertical={self._isVertical}");
                self.ResizeWindowAtSplitter(delta, self._isVertical);
                return new LRESULT(0);
            }

            case PInvoke.WM_CAPTURECHANGED:
                AppLog.WriteLine("[OverlayWindow] Mouse capture changed.");
                self._pressedButton = 0;
                return new LRESULT(0);

            // ── Timer ticks ───────────────────────────────────────────────────
            case PInvoke.WM_TIMER when (nuint)wParam.Value == TimerId.Detection:
                App.Monitor?.OnTick();
                return new LRESULT(0);

            case PInvoke.WM_TIMER when (nuint)wParam.Value == TimerId.Animation:
                self.StepAnimation();
                return new LRESULT(0);

            case OverlayMessage.ResizeActive:
            {
                if (self._dragInProgress) return new LRESULT(0);
                int sx = (short)(lParam.Value & 0xFFFF);
                int sy = (short)(lParam.Value >> 16);
                nuint flags = (nuint)wParam.Value;
                bool isVertical = (flags & 1u) != 0;
                bool fromMonitor = (flags & OverlayMessage.FromMonitorFlag) != 0;
                if (fromMonitor && App.Monitor is not null && !App.Monitor.IsCurrentMessage(flags))
                    return new LRESULT(0);
                self.OnResizeCursorActiveCore(new Point { X = sx, Y = sy }, isVertical, fromMonitor);
                return new LRESULT(0);
            }

            case OverlayMessage.ResizeGone:
                if (self._dragInProgress) return new LRESULT(0);
                nuint goneFlags = (nuint)wParam.Value;
                if ((goneFlags & OverlayMessage.FromMonitorFlag) != 0 &&
                    App.Monitor is not null && !App.Monitor.IsCurrentMessage(goneFlags))
                    return new LRESULT(0);
                self.OnResizeCursorGone();
                return new LRESULT(0);

            case OverlayMessage.ResizeDragFinished:
                App.Monitor?.ResumeAfterDrag();
                self._dragInProgress = false;
                AppLog.WriteLine("[OverlayWindow] Resize drag finished; waiting for fresh pointer movement.");
                return new LRESULT(0);

            case PInvoke.WM_DESTROY:
                PInvoke.PostQuitMessage(0);
                return new LRESULT(0);
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private bool HitTest(Point p) =>
        PointInRect(_leftBtn,  p.X, p.Y) ||
        PointInRect(_rightBtn, p.X, p.Y);

    private bool PointInRect(RECT r, int x, int y) =>
        x >= r.left && x < r.right && y >= r.top && y < r.bottom;

    private void ResizeWindowAtSplitter(int deltaPx, bool vertical)
    {
        _dragInProgress = true;
        App.Monitor?.SuspendForDrag();
        PInvoke.KillTimer(_hwnd, TimerId.Animation);
        PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_HIDE);
        _state = AnimState.Hidden;
        _opacity = 0f;
        _active = false;

        // Drag the splitter itself: works for in-app splitters and window borders alike.
        // Runs off the UI thread so the message pump stays responsive during the drag.
        Point start = _splitterPos;
        Point end = vertical
            ? new Point(start.X, start.Y + deltaPx)
            : new Point(start.X + deltaPx, start.Y);
        HWND hwnd = _hwnd;
        Task.Run(() =>
        {
            try
            {
                DragSplitter(start, end);
            }
            finally
            {
                if (!PInvoke.PostMessage(hwnd, OverlayMessage.ResizeDragFinished, default, default))
                    AppLog.WriteLine($"[OverlayWindow] Failed to signal drag completion: {Marshal.GetLastWin32Error()}");
            }
        });
    }

    private static void DragSplitter(Point start, Point end)
    {
        if (!PInvoke.GetCursorPos(out Point original))
        {
            AppLog.WriteLine($"[OverlayWindow] GetCursorPos failed: {Marshal.GetLastWin32Error()}");
            return;
        }

        bool pressed = false;
        bool completed = false;
        try
        {
            if (!MoveCursor(start)) return;
            Thread.Sleep(40);
            if (!SendMouseButton(MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN)) return;
            pressed = true;
            Thread.Sleep(40);

            int steps = Math.Max(1, Math.Max(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y)) / 4);
            for (int i = 1; i <= steps; i++)
            {
                Point next = new(
                    start.X + (end.X - start.X) * i / steps,
                    start.Y + (end.Y - start.Y) * i / steps);
                if (!MoveCursor(next)) return;
                Thread.Sleep(8);
            }

            Thread.Sleep(40);
            completed = true;
        }
        finally
        {
            if (pressed && !SendMouseButton(MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP))
                completed = false;
            Thread.Sleep(40);
            MoveCursor(original);
        }

        if (completed)
            AppLog.WriteLine(
                $"[OverlayWindow] Splitter drag sent: ({start.X},{start.Y}) -> ({end.X},{end.Y}).");
    }

    private static bool MoveCursor(Point point)
    {
        if (PInvoke.SetCursorPos(point.X, point.Y)) return true;
        AppLog.WriteLine($"[OverlayWindow] SetCursorPos failed: {Marshal.GetLastWin32Error()}");
        return false;
    }

    private static bool SendMouseButton(MOUSE_EVENT_FLAGS flag)
    {
        INPUT input = default;
        input.type = INPUT_TYPE.INPUT_MOUSE;
        input.Anonymous.mi.dwFlags = flag;
        if (PInvoke.SendInput([input], sizeof(INPUT)) != 0) return true;
        AppLog.WriteLine($"[OverlayWindow] SendInput failed: {Marshal.GetLastWin32Error()}");
        return false;
    }
    // ── Helpers ───────────────────────────────────────────────────────────────


    public void Dispose() => PInvoke.DestroyWindow(_hwnd);
}
