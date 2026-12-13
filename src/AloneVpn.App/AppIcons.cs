using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AloneVpn.App;

/// <summary>
/// Reads the icon a program file carries, for the lists of programs (Windows).
/// Asked of the system directly rather than through a drawing library, so the
/// app needs no extra package for it. Any failure simply yields no icon: the
/// list then shows the program's first letter.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class AppIcons
{
    /// <summary>Icons are read at this many pixels and shown at half of it, so they stay sharp on a scaled screen.</summary>
    private const int Pixels = 48;

    /// <summary>The first icon of the program at <paramref name="path"/>, or null.</summary>
    public static IImage? Load(string path)
    {
        var icon = nint.Zero;
        try
        {
            if (PrivateExtractIconsW(path, 0, Pixels, Pixels, out icon, out _, 1, 0) is 0 or uint.MaxValue
                || icon == nint.Zero)
                return null;
            return ToBitmap(icon);
        }
        catch (Exception e) when (e is ExternalException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            if (icon != nint.Zero)
                DestroyIcon(icon);
        }
    }

    private static Bitmap? ToBitmap(nint icon)
    {
        if (!GetIconInfo(icon, out var info))
            return null;

        var screen = GetDC(nint.Zero);
        try
        {
            if (info.Color == nint.Zero || ReadPixels(screen, info.Color) is not { } pixels)
                return null;

            // An icon from before alpha channels says what is see-through in a mask of its own.
            var hasAlpha = false;
            for (var i = 3; i < pixels.Length && !hasAlpha; i += 4)
                hasAlpha = pixels[i] != 0;
            if (!hasAlpha)
            {
                var mask = info.Mask == nint.Zero ? null : ReadPixels(screen, info.Mask);
                for (var i = 0; i < pixels.Length; i += 4)
                    pixels[i + 3] = mask is null || mask[i] == 0 ? (byte)255 : (byte)0;
            }

            var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                return new Bitmap(
                    PixelFormat.Bgra8888, AlphaFormat.Unpremul, pinned.AddrOfPinnedObject(),
                    new PixelSize(Pixels, Pixels), new Vector(96, 96), Pixels * 4);
            }
            finally
            {
                pinned.Free();
            }
        }
        finally
        {
            ReleaseDC(nint.Zero, screen);
            if (info.Color != nint.Zero)
                DeleteObject(info.Color);
            if (info.Mask != nint.Zero)
                DeleteObject(info.Mask);
        }
    }

    /// <summary>The bitmap as rows of blue, green, red, alpha from the top; null when it is not the expected size.</summary>
    private static byte[]? ReadPixels(nint screen, nint bitmap)
    {
        var header = new BitmapInfo
        {
            Size = 40,
            Width = Pixels,
            Height = -Pixels, // top row first
            Planes = 1,
            BitCount = 32,
        };
        var pixels = new byte[Pixels * Pixels * 4];
        return GetDIBits(screen, bitmap, 0, Pixels, pixels, ref header, 0) == Pixels ? pixels : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public int HotspotX;
        public int HotspotY;
        public nint Mask;
        public nint Color;
    }

    /// <summary>BITMAPINFOHEADER followed by room for the three colour masks some drivers write.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ColorsUsed;
        public int ColorsImportant;
        public int Mask0;
        public int Mask1;
        public int Mask2;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIconsW(
        string file, int index, int width, int height, out nint icon, out int id, int count, int flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIconInfo(nint icon, out IconInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint context);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(
        nint context, nint bitmap, uint start, uint lines, [Out] byte[] pixels, ref BitmapInfo info, uint usage);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint handle);
}
