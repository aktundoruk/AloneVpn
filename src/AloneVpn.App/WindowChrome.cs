using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Media;

namespace AloneVpn.App;

/// <summary>
/// Makes the system's title bar take the colour of the window under it
/// (Windows 11), so the window reads as one surface. The title bar itself
/// stays the system's own: dragging, snapping and the three buttons behave
/// as everywhere else. Older systems keep their usual title bar.
/// </summary>
internal static class WindowChrome
{
    private const int CaptionColorAttribute = 35; // DWMWA_CAPTION_COLOR

    /// <summary>Keeps the title bar of <paramref name="window"/> in the colour of the named brush, in both themes.</summary>
    public static void MatchCaption(Window window, string brushKey)
    {
        window.Opened += (_, _) => Apply(window, brushKey);
        window.ActualThemeVariantChanged += (_, _) => Apply(window, brushKey);
    }

    private static void Apply(Window window, string brushKey)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;
        if (window.TryGetPlatformHandle()?.Handle is not { } handle || handle == 0)
            return;
        if (!window.TryFindResource(brushKey, window.ActualThemeVariant, out var found)
            || found is not ISolidColorBrush brush)
            return;

        var color = brush.Color;
        var colorRef = color.R | color.G << 8 | color.B << 16; // COLORREF: 0x00BBGGRR
        _ = DwmSetWindowAttribute(handle, CaptionColorAttribute, ref colorRef, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
