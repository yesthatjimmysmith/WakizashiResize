using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using FlaUI.Core;
using FlaUI.Core.Input;
using Xunit;

namespace WakizashiResize.Tests
{
    public class OverlayWindowTests : IDisposable
    {
        private const uint TrayCallbackMessage = 0x8001;
        private const uint ResizeActiveMessage = 0x8002;
        private const uint ResizeGoneMessage = 0x8003;
        private const uint RightButtonUp = 0x0205;
        private FlaUI.Core.Application _app;
        private string _appWorkingDirectory;
        private bool _disposed = false;

        [Theory]
        [InlineData(null)]
        [InlineData(false)]
        public async Task DisabledLogging_DoesNotChangeExistingLog(bool? enabled)
        {
            string path = GetDebugLogPath();
            byte[] original = File.Exists(path) ? File.ReadAllBytes(path) : null;

            StartApp(enabled);
            Assert.True(await WaitForOverlayWindow(), "The app should start with logging disabled");
            _app.Close();
            _app = null;
            Assert.True(await WaitForOverlayWindowClosed(), "The app should exit");

            Assert.Equal(original is not null, File.Exists(path));
            if (original is not null)
                Assert.Equal(original, File.ReadAllBytes(path));
        }

        [Fact]
        public async Task HoverOverBorderWindow_ShowsResizeWidgets()
        {
            StartApp();
            using var target = TargetWindow.Launch();
            RECT windowRect = GetWindowRectOrThrow(target.Handle);

            int borderX = windowRect.Right - 2;
            int borderY = windowRect.Top + (windowRect.Bottom - windowRect.Top) / 2;
            Mouse.MoveTo(new Point(borderX, borderY));

            Assert.True(
                await WaitForCursor(System.Windows.Forms.Cursors.SizeWE.Handle),
                "The window border should set the system resize cursor");
            Assert.True(await WaitForOverlayVisible(), "Overlay window should be visible when hovering over border");
        }

        [Fact]
        public async Task App_ShowsResizeWidgetsPromptlyWhenCursorChangesToResize()
        {
            using var target = TargetWindow.Launch();
            RECT windowRect = GetWindowRectOrThrow(target.Handle);

            int centerX = windowRect.Left + (windowRect.Right - windowRect.Left) / 2;
            int centerY = windowRect.Top + (windowRect.Bottom - windowRect.Top) / 2;
            var center = new Point(centerX, centerY);
            Mouse.MoveTo(center);

            StartApp();
            Assert.True(await WaitForOverlayWindow(), "The app should finish creating its monitor window");
            Assert.True(
                await WaitForLogEntry("[Program] Message loop started."),
                "The app should enter its message loop before the cursor transition");
            await Task.Delay(100);
            Assert.False(IsOverlayVisible(), "The app should not show widgets for the default cursor");

            const int maxTransitionMs = 250;
            var transitionTimer = Stopwatch.StartNew();
            target.SetCursor(System.Windows.Forms.Cursors.SizeWE);
            SetCursorPos(centerX + 4, centerY);
            await Task.Delay(20);
            SetCursorPos(centerX, centerY);

            nint resizeCursor = System.Windows.Forms.Cursors.SizeWE.Handle;
            Assert.True(
                await WaitForCursor(resizeCursor, maxTransitionMs),
                "The target window should change the system cursor to a resize cursor");

            const int maxDisplayMs = 100;
            var displayTimer = Stopwatch.StartNew();
            Assert.True(
                await WaitForOverlayVisible(maxDisplayMs),
                $"The app should show widgets within {maxDisplayMs} ms of detecting the cursor change");
            RECT overlayRect = GetWindowRectOrThrow(FindOverlayWindow());
            Assert.True(
                centerX >= overlayRect.Left && centerX < overlayRect.Right &&
                centerY >= overlayRect.Top && centerY < overlayRect.Bottom,
                $"Overlay should be positioned around the cursor; overlay=({overlayRect.Left},{overlayRect.Top},{overlayRect.Right},{overlayRect.Bottom}), cursor=({centerX},{centerY})");
            Assert.True(
                await WaitForLogEntry("[OverlayWindow] Both button borders submitted:"),
                $"Both buttons should submit nontransparent pixels to UpdateLayeredWindow; inspect {GetDebugLogPath()}");
            Assert.True(
                displayTimer.Elapsed < TimeSpan.FromMilliseconds(maxDisplayMs),
                $"Resize widgets appeared after {displayTimer.Elapsed.TotalMilliseconds:F0} ms of detection");
            Assert.True(
                transitionTimer.Elapsed < TimeSpan.FromMilliseconds(maxTransitionMs),
                $"Resize widgets appeared after {transitionTimer.Elapsed.TotalMilliseconds:F0} ms of the cursor transition");
            Assert.True(
                await WaitForLogEntry("resizeMatch=True"),
                $"The resize cursor match should be logged to {GetDebugLogPath()}");
            Assert.True(
                await WaitForLogEntry("[OverlayWindow] Window shown"),
                $"The overlay display should be logged to {GetDebugLogPath()}");
        }

