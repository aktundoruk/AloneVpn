namespace AloneVpn.Windows;

internal static class WindowsPaths
{
    public static string StateDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AloneVpn");

    public static string PidFile => Path.Combine(StateDir, "up.pid");
    public static string StateFile => Path.Combine(StateDir, "state.json");

    /// <summary>Signalled by `alonevpn down` to make the running `alonevpn up` stop.</summary>
    public const string StopEventName = @"Global\AloneVpn.Stop";
}
