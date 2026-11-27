using System.ComponentModel;
using System.Diagnostics;

namespace AloneVpn;

internal sealed record CommandResult(int ExitCode, string Stdout, string Stderr);

/// <summary>Runs external programs. Arguments are always passed as an argv list, never through a shell.</summary>
internal static class Sys
{
    public static CommandResult Capture(IReadOnlyList<string> argv)
    {
        var psi = new ProcessStartInfo(argv[0])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in argv.Skip(1))
            psi.ArgumentList.Add(arg);

        using var process = Start(psi);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return new CommandResult(process.ExitCode, stdout.Result, stderr.Result);
    }

    public static void Check(IReadOnlyList<string> argv)
    {
        var result = Capture(argv);
        if (result.ExitCode != 0)
            throw new UserError(
                $"command failed ({result.ExitCode}): {string.Join(' ', argv)}\n{result.Stderr.Trim()}");
    }

    public static bool Succeeds(IReadOnlyList<string> argv) => Capture(argv).ExitCode == 0;

    /// <summary>Runs a program attached to our own stdin/stdout/stderr and returns its exit code.</summary>
    public static int RunInherited(IReadOnlyList<string> argv)
    {
        var psi = new ProcessStartInfo(argv[0]) { UseShellExecute = false };
        foreach (var arg in argv.Skip(1))
            psi.ArgumentList.Add(arg);

        using var process = Start(psi);
        process.WaitForExit();
        return process.ExitCode;
    }

    public static Process Start(ProcessStartInfo psi)
    {
        try
        {
            return Process.Start(psi) ?? throw new UserError($"cannot start '{psi.FileName}'");
        }
        catch (Win32Exception e)
        {
            throw new UserError($"cannot run '{psi.FileName}': {e.Message}");
        }
    }
}