        [Fact]
        public async Task App_RendersBothResizeButtonsWhenResizeEventIsPosted()
        {
            using var target = TargetWindow.Launch();
            RECT targetRect = GetWindowRectOrThrow(target.Handle);
            int centerX = targetRect.Left + (targetRect.Right - targetRect.Left) / 2;
            int centerY = targetRect.Top + (targetRect.Bottom - targetRect.Top) / 2;

            StartApp();
            Assert.True(await WaitForOverlayWindow(), "The app should finish creating its monitor window");
            Assert.True(
                await WaitForLogEntry("[Program] Message loop started."),
                "The app should enter its message loop before the resize event");

            nint overlayWindow = FindOverlayWindow();
            nint packedPoint = new(((centerY & 0xFFFF) << 16) | (centerX & 0xFFFF));
            Assert.True(
                PostMessage(overlayWindow, ResizeActiveMessage, nint.Zero, packedPoint),
                "The resize event should be delivered to the overlay window");
            Assert.True(await WaitForOverlayVisible(), "The resize event should show the overlay");

            RECT overlayRect = GetWindowRectOrThrow(overlayWindow);
            Assert.True(
                centerX >= overlayRect.Left && centerX < overlayRect.Right &&
                centerY >= overlayRect.Top && centerY < overlayRect.Bottom,
                $"Overlay should be positioned around the resize point; overlay=({overlayRect.Left},{overlayRect.Top},{overlayRect.Right},{overlayRect.Bottom}), point=({centerX},{centerY})");
            Assert.True(
                await WaitForLogEntry("[OverlayWindow] Both button borders submitted:"),
                $"Both buttons should submit nontransparent pixels to UpdateLayeredWindow; inspect {GetDebugLogPath()}");
        }

        [Fact]
        public async Task HoverOverResizeButtons_ShowsHandCursor()
        {
            using var target = TargetWindow.Launch();
            RECT targetRect = GetWindowRectOrThrow(target.Handle);
            int centerX = targetRect.Left + (targetRect.Right - targetRect.Left) / 2;
            int centerY = targetRect.Top + (targetRect.Bottom - targetRect.Top) / 2;
            Mouse.MoveTo(new Point(centerX, centerY));

            StartApp();
            Assert.True(await WaitForOverlayWindow(), "The app should finish creating its monitor window");
            Assert.True(await WaitForLogEntry("[Program] Message loop started."), "The message loop should start");
            nint overlay = FindOverlayWindow();
            nint packedPoint = new(((centerY & 0xFFFF) << 16) | (centerX & 0xFFFF));
            Assert.True(PostMessage(overlay, ResizeActiveMessage, nint.Zero, packedPoint));
            Assert.True(await WaitForOverlayVisible(), "The overlay should be visible");
            Assert.True(await WaitForLogEntry("[OverlayWindow] Both button borders submitted:"),
                "Both buttons should be rendered");

            RECT rect = GetWindowRectOrThrow(overlay);
            int buttonY = rect.Top + (rect.Bottom - rect.Top) / 2;
            Mouse.MoveTo(new Point(rect.Left + 20, buttonY));
            Assert.True(await WaitForCursor(System.Windows.Forms.Cursors.Hand.Handle),
                "The left button should show the hand cursor");

            Mouse.MoveTo(new Point(rect.Right - 20, buttonY));
            Assert.True(await WaitForCursor(System.Windows.Forms.Cursors.Hand.Handle),
                "The right button should show the hand cursor");

            Mouse.MoveTo(new Point(centerX, centerY));
            Assert.True(await WaitForCursor(System.Windows.Forms.Cursors.Default.Handle),
                "The transparent gap should show the underlying window's cursor");
        }

