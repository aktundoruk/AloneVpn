using Avalonia;
using System;

namespace AloneVpn.App;

sealed class Program
{
    /// <summary>Tells this copy when the user starts the app again while it is already running.</summary>
    internal static SingleInstance? Instance { get; private set; }

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        using var instance = SingleInstance.TryAcquire(InstanceName());
        if (instance is null)
            return; // already running; that copy has been asked to show its window

        Instance = instance;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>
    /// The demo mode runs beside the real app under a name of its own; a run
    /// that only takes a picture of itself and exits is never a second copy.
    /// </summary>
    private static string? InstanceName()
    {
        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_SNAPSHOT") is { Length: > 0 })
            return null;
        return Environment.GetEnvironmentVariable("ALONEVPN_APP_DEMO") is { Length: > 0 }
            ? "AloneVpnApp.Demo"
            : "AloneVpnApp";
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    // Note for Linux: Avalonia 12 loads libICE and libSM unconditionally (its
    // EnableSessionManagement option does not prevent that), so they are a
    // prerequisite there: packages libice6 and libsm6 on Debian/Ubuntu.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
