using AloneVpn.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AloneVpn.App;

/// <summary>
/// The icon beside the clock, with a small dot in its corner for the state of
/// the connection: none when nothing is connected, amber while a connection
/// is being made or mended, green while the tunnel is up. Drawn once each
/// from the app's own icon.
/// </summary>
internal sealed class TrayIcons
{
    private const int Size = 64; // the system scales it down to the size of its icons
    private const double DotRadius = 10;
    private const double GapWidth = 3; // clear space around the dot, so it reads on any icon and any taskbar

    private static readonly Color OnColor = Color.Parse("#22C083");
    private static readonly Color BusyColor = Color.Parse("#F2B84B");

    private readonly Dictionary<TrayState, WindowIcon> _icons = [];
    private readonly WindowIcon? _plain;

    /// <param name="plain">The app's icon as the window carries it: used as it is for "not connected".</param>
    public TrayIcons(WindowIcon? plain) => _plain = plain;

    public WindowIcon? For(TrayState state)
    {
        if (state == TrayState.Off)
            return _plain;
        if (_icons.TryGetValue(state, out var known))
            return known;

        WindowIcon? drawn;
        try
        {
            using var stream = new MemoryStream();
            using (var picture = Draw(state == TrayState.On ? OnColor : BusyColor))
                picture.Save(stream);
            stream.Position = 0;
            drawn = new WindowIcon(stream);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException
                                      or NotSupportedException)
        {
            drawn = _plain; // an icon without the dot is better than none
        }

        if (drawn is not null)
            _icons[state] = drawn;
        return drawn;
    }

    /// <summary>The app's icon with a dot of the given colour in its lower right corner.</summary>
    internal static RenderTargetBitmap Draw(Color dot)
    {
        using var source = new Bitmap(AssetLoader.Open(new Uri("avares://AloneVpnApp/Assets/alonevpn.ico")));
        var picture = new RenderTargetBitmap(new PixelSize(Size, Size), new Vector(96, 96));
        using var context = picture.CreateDrawingContext();

        var whole = new Rect(0, 0, Size, Size);
        var centre = new Point(Size - DotRadius - 1, Size - DotRadius - 1);
        var gap = DotRadius + GapWidth;
        var around = new CombinedGeometry(
            GeometryCombineMode.Exclude,
            new RectangleGeometry(whole),
            new EllipseGeometry(new Rect(centre.X - gap, centre.Y - gap, gap * 2, gap * 2)));
        using (context.PushGeometryClip(around))
            context.DrawImage(source, new Rect(source.Size), whole);
        context.DrawEllipse(new SolidColorBrush(dot), null, centre, DotRadius, DotRadius);
        return picture;
    }
}
