using System.Net.Sockets;
using AloneVpn.Ipc;

namespace AloneVpn.Service;

/// <summary>
/// Serves the control protocol on a Unix domain socket. Any local user may
/// connect; the kernel tells us who they are, which is what lets the service
/// start a program as exactly that user and nobody else.
/// </summary>
internal sealed class UnixControlServer(
    ControlDispatcher dispatcher, LogBuffer log, string socketPath, TimeSpan? requestTimeout = null)
    : IDisposable
{
    private const int MaxConcurrentClients = 32;
    private static readonly TimeSpan Linger = TimeSpan.FromSeconds(5);

    private readonly TimeSpan _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(5);
    private readonly CancellationTokenSource _stopping = new();
    private readonly SemaphoreSlim _clients = new(MaxConcurrentClients);
    private Socket? _listener;

    public void Start()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(socketPath)!);
        File.Delete(socketPath); // left behind by a previous run

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(socketPath));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(socketPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite);
        listener.Listen(64);
        _listener = listener;
        _ = Task.Run(() => AcceptLoopAsync(listener));
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _listener?.Dispose();
        File.Delete(socketPath);
    }

    private async Task AcceptLoopAsync(Socket listener)
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptAsync(_stopping.Token);
                if (_clients.Wait(0))
                    _ = Task.Run(() => ServeAndCloseAsync(client));
                else
                    client.Dispose(); // too many clients at once: refuse this one
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
            {
                break;
            }
            catch (SocketException e)
            {
                log.Add($"Denetim kanalı hatası: {e.Message}");
                await Task.Delay(200);
            }
        }
    }

    private async Task ServeAndCloseAsync(Socket client)
    {
        try
        {
            var caller = PeerCredentials(client);
            await using var stream = new NetworkStream(client, ownsSocket: false);
            await ControlConnection.ServeAsync(stream, dispatcher, caller, _requestTimeout, Linger, _stopping.Token);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException
                                      or SocketException)
        {
            // the client was silent for too long or went away; nothing to do for it
        }
        catch (Exception e)
        {
            log.Add($"Denetim kanalı hatası: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            client.Dispose();
            _clients.Release();
        }
    }

    /// <summary>The user and group of the process that connected, as recorded by the kernel.</summary>
    private static CallerIdentity? PeerCredentials(Socket client)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                const int solSocket = 1;
                const int soPeerCred = 17;
                Span<byte> credentials = stackalloc byte[12]; // struct ucred { pid, uid, gid }
                return client.GetRawSocketOption(solSocket, soPeerCred, credentials) == credentials.Length
                    ? new CallerIdentity(
                        BitConverter.ToUInt32(credentials[4..8]), BitConverter.ToUInt32(credentials[8..12]))
                    : null;
            }

            if (OperatingSystem.IsMacOS())
            {
                const int solLocal = 0;
                const int localPeerCred = 1;
                Span<byte> credentials = stackalloc byte[XucredSize];
                var length = client.GetRawSocketOption(solLocal, localPeerCred, credentials);
                return ParseXucred(credentials[..length]);
            }
        }
        catch (SocketException)
        {
            // fall through: the caller stays unidentified and cannot launch anything
        }

        return null;
    }

    private const int XucredSize = 76;

    /// <summary>
    /// Reads macOS's struct xucred { u_int cr_version; uid_t cr_uid; short
    /// cr_ngroups; gid_t cr_groups[16]; }. The first group is the effective one.
    /// </summary>
    internal static CallerIdentity? ParseXucred(ReadOnlySpan<byte> credentials)
    {
        if (credentials.Length < 16)
            return null;
        var groupCount = BitConverter.ToInt16(credentials[8..10]);
        if (groupCount < 1)
            return null;
        return new CallerIdentity(
            BitConverter.ToUInt32(credentials[4..8]), BitConverter.ToUInt32(credentials[12..16]));
    }
}