        [Fact]
        public async Task TrayExitCommand_ClosesApplication()
        {
            StartApp();
            Assert.True(await WaitForOverlayWindow(), "The app should finish creating its monitor window");

            Assert.True(
                PostMessage(FindOverlayWindow(), TrayCallbackMessage, 1, (nint)RightButtonUp),
                "The tray callback should be delivered to the app window");
            Assert.True(await WaitForWindow("#32768"), "The tray context menu should open");

            nint menuWindow = FindWindow("#32768", null);
            RECT menuRect = GetWindowRectOrThrow(menuWindow);
            SetCursorPos(
                menuRect.Left + (menuRect.Right - menuRect.Left) / 2,
                menuRect.Bottom - 10);
            await Task.Delay(50);
            Mouse.Click();

            Assert.True(await WaitForLogEntry("[Tray] Exit selected."), "The tray Exit command should be selected");
            Assert.True(await WaitForOverlayWindowClosed(), "Choosing Exit should close the app");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ClickResizeArrow_ResizesWindow(bool holdButton)
        {
            using var target = TargetWindow.Launch();
            RECT windowRect = GetWindowRectOrThrow(target.Handle);

            StartApp();
            Assert.True(await WaitForOverlayWindow(), "The app should finish creating its monitor window");
            Assert.True(
                await WaitForLogEntry("[Program] Message loop started."),
                "The app should enter its message loop before the resize event");

            int borderX = windowRect.Right - 2;
            int borderY = windowRect.Top + (windowRect.Bottom - windowRect.Top) / 2;
            Mouse.MoveTo(new Point(borderX, borderY));
            Assert.True(
                await WaitForCursor(System.Windows.Forms.Cursors.SizeWE.Handle),
                "The window border should display its resize cursor");
            Assert.True(await WaitForOverlayVisible(), "Overlay window should be visible before clicking a resize arrow");
            Assert.True(
                await WaitForLogEntry("[OverlayWindow] Both button borders submitted:"),
                "The overlay buttons should be rendered before clicking");

            nint overlayWindow = FindOverlayWindow();
            RECT overlayRect = GetWindowRectOrThrow(overlayWindow);

            int buttonCenterX = overlayRect.Right - 20;
            int buttonCenterY = overlayRect.Top + (overlayRect.Bottom - overlayRect.Top) / 2;

            Assert.True(
                SetCursorPos(buttonCenterX, buttonCenterY),
                "The pointer should move to the grow button");
            Assert.True(
                await WaitForCursorPosition(new Point(buttonCenterX, buttonCenterY)),
                "The pointer should reach the grow button before clicking");
            if (holdButton)
            {
                Mouse.Down(MouseButton.Left);
                try
                {
                    await Task.Delay(600);
                    Assert.True(
                        await WaitForCursorPosition(new Point(buttonCenterX, buttonCenterY), 100),
                        "The pointer should not move to the splitter while the button is held");
                    RECT heldRect = GetWindowRectOrThrow(target.Handle);
                    Assert.Equal(windowRect.Right - windowRect.Left, heldRect.Right - heldRect.Left);
                }
                finally
                {
                    Mouse.Up(MouseButton.Left);
                }
            }
            else
            {
                Mouse.Click();
            }
            Assert.True(
                await WaitForLogEntry("[OverlayWindow] Resize button clicked: side=right"),
                "The overlay should receive the grow-button click");
            Assert.True(
                await WaitForLogEntry("[OverlayWindow] Splitter drag sent:"),
                "The app should send a drag to the splitter point");

            var resizeTimer = Stopwatch.StartNew();
            RECT newWindowRect;
            do
            {
                newWindowRect = GetWindowRectOrThrow(target.Handle);
                if (newWindowRect.Right - newWindowRect.Left > windowRect.Right - windowRect.Left)
                    break;
                await Task.Delay(20);
            } while (resizeTimer.Elapsed < TimeSpan.FromSeconds(3));

            Assert.True(
                newWindowRect.Right - newWindowRect.Left == windowRect.Right - windowRect.Left + 50,
                $"Clicking the grow button should increase window width by 50 pixels; before={windowRect.Right - windowRect.Left}, after={newWindowRect.Right - newWindowRect.Left}");
            Assert.True(
                await WaitForLogEntry("[OverlayWindow] Resize drag finished; waiting for fresh pointer movement."),
                "The resize drag should complete");

            nint stalePoint = new(((borderY & 0xFFFF) << 16) | (borderX & 0xFFFF));
            Assert.True(
                PostMessage(overlayWindow, ResizeActiveMessage, (nint)(1 << 8), stalePoint),
                "A queued pre-drag detection should be delivered");
            await Task.Delay(500);
            Assert.False(IsOverlayVisible(), "The buttons should remain hidden after resize, including for stale detections");

            int newBorderX = newWindowRect.Right - 2;
            Mouse.MoveTo(new Point(newBorderX, borderY));
            Assert.True(await WaitForOverlayVisible(), "The buttons should reappear on a fresh border hover");
            RECT newOverlayRect = GetWindowRectOrThrow(overlayWindow);
            Assert.Equal(newBorderX, newOverlayRect.Left + (newOverlayRect.Right - newOverlayRect.Left) / 2);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ClickResizeArrow_ResizesInAppSplitter(bool vertical)
        {
            using var target = TargetWindow.Launch(withSplitter: true, verticalSplitter: vertical);
            Point splitter = target.GetSplitterPoint();
            int originalDistance = target.GetSplitterDistance();

            StartApp();
            Assert.True(await WaitForOverlayWindow(), "The app should finish creating its monitor window");
            Assert.True(
                await WaitForLogEntry("[Program] Message loop started."),
                "The app should enter its message loop before the resize event");
            nint packedPoint = new(((splitter.Y & 0xFFFF) << 16) | (splitter.X & 0xFFFF));
            Assert.True(
                PostMessage(FindOverlayWindow(), ResizeActiveMessage, vertical ? 1 : 0, packedPoint),
                "The resize event should be delivered to the overlay window");
            Assert.True(await WaitForOverlayVisible(), "The overlay should be visible before clicking");
            Assert.True(
                await WaitForLogEntry("[OverlayWindow] Both button borders submitted:"),
                "The overlay buttons should be rendered before clicking");

            RECT overlay = GetWindowRectOrThrow(FindOverlayWindow());
            Mouse.MoveTo(new Point(overlay.Right - 20, overlay.Top + (overlay.Bottom - overlay.Top) / 2));
            Mouse.Click();
            Assert.True(await WaitForLogEntry("[OverlayWindow] Splitter drag sent:"),
                "The app should send a drag to the splitter");

            Assert.Equal(originalDistance + 50, target.GetSplitterDistance());
            Assert.True(
                await WaitForLogEntry("[OverlayWindow] Resize drag finished; waiting for fresh pointer movement."),
                "The resize drag should complete");
            await Task.Delay(500);
            Assert.False(IsOverlayVisible(), "The buttons should remain hidden after resizing the splitter");
        }

        [Fact]
        public async Task NewResizeHover_RepositionsVisibleOverlay()
        {
            using var target = TargetWindow.Launch();
            RECT targetRect = GetWindowRectOrThrow(target.Handle);
            int x = targetRect.Left + (targetRect.Right - targetRect.Left) / 2;
            int y = targetRect.Top + (targetRect.Bottom - targetRect.Top) / 2;
            Mouse.MoveTo(new Point(x, y));

            StartApp();
            Assert.True(await WaitForOverlayWindow(), "The app should finish creating its monitor window");
            nint overlay = FindOverlayWindow();
            nint firstPoint = new(((y & 0xFFFF) << 16) | (x & 0xFFFF));
            Assert.True(PostMessage(overlay, ResizeActiveMessage, nint.Zero, firstPoint));
            Assert.True(await WaitForOverlayVisible(), "The first hover should show the overlay");
            Assert.True(PostMessage(overlay, ResizeGoneMessage, nint.Zero, nint.Zero));
            Assert.True(await WaitForLogEntry("[OverlayWindow] OnResizeCursorGone:"),
                "The first hover should end");

            int nextX = x + 120;
            nint nextPoint = new(((y & 0xFFFF) << 16) | (nextX & 0xFFFF));
            Assert.True(PostMessage(overlay, ResizeActiveMessage, nint.Zero, nextPoint));
            var timer = Stopwatch.StartNew();
            RECT rect;
            do
            {
                rect = GetWindowRectOrThrow(overlay);
                if (rect.Left + (rect.Right - rect.Left) / 2 == nextX) break;
                await Task.Delay(10);
            } while (timer.Elapsed < TimeSpan.FromSeconds(2));
            Assert.Equal(nextX, rect.Left + (rect.Right - rect.Left) / 2);
        }

        [Fact]
        public async Task HoverOverWindowCenter_DoesNotShowResizeWidgets()
        {
            using var target = TargetWindow.Launch();
            RECT windowRect = GetWindowRectOrThrow(target.Handle);

            int centerX = windowRect.Left + (windowRect.Right - windowRect.Left) / 2;
            int centerY = windowRect.Top + (windowRect.Bottom - windowRect.Top) / 2;
            Mouse.MoveTo(new Point(centerX, centerY));

            StartApp();
            Assert.True(await WaitForOverlayWindow(), "The app should finish creating its monitor window");
            await Task.Delay(100);
            Assert.False(IsOverlayVisible(), "Overlay window should not be visible when hovering over center");
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    _app?.Close();
                    if (_appWorkingDirectory is not null)
                    {
                        File.Delete(Path.Combine(_appWorkingDirectory, "appsettings.json"));
                        Directory.Delete(_appWorkingDirectory);
                    }
                }
                _disposed = true;
            }
        }

