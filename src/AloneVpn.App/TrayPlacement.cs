using Avalonia;
using Avalonia.Controls;

namespace AloneVpn.App;

/// <summary>
/// Puts a small window where the system's own panels open: in the corner of
/// the screen beside the clock, clear of the taskbar. Avalonia does not tell
/// where the icon itself is, and Windows 11 opens its panels in the corner
/// whatever was clicked, so the corner it is.
/// </summary>
internal static class TrayPlacement
{
    public static void Place(Window window)
    {
        var screen = window.Screens.Primary ?? window.Screens.All.FirstOrDefault();
        if (screen is null)
            return;

        // Positions are in device pixels, sizes in the window's own units.
        var area = screen.WorkingArea;
        var width = (int)Math.Ceiling(window.Bounds.Width * screen.Scaling);
        var height = (int)Math.Ceiling(window.Bounds.Height * screen.Scaling);
        if (width == 0 || height == 0)
            return;

        // A taskbar along the top edge has the clock up there.
        var taskbarOnTop = area.Y > screen.Bounds.Y;
        var position = new PixelPoint(
            area.Right - width,
            taskbarOnTop ? area.Y : area.Bottom - height);
        if (window.Position != position)
            window.Position = position;
    }
}
