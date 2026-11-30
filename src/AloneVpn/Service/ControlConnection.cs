using System.Text;
using AloneVpn.Ipc;

namespace AloneVpn.Service;

/// <summary>One request and one response on an established connection, whatever the transport.</summary>
internal static class ControlConnection
{
    /// <param name="caller">Who is on the other end, if the transport can tell.</param>
    /// <param name="requestTimeout">How long the client may take to send its request.</param>
    /// <param name="linger">How long to wait for the client to take the answer and close.</param>
    public static async Task ServeAsync(
        Stream stream, ControlDispatcher dispatcher, CallerIdentity? caller,
        TimeSpan requestTimeout, TimeSpan linger, CancellationToken stopping)
    {
        string? line;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping))
        {
            timeout.CancelAfter(requestTimeout);
            line = await ReadLineAsync(stream, timeout.Token);
        }

        if (line is null)
            return;

        // Handlers may block (disconnect waits for OpenVPN), so keep them off the I/O path.
        var response = await Task.Run(() => dispatcher.Handle(line, caller));

        using var closing = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        closing.CancelAfter(linger);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(response + "\n"), closing.Token);
        await stream.FlushAsync(closing.Token);

        // Closing a pipe throws away what the client has not read yet, so wait
        // for the client to close its end (it does, right after reading the answer).
        _ = await stream.ReadAsync(new byte[1], closing.Token);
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