        private sealed class TargetWindow : IDisposable
        {
            private readonly Thread _thread;
            private readonly System.Windows.Forms.Form _form;
            private readonly System.Windows.Forms.SplitContainer _splitter;

            private TargetWindow(Thread thread, System.Windows.Forms.Form form, System.Windows.Forms.SplitContainer splitter)
            {
                _thread = thread;
                _form = form;
                _splitter = splitter;
                Handle = form.Handle;
            }

            public nint Handle { get; }

            public static TargetWindow Launch(bool withSplitter = false, bool verticalSplitter = false)
            {
                var ready = new ManualResetEventSlim();
                System.Windows.Forms.Form form = null;
                System.Windows.Forms.SplitContainer splitter = null;

                var thread = new Thread(() =>
                {
                    form = new System.Windows.Forms.Form
                    {
                        Text = "WakizashiResizeTestTarget",
                        StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                        Location = new Point(240, 240),
                        Size = new Size(900, 520),
                        Cursor = System.Windows.Forms.Cursors.Default
                    };

                    if (withSplitter)
                    {
                        splitter = new System.Windows.Forms.SplitContainer
                        {
                            Dock = System.Windows.Forms.DockStyle.Fill,
                            Orientation = verticalSplitter
                                ? System.Windows.Forms.Orientation.Horizontal
                                : System.Windows.Forms.Orientation.Vertical,
                            SplitterWidth = 8,
                        };
                        form.Controls.Add(splitter);
                    }

                    form.Shown += (_, _) => ready.Set();
                    System.Windows.Forms.Application.Run(form);
                });

                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();

                Assert.True(ready.Wait(5000), "Target window should be shown");
                Assert.NotNull(form);
                Assert.NotEqual(nint.Zero, form.Handle);

                SetForegroundWindow(form.Handle);
                return new TargetWindow(thread, form, splitter);
            }

