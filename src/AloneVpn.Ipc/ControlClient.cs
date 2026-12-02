using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AloneVpn.Ipc;

/// <summary>The service is not installed, not running, or did not answer.</summary>
public sealed class ServiceUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The service answered, and the answer is a refusal with a reason meant for the user.</summary>
public sealed class ServiceErrorException(string message) : Exception(message);

public class ControlClient
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(30);
    private int _nextId;

    public async Task<TResult> CallAsync<TResult>(
        string method, object? parameters = null, CancellationToken cancellation = default)
    {
        var result = await CallAsync(method, parameters, cancellation);
        if (result is null)
            throw new ServiceUnavailableException($"the service returned no data for '{method}'");
        return result.Value.Deserialize<TResult>(Protocol.Json)
            ?? throw new ServiceUnavailableException($"the service returned no data for '{method}'");
    }

    public virtual async Task<JsonElement?> CallAsync(
        string method, object? parameters = null, CancellationToken cancellation = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(CallTimeout);

        var request = new Request(
            Interlocked.Increment(ref _nextId), method,
            parameters is null ? null : JsonSerializer.SerializeToElement(parameters, Protocol.Json));

        string? line;
        try
        {
            await using var stream = await ConnectAsync(timeout.Token);
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, Protocol.Json) + "\n");
            await stream.WriteAsync(bytes, timeout.Token);
            await stream.FlushAsync(timeout.Token);

            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            line = await reader.ReadLineAsync(timeout.Token);
        }
        catch (Exception e) when (e is IOException or SocketException or TimeoutException
                                      or UnauthorizedAccessException or OperationCanceledException)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new ServiceUnavailableException("the AloneVpn service is not reachable", e);
        }

        if (line is null)
            throw new ServiceUnavailableException("the AloneVpn service closed the connection");

        var response = JsonSerializer.Deserialize<Response>(line, Protocol.Json)
            ?? throw new ServiceUnavailableException("the AloneVpn service sent an empty answer");
        if (!response.Ok)
            throw new ServiceErrorException(response.Error ?? "the service reported an error");
        return response.Result;
    }

    private static async Task<Stream> ConnectAsync(CancellationToken cancellation)
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(".", Protocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(ConnectTimeout, cancellation);
                return pipe;
            }
            catch
            {
                await pipe.DisposeAsync();
                throw;
            }
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(Protocol.SocketPath), cancellation);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
