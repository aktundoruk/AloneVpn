using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using AloneVpn.Ipc;
using AloneVpn.Service;

namespace AloneVpn.Linux;

/// <summary>
/// Starts a program inside the VPN namespace on behalf of an unprivileged
/// user. Entering a namespace needs root, the program must not run as root,
/// and it needs the user's environment to reach their desktop session. So:
/// root runs `ip netns exec`, drops to the user with `setpriv`, and only then
/// a shell takes in the user's environment and starts the program.
///
/// The environment is fed to that shell through its standard input. It is
/// never on a command line (where other users could read it), never in a
/// file, and never in the environment of a process that still runs as root
/// (where a variable such as LD_PRELOAD would be an easy way to become root):
/// the root-owned steps do not read standard input, they only pass it on.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed partial class LinuxLauncher(string ns)
{
    private const int MaxArguments = 512;
    private const int MaxEnvironmentBytes = 512 * 1024;

    // $1 = working directory, the rest = the program. Standard input = the environment.
    internal const string Script =
        "e=\"$(cat)\"; d=\"$1\"; shift; set -a; eval \"$e\"; set +a; unset e; " +
        "cd \"$d\" 2>/dev/null || cd /; exec \"$@\" </dev/null >/dev/null 2>&1";

    private readonly ConcurrentDictionary<int, Process> _running = new();

    public void Launch(CallerIdentity caller, LaunchRequest request)
    {
        if (request.Command is not { Count: > 0 and <= MaxArguments } command
            || string.IsNullOrWhiteSpace(command[0]) || command.Any(a => a is null || a.Contains('\0')))
            throw new UserError("Başlatılacak program belirtilmedi.");

        var environment = Encoding.UTF8.GetBytes(
            EnvironmentScript(request.Environment ?? new Dictionary<string, string>()));
        if (environment.Length > MaxEnvironmentBytes)
            throw new UserError("Ortam değişkenleri çok büyük.");

        var psi = new ProcessStartInfo("ip") { UseShellExecute = false, RedirectStandardInput = true };
        psi.Environment.Clear();
        psi.Environment["PATH"] = "/usr/sbin:/usr/bin:/sbin:/bin";
        foreach (var argument in Command(ns, caller, request.WorkingDirectory ?? "/", command))
            psi.ArgumentList.Add(argument);

        var process = Sys.Start(psi);
        try
        {
            process.StandardInput.BaseStream.Write(environment);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The chain ended before the shell read its input; the exit code below says why.
        }

        // The shell replaces itself with the program, so a quick non-zero exit means it never started.
        if (process.WaitForExit(500) && process.ExitCode != 0)
        {
            var code = process.ExitCode;
            process.Dispose();
            throw new UserError($"Program başlatılamadı (çıkış kodu {code}): {command[0]}");
        }

        // Keep the handle until the program ends so it is reaped properly.
        _running[process.Id] = process;
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => Forget(process.Id);
        if (process.HasExited)
            Forget(process.Id);
    }

    private void Forget(int processId)
    {
        if (_running.TryRemove(processId, out var ended))
            ended.Dispose();
    }

    internal static List<string> Command(
        string ns, CallerIdentity caller, string workingDirectory, IReadOnlyList<string> command)
    {
        var plan = new List<string> { "netns", "exec", ns };
        if (caller.UserId != 0)
            plan.AddRange(["setpriv", $"--reuid={caller.UserId}", $"--regid={caller.GroupId}", "--init-groups", "--"]);
        plan.AddRange(["/bin/sh", "-c", Script, "alonevpn-launch", workingDirectory]);
        plan.AddRange(command);
        return plan;
    }

    /// <summary>
    /// The environment as text a POSIX shell can evaluate: one NAME='value'
    /// per variable, with every value quoted so that nothing in it is executed.
    /// Names that are not plain identifiers cannot be assigned by a shell and are left out.
    /// </summary>
    internal static string EnvironmentScript(IReadOnlyDictionary<string, string> environment)
    {
        var text = new StringBuilder();
        foreach (var (name, value) in environment.OrderBy(v => v.Key, StringComparer.Ordinal))
        {
            if (!VariableName().IsMatch(name) || value.Contains('\0'))
                continue;
            text.Append(name).Append("='").Append(value.Replace("'", "'\\''")).Append("'\n");
        }

        return text.ToString();
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex VariableName();
}
