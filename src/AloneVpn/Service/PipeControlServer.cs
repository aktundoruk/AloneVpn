using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using AloneVpn.Ipc;

namespace AloneVpn.Service;

/// <summary>
/// Serves the control protocol on a Windows named pipe. Any user logged on
/// to this machine may talk to it; connections over the network are denied.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class PipeControlServer(ControlDispatcher dispatcher, LogBuffer log) : IDisposable
{
    private const int Listeners = 4;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private readonly CancellationTokenSource _stopping = new();

    public void Start()
    {
        // Created up front so a client that connects immediately finds the pipe.
        for (var i = 0; i < Listeners; i++)
        {
            var pipe = CreatePipe();
            _ = Task.Run(() => ListenAsync(pipe));
        }
    }

    public void Dispose() => _stopping.Cancel();

    private static NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            Protocol.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    private async Task ListenAsync(NamedPipeServerStream pipe)
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                await pipe.WaitForConnectionAsync(_stopping.Token);
                await ServeAsync(pipe);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException)
            {
                // the client went away mid-request
            }
            catch (Exception e)
            {
                log.Add($"Denetim kanalı hatası: {e.GetType().Name}: {e.Message}");
            }

            try
            {
                if (pipe.IsConnected)
                    pipe.Disconnect();
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException)
            {
                // Could not reuse this instance: replace it.
                await pipe.DisposeAsync();
                pipe = CreatePipe();
            }
        }

        await pipe.DisposeAsync();
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        timeout.CancelAfter(RequestTimeout);

        var line = await ReadLineAsync(pipe, timeout.Token);
        if (line is null)
            return;

        // Handlers may block (disconnect waits for OpenVPN), so keep them off the I/O path.
        var response = await Task.Run(() => dispatcher.Handle(line));
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(response + "\n"), _stopping.Token);
        await pipe.FlushAsync(_stopping.Token);

        // Disconnecting a pipe throws away what the client has not read yet, so wait
        // for the client to close its end (it does, right after reading the answer).
        using var linger = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        linger.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            _ = await pipe.ReadAsync(new byte[1], linger.Token);
        }
        catch (OperationCanceledException) when (!_stopping.IsCancellationRequested)
        {
            // a client that never closes does not get to hold the listener
        }
    }

    /// <summary>Reads up to the first newline; null if the client sends too much or nothing.</summary>
    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancellation)
    {
        using var collected = new MemoryStream();
        var buffer = new byte[8192];
        while (collected.Length <= Protocol.MaxMessageBytes)
        {
            var read = await stream.ReadAsync(buffer, cancellation);
            if (read == 0)
                return null;

            var newline = Array.IndexOf(buffer, (byte)'\n', 0, read);
            collected.Write(buffer, 0, newline >= 0 ? newline : read);
            if (newline >= 0)
                return Encoding.UTF8.GetString(collected.GetBuffer(), 0, (int)collected.Length);
        }

        return null;
    }
}
