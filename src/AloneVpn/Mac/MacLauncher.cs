using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using AloneVpn.Ipc;
using AloneVpn.Service;

namespace AloneVpn.Mac;

/// <summary>What <c>alonevpn drop-exec</c> reads from standard input.</summary>
internal sealed record DropExecPayload(
    uint UserId,
    uint GroupId,
    uint[] Groups,
    string WorkingDirectory,
    string[] Command,
    Dictionary<string, string> Environment);

/// <summary>
/// Starts a program as the calling user but with the tunnel group as its
/// group, which is what the packet filter recognises its traffic by.
///
/// macOS has no setpriv, and its default sudoers does not let even root
/// choose a group, so this program does the switch itself: the service runs
/// `launchctl asuser UID alonevpn drop-exec` (asuser puts the process in the
/// user's login session, without which a GUI program cannot reach the window
/// server) and feeds it a description of what to run. That child, still root
/// and with a clean environment, sets groups, group and user, and only then
/// replaces itself with the program, handing it the user's environment.
///
/// NOT YET RUN ON A MAC.
/// </summary>
internal sealed class MacLauncher(uint tunnelGroupId)
{
    private const int MaxGroups = 16; // NGROUPS_MAX on macOS
    private readonly ConcurrentDictionary<int, Process> _running = new();

    public void Launch(CallerIdentity caller, LaunchRequest request)
    {
        var payload = BuildPayload(caller, tunnelGroupId, request, SupplementaryGroups(caller.UserId));

        var psi = new ProcessStartInfo("launchctl") { UseShellExecute = false, RedirectStandardInput = true };
        psi.Environment.Clear();
        psi.Environment["PATH"] = "/usr/sbin:/usr/bin:/sbin:/bin";
        foreach (var argument in Command(caller.UserId, SelfCommand.Argv()))
            psi.ArgumentList.Add(argument);

        var process = Sys.Start(psi);
        try
        {
            process.StandardInput.BaseStream.Write(JsonSerializer.SerializeToUtf8Bytes(payload));
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The chain ended before reading its input; the exit code below says why.
        }

        if (process.WaitForExit(500) && process.ExitCode != 0)
        {
            var code = process.ExitCode;
            process.Dispose();
            throw new UserError($"Program başlatılamadı (çıkış kodu {code}): {payload.Command[0]}");
        }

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

    internal static List<string> Command(uint userId, IEnumerable<string> self) =>
        ["asuser", userId.ToString(), .. self, "drop-exec"];

    internal static DropExecPayload BuildPayload(
        CallerIdentity caller, uint tunnelGroupId, LaunchRequest request, IEnumerable<uint> userGroups)
    {
        if (request.Command is not { Count: > 0 and <= 512 } command
            || string.IsNullOrWhiteSpace(command[0]) || command.Any(a => a is null || a.Contains('\0')))
            throw new UserError("Başlatılacak program belirtilmedi.");
        if (caller.UserId == 0)
            throw new UserError("Programlar root olarak tünelde başlatılamaz.");

        // The tunnel group goes first so it survives the limit on the number of groups.
        var groups = new[] { tunnelGroupId }.Concat(userGroups).Distinct().Take(MaxGroups).ToArray();
        var environment = (request.Environment ?? new Dictionary<string, string>())
            .Where(v => v.Key.Length > 0 && !v.Key.Contains('=') && !v.Key.Contains('\0') && !v.Value.Contains('\0'))
            .ToDictionary(v => v.Key, v => v.Value);

        return new DropExecPayload(
            caller.UserId, tunnelGroupId, groups, request.WorkingDirectory ?? "/", [.. command], environment);
    }

    private static List<uint> SupplementaryGroups(uint userId) =>
        Sys.Capture(["id", "-G", userId.ToString()]).Stdout
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(g => uint.TryParse(g, out var id) ? id : (uint?)null)
            .Where(g => g is not null).Select(g => g!.Value).ToList();
}

/// <summary>
/// `alonevpn drop-exec`: the root-side helper described in <see cref="MacLauncher"/>.
/// It only works when started by root, so an ordinary user gains nothing by running it.
/// </summary>
internal static class DropExec
{
    private const int SigPipe = 13;

    public static int Run()
    {
        DropExecPayload payload;
        try
        {
            using var input = Console.OpenStandardInput();
            payload = JsonSerializer.Deserialize<DropExecPayload>(input)
                ?? throw new JsonException("empty payload");
        }
        catch (JsonException e)
        {
            Console.Error.WriteLine($"alonevpn drop-exec: {e.Message}");
            return 126;
        }

        var program = Resolve(payload.Command[0], payload.Environment.GetValueOrDefault("PATH"));
        if (program is null)
        {
            Console.Error.WriteLine($"alonevpn drop-exec: program not found: {payload.Command[0]}");
            return 127;
        }

        // Order matters: groups can only be changed while still root.
        if (setgroups(payload.Groups.Length, payload.Groups) != 0
            || setgid(payload.GroupId) != 0
            || setuid(payload.UserId) != 0)
        {
            Console.Error.WriteLine($"alonevpn drop-exec: could not switch user (errno {Marshal.GetLastPInvokeError()})");
            return 126;
        }

        if (payload.UserId != 0 && setuid(0) == 0)
        {
            Console.Error.WriteLine("alonevpn drop-exec: privileges were not dropped; refusing to continue");
            return 126;
        }

        if (chdir(payload.WorkingDirectory) != 0)
            chdir("/");
        signal(SigPipe, IntPtr.Zero); // .NET ignores SIGPIPE, and an ignored signal would be inherited

        // Both arrays end with a null entry, as execve expects.
        string?[] arguments = [.. payload.Command, null];
        string?[] environment = [.. payload.Environment.Select(v => $"{v.Key}={v.Value}"), null];
        execve(program, arguments, environment);

        Console.Error.WriteLine($"alonevpn drop-exec: exec failed (errno {Marshal.GetLastPInvokeError()}): {program}");
        return 126;
    }

    /// <summary>The program's full path: as given when it contains a slash, else searched on the caller's PATH.</summary>
    internal static string? Resolve(string program, string? path)
    {
        if (program.Contains('/'))
            return File.Exists(program) ? program : null;

        foreach (var directory in (path ?? "/usr/bin:/bin:/usr/sbin:/sbin").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, program);
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int setgroups(int count, uint[] groups);

    [DllImport("libc", SetLastError = true)]
    private static extern int setgid(uint groupId);

    [DllImport("libc", SetLastError = true)]
    private static extern int setuid(uint userId);

    [DllImport("libc", SetLastError = true)]
    private static extern int chdir(string path);

    [DllImport("libc")]
    private static extern IntPtr signal(int signalNumber, IntPtr handler);

    [DllImport("libc", SetLastError = true)]
    private static extern int execve(string path, string?[] arguments, string?[] environment);
}