            public Point GetSplitterPoint() => (Point)_form.Invoke(new Func<Point>(() =>
            {
                Rectangle rect = _splitter.SplitterRectangle;
                return _splitter.PointToScreen(new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2));
            }));

            public int GetSplitterDistance() =>
                (int)_form.Invoke(new Func<int>(() => _splitter.SplitterDistance));

            public void SetCursor(System.Windows.Forms.Cursor cursor)
            {
                var cursorSet = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _form.BeginInvoke(new Action(() =>
                {
                    _form.Cursor = cursor;
                    cursorSet.TrySetResult(true);
                }));
                Assert.True(cursorSet.Task.Wait(TimeSpan.FromSeconds(5)), "Target window should apply its cursor change");
            }

            public void Dispose()
            {
                if (!_form.IsDisposed)
                {
                    _form.BeginInvoke(new Action(_form.Close));
                }

                _thread.Join(5000);
            }
        }

        private static async Task<bool> WaitForOverlayVisible(int timeoutMs = 3000)
        {
            var stopwatch = Stopwatch.StartNew();
            do
            {
                if (IsOverlayVisible()) return true;
                await Task.Delay(5);
            } while (stopwatch.ElapsedMilliseconds < timeoutMs);

            return IsOverlayVisible();
        }

        private static async Task<bool> WaitForOverlayWindow(int timeoutMs = 5000)
        {
            var stopwatch = Stopwatch.StartNew();
            do
            {
                if (FindOverlayWindow() != nint.Zero) return true;
                await Task.Delay(5);
            } while (stopwatch.ElapsedMilliseconds < timeoutMs);

            return FindOverlayWindow() != nint.Zero;
        }

