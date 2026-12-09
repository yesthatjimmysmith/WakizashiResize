using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace WakizashiResize.Tests;

public class TrayMenuTests
{
    [Fact]
    public void ContextMenu_ContainsCommandsForBuildConfiguration()
    {
        using var menu = TrayManager.CreateContextMenu();
        IntPtr handle = menu.DangerousGetHandle();
        Assert.NotEqual(IntPtr.Zero, handle);

#if DEBUG
        Assert.Equal(3, GetMenuItemCount(handle));
        Assert.Equal("Settings", GetItemText(handle, 0));
        Assert.Equal("Exit", GetItemText(handle, 2));
#else
        Assert.Equal(1, GetMenuItemCount(handle));
        Assert.Equal("Exit", GetItemText(handle, 0));
#endif
    }

    private static string GetItemText(IntPtr menu, uint position)
    {
        var text = new StringBuilder(128);
        Assert.True(GetMenuString(menu, position, text, text.Capacity, 0x400) > 0);
        return text.ToString();
    }

    [DllImport("user32.dll")]
    private static extern int GetMenuItemCount(IntPtr menu);

    [DllImport("user32.dll", EntryPoint = "GetMenuStringW", CharSet = CharSet.Unicode)]
    private static extern int GetMenuString(IntPtr menu, uint item, StringBuilder text, int maxCount, uint flags);
}
