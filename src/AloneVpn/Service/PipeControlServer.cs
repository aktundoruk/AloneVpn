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
///
/// Every connection gets its own pipe instance, which is thrown away
/// afterwards, and a new instance is offered the moment one is taken. A
/// client that misbehaves (connects and stays silent, vanishes mid-request)
/// therefore costs one short-lived instance and can never wear down the
/// server's ability to accept the next client.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class PipeControlServer(
    ControlDispatcher dispatcher, LogBuffer log, string pipeName = Protocol.PipeName, TimeSpan? requestTimeout = null)
    : IDisposable
{
    private const int Acceptors = 2;
    private const int MaxConcurrentClients = 32;
    private static readonly TimeSpan Linger = TimeSpan.FromSeconds(5);

    private readonly TimeSpan _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(5);
    private readonly CancellationTokenSource _stopping = new();
    private readonly SemaphoreSlim _clients = new(MaxConcurrentClients);

    public void Start()
    {
        // The first instance is created before returning, so a client that
        // connects right after Start finds the pipe.
        for (var i = 0; i < Acceptors; i++)
        {
            var first = CreatePipe();
            _ = Task.Run(() => AcceptLoopAsync(first));
        }
    }

    public void Dispose() => _stopping.Cancel();

    private NamedPipeServerStream CreatePipe()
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
            pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    private async Task AcceptLoopAsync(NamedPipeServerStream? pipe)
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                pipe ??= CreatePipe();
                await pipe.WaitForConnectionAsync(_stopping.Token);

                var connected = pipe;
                pipe = null; // the next round offers a fresh instance
                if (_clients.Wait(0))
                    _ = Task.Run(() => ServeAndCloseAsync(connected));
                else
                    await connected.DisposeAsync(); // too many clients at once: refuse this one
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                // Whatever went wrong with this instance, drop it and keep accepting.
                if (pipe is not null)
                    await pipe.DisposeAsync();
                pipe = null;
                if (e is not IOException)
                    log.Add($"Denetim kanalı hatası: {e.GetType().Name}: {e.Message}");
                await Task.Delay(200);
            }
        }

        if (pipe is not null)
            await pipe.DisposeAsync();
    }

    private async Task ServeAndCloseAsync(NamedPipeServerStream pipe)
    {
        try
        {
            await ServeAsync(pipe);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // the client was silent for too long or went away; nothing to do for it
        }
        catch (Exception e)
        {
            log.Add($"Denetim kanalı hatası: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            await pipe.DisposeAsync();
            _clients.Release();
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        string? line;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token))
        {
            timeout.CancelAfter(_requestTimeout);
            line = await ReadLineAsync(pipe, timeout.Token);
        }

        if (line is null)
            return;

        // Handlers may block (disconnect waits for OpenVPN), so keep them off the I/O path.
        var response = await Task.Run(() => dispatcher.Handle(line));

        using var closing = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        closing.CancelAfter(Linger);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(response + "\n"), closing.Token);
        await pipe.FlushAsync(closing.Token);

        // Closing a pipe throws away what the client has not read yet, so wait
        // for the client to close its end (it does, right after reading the answer).
        _ = await pipe.ReadAsync(new byte[1], closing.Token);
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
