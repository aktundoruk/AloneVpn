using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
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
    ControlDispatcher dispatcher, LogBuffer log, string? pipeName = null, TimeSpan? requestTimeout = null)
    : IDisposable
{
    private const int Acceptors = 2;
    private const int MaxConcurrentClients = 32;
    private static readonly TimeSpan Linger = TimeSpan.FromSeconds(5);

    private readonly string _pipeName = pipeName ?? Protocol.PipeName;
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
            _pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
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
            // Windows identifies callers by token, not by a user number; nothing here needs it yet.
            await ControlConnection.ServeAsync(pipe, dispatcher, caller: null, _requestTimeout, Linger, _stopping.Token);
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
}
