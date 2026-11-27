namespace AloneVpn;

internal static class SelfCommand
{
    /// <summary>The argv prefix that starts this same program again (used for OpenVPN hooks).</summary>
    public static string[] Argv()
    {
        var process = Environment.ProcessPath
            ?? throw new UserError("cannot determine the path of the alonevpn executable");

        // Started as `dotnet alonevpn.dll` during development.
        if (Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return [process, Path.Combine(AppContext.BaseDirectory, "alonevpn.dll")];

        return [process];
    }
}