        private static async Task<bool> WaitForWindow(string className, int timeoutMs = 2000)
        {
            var stopwatch = Stopwatch.StartNew();
            do
            {
                if (FindWindow(className, null) != nint.Zero) return true;
                await Task.Delay(5);
            } while (stopwatch.ElapsedMilliseconds < timeoutMs);

            return FindWindow(className, null) != nint.Zero;
        }

        private static async Task<bool> WaitForOverlayWindowClosed(int timeoutMs = 3000)
        {
            var stopwatch = Stopwatch.StartNew();
            do
            {
                if (FindOverlayWindow() == nint.Zero) return true;
                await Task.Delay(5);
            } while (stopwatch.ElapsedMilliseconds < timeoutMs);

            return FindOverlayWindow() == nint.Zero;
        }

        private static async Task<bool> WaitForLogEntry(string text, int timeoutMs = 1000)
        {
            var stopwatch = Stopwatch.StartNew();
            do
            {
                string path = GetDebugLogPath();
                if (File.Exists(path))
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(stream);
                    if (reader.ReadToEnd().Contains(text, StringComparison.Ordinal)) return true;
                }

                await Task.Delay(5);
            } while (stopwatch.ElapsedMilliseconds < timeoutMs);

            return false;
        }

        private static string GetDebugLogPath() =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WakizashiResize",
                "debug.log");

        private void StartApp(bool? loggingEnabled = true)
        {
            string appDirectory = Path.Combine(AppContext.BaseDirectory, "WakizashiResizeApp");
            _appWorkingDirectory = Path.Combine(Path.GetTempPath(), $"WakizashiResizeTests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_appWorkingDirectory);
            string config = loggingEnabled.HasValue
                ? $"{{\"loggingEnabled\":{loggingEnabled.Value.ToString().ToLowerInvariant()}}}"
                : "{}";
            File.WriteAllText(Path.Combine(_appWorkingDirectory, "appsettings.json"), config);
            _app = FlaUI.Core.Application.Launch(new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.Combine(appDirectory, "WakizashiResize.exe"),
                WorkingDirectory = _appWorkingDirectory,
                UseShellExecute = false
            });
        }

        private static async Task<bool> WaitForCursor(nint expectedCursor, int timeoutMs = 1500)
        {
            var stopwatch = Stopwatch.StartNew();
            do
            {
                var cursorInfo = new CURSORINFO
                {
                    Size = (uint)Marshal.SizeOf<CURSORINFO>()
                };

                if (GetCursorInfo(ref cursorInfo) && cursorInfo.Cursor == expectedCursor)
                {
                    return true;
                }

                await Task.Delay(5);
            } while (stopwatch.ElapsedMilliseconds < timeoutMs);

            return false;
        }

        private static async Task<bool> WaitForCursorPosition(Point expectedPosition, int timeoutMs = 1500)
        {
            var stopwatch = Stopwatch.StartNew();
            do
            {
                var cursorInfo = new CURSORINFO
                {
                    Size = (uint)Marshal.SizeOf<CURSORINFO>()
                };

                if (GetCursorInfo(ref cursorInfo) &&
                    Math.Abs(cursorInfo.Position.X - expectedPosition.X) <= 2 &&
                    Math.Abs(cursorInfo.Position.Y - expectedPosition.Y) <= 2)
                {
                    return true;
                }

                await Task.Delay(5);
            } while (stopwatch.ElapsedMilliseconds < timeoutMs);

            return false;
        }

        private static bool IsOverlayVisible()
        {
            nint hwnd = FindOverlayWindow();
            return hwnd != nint.Zero && IsWindowVisible(hwnd);
        }

        private static nint FindOverlayWindow() =>
            FindWindow("WakizashiResize.Overlay", null);

        private static RECT GetWindowRectOrThrow(nint hwnd)
        {
            Assert.NotEqual(nint.Zero, hwnd);
            Assert.True(GetWindowRect(hwnd, out RECT rect), "Expected window rect to be available");
            return rect;
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern nint FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(nint hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(nint hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetCursorInfo(ref CURSORINFO cursorInfo);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
        private static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct CURSORINFO
        {
            public uint Size;
            public uint Flags;
            public nint Cursor;
            public System.Drawing.Point Position;
        }

        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }
    }
}
