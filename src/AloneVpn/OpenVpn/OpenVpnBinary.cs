using System.Text.RegularExpressions;

namespace AloneVpn.OpenVpn;

internal static partial class OpenVpnBinary
{
    public static string Locate(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            if (!File.Exists(configuredPath))
                throw new UserError($"openvpn binary not found: {configuredPath}");
            return Path.GetFullPath(configuredPath);
        }

        var exe = OperatingSystem.IsWindows() ? "openvpn.exe" : "openvpn";
        var dirs = new List<string>();
        // On macOS AloneVpn carries its own openvpn (scripts/build-openvpn-macos.sh),
        // next to the alonevpn program; that copy wins over anything installed.
        if (OperatingSystem.IsMacOS() && Path.GetDirectoryName(Environment.ProcessPath) is { Length: > 0 } own)
            dirs.Add(own);
        dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        if (OperatingSystem.IsWindows())
            // Where its installer puts it. Not always on C:, so Windows is asked. A folder of the user's own
            // choice is not looked up: the service runs this file with full privileges, and outside
            // Program Files an ordinary user may be able to replace it.
            dirs.Add(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenVPN", "bin"));
        else
            // The last two are where Homebrew puts it on macOS (Apple Silicon, Intel); a service has no user PATH.
            dirs.AddRange(["/usr/sbin", "/usr/local/sbin", "/sbin", "/opt/homebrew/sbin", "/opt/homebrew/bin"]);

        foreach (var dir in dirs)
        {
            var candidate = Path.Combine(dir, exe);
            if (File.Exists(candidate))
                return candidate;
        }

        throw new UserError("openvpn not found: install it or set \"openVpnPath\" in the config");
    }

    public static Version GetVersion(string openvpnPath)
    {
        // `openvpn --version` exits with status 1, so only the text matters.
        var output = Sys.Capture([openvpnPath, "--version"]).Stdout;
        return ParseVersion(output)
            ?? throw new UserError($"cannot read the OpenVPN version from '{openvpnPath} --version'");
    }

    public static Version? ParseVersion(string versionOutput)
    {
        var match = VersionRegex().Match(versionOutput);
        return match.Success
            ? new Version(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value))
            : null;
    }

    [GeneratedRegex(@"OpenVPN (\d{1,3})\.(\d{1,3})")]
    private static partial Regex VersionRegex();
}
