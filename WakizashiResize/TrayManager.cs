using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Reflection;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WakizashiResize;

/// <summary>
/// Adds a system-tray icon with an Exit command and Debug-only Settings.
/// </summary>
internal sealed class TrayManager
{
    internal const uint CallbackMessage = PInvoke.WM_APP + 1;
    private const uint MenuExit     = 2;

    private readonly AppConfig _cfg;
    private readonly HWND _hwnd;
    private NOTIFYICONDATAW _nid;
    private HICON _customIcon;

    internal TrayManager(AppConfig cfg, HWND hwnd)
    {
        _cfg  = cfg;
        _hwnd = hwnd;
    }

    internal void Show()
    {
        _customIcon = CreateSamuraiSwordIcon();
        
        _nid = new NOTIFYICONDATAW
        {
            cbSize           = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd             = _hwnd,
            uID              = 1,
            uFlags           = NOTIFY_ICON_DATA_FLAGS.NIF_ICON |
                               NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE |
                               NOTIFY_ICON_DATA_FLAGS.NIF_TIP,
            uCallbackMessage = CallbackMessage,
            hIcon            = _customIcon,
        };

        // Tooltip — max 128 chars
        CopyTooltip(ref _nid, "Wakizashi Resize");

        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, _nid);
    }

    internal void Remove()
    {
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, _nid);
        if (_customIcon != HICON.Null)
        {
            PInvoke.DestroyIcon(_customIcon);
            _customIcon = HICON.Null;
        }
    }

    /// <summary>
    /// Call from WndProc when msg == CallbackMsg.
    /// lParam low word = notification code (e.g. WM_RBUTTONUP).
    /// </summary>
    internal void HandleCallback(LPARAM lParam)
    {
        uint notif = (uint)(lParam.Value & 0xFFFF);
        AppLog.WriteLine($"[Tray] Notification received: 0x{notif:X}.");

        if (notif == PInvoke.WM_RBUTTONUP || notif == PInvoke.WM_CONTEXTMENU)
            ShowContextMenu();
    }

    private void ShowContextMenu()
    {
        using var menu2 = CreateContextMenu();

        // Required so the menu closes when focus is lost
        PInvoke.SetForegroundWindow(_hwnd);

        PInvoke.GetCursorPos(out Point pt);
        // Returns BOOL; with TPM_RETURNCMD the wrapped int IS the command ID
       unsafe
       {
            BOOL raw = PInvoke.TrackPopupMenu(
            menu2,
            TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON,
            pt.X, pt.Y, 0, _hwnd, null);

            uint command = (uint)raw.Value;
            AppLog.WriteLine($"[Tray] Context-menu command selected: {command}.");
            switch (command)
            {
            case MenuExit:
                AppLog.WriteLine("[Tray] Exit selected.");
                PInvoke.PostQuitMessage(0);
                break;
            }
       }
    }

    internal static MenuSafeHandle CreateContextMenu()
    {
        var menu = new MenuSafeHandle(PInvoke.CreatePopupMenu());
        PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, 0, "Wakizashi Resize");
        PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
        PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, MenuExit, "Exit");
        return menu;
    }

    /// <summary>
    /// Wraps a raw HMENU in a SafeHandle so CsWin32's AppendMenu/TrackPopupMenu
    /// overloads resolve, and DestroyMenu is called automatically on dispose.
    /// </summary>
    internal sealed class MenuSafeHandle : SafeHandle
    {
        
        unsafe internal MenuSafeHandle(HMENU h) : base(IntPtr.Zero, ownsHandle: true) =>
            SetHandle((nint)h.Value);
        
        public override bool IsInvalid => handle == IntPtr.Zero;

        protected override bool ReleaseHandle()
        {
            PInvoke.DestroyMenu(new HMENU(handle));
            return true;
        }

        // Implicit so it can be passed where raw HMENU is expected
        public static implicit operator HMENU(MenuSafeHandle h) =>
            new HMENU(h.DangerousGetHandle());
    }

    private static HICON CreateSamuraiSwordIcon()
    {
        using Stream stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WakizashiResize.icon.png")
            ?? throw new InvalidOperationException("Embedded tray icon was not found.");
        using var source = new Bitmap(stream);
        using var bitmap = new Bitmap(source, new Size(32, 32));
        return new HICON(bitmap.GetHicon());
    }

    private static unsafe void CopyTooltip(ref NOTIFYICONDATAW nid, string text)
    {
        fixed (char* dst = nid.szTip.Value)
        {
            int len = Math.Min(text.Length, 127);
            text.AsSpan(0, len).CopyTo(new System.Span<char>(dst, 128));
            dst[len] = '\0';
        }
    }
}
