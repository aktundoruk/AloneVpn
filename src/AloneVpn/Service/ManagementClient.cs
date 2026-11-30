using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AloneVpn.Service;

/// <summary>What OpenVPN tells us over its management interface, reduced to what the service acts on.</summary>
internal abstract record ManagementEvent
{
    /// <summary>OpenVPN is paused and waits for "hold release" (at start and before every reconnect).</summary>
    public sealed record Hold : ManagementEvent;

    /// <summary>OpenVPN asks for something secret; <paramref name="Kind"/> is "Auth" for username/password.</summary>
    public sealed record NeedPassword(string Kind, bool UsernameToo) : ManagementEvent;

    /// <summary>The server rejected what was sent for <paramref name="Kind"/>.</summary>
    public sealed record PasswordRejected(string Kind) : ManagementEvent;

    /// <param name="Name">CONNECTING, AUTH, GET_CONFIG, ASSIGN_IP, CONNECTED, RECONNECTING, EXITING, ...</param>
    /// <param name="Detail">Reason for RECONNECTING/EXITING, e.g. "auth-failure" or "ping-restart".</param>
    /// <param name="LocalAddress">The tunnel address once it is assigned.</param>
    public sealed record State(string Name, string Detail, string? LocalAddress) : ManagementEvent;

    public sealed record Log(string Message) : ManagementEvent;

    public sealed record Fatal(string Message) : ManagementEvent;
}

/// <summary>
/// Client for OpenVPN's management interface (a line-based TCP protocol on
/// loopback). It replaces both the --up hook and the console: state changes
/// arrive as notifications and credentials are supplied on request, so no
/// password is ever written to a file or put on a command line.
/// </summary>
internal sealed class ManagementClient : IDisposable
{
    private readonly TcpClient _tcp;
    private readonly StreamReader _reader;
    private readonly Stream _stream;
    private readonly Lock _writeGate = new();

    private ManagementClient(TcpClient tcp)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
        _reader = new StreamReader(_stream, Encoding.UTF8);
    }

    /// <summary>Connects, authenticates with the interface password and switches on notifications.</summary>
    public static async Task<ManagementClient> ConnectAsync(int port, string secret, CancellationToken cancellation)
    {
        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(IPAddress.Loopback, port, cancellation);
            var client = new ManagementClient(tcp);
            client.Send(secret); // answers the "ENTER PASSWORD:" prompt
            client.Send("state on");
            return client;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    public void Send(string command)
    {
        var bytes = Encoding.UTF8.GetBytes(command + "\n");
        lock (_writeGate)
        {
            try
            {
                _stream.Write(bytes);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // OpenVPN is gone; the reader loop notices and ends the session.
            }
        }
    }

    public void ReleaseHold() => Send("hold release");

    public void SendCredentials(string kind, string? username, string password)
    {
        if (username is not null)
            Send($"username {Quote(kind)} {Quote(username)}");
        Send($"password {Quote(kind)} {Quote(password)}");
    }

    public void RequestExit() => Send("signal SIGTERM");

    /// <summary>The next event; null when OpenVPN closed the connection.</summary>
    public async Task<ManagementEvent?> ReadAsync(CancellationToken cancellation)
    {
        while (true)
        {
            string? line;
            try
            {
                line = await _reader.ReadLineAsync(cancellation);
            }
            catch (IOException)
            {
                return null;
            }

            if (line is null)
                return null;
            if (Parse(line) is { } parsed)
                return parsed;
        }
    }

    /// <summary>Turns one line into an event; null for lines we have no use for (command replies, banners).</summary>
    internal static ManagementEvent? Parse(string line)
    {
        // The password prompt has no line ending, so it is glued to whatever follows.
        const string prompt = "ENTER PASSWORD:";
        if (line.StartsWith(prompt, StringComparison.Ordinal))
            line = line[prompt.Length..];

        if (line.StartsWith(">HOLD:", StringComparison.Ordinal))
            return new ManagementEvent.Hold();

        if (line.StartsWith(">FATAL:", StringComparison.Ordinal))
            return new ManagementEvent.Fatal(line[7..].Trim());

        if (line.StartsWith(">PASSWORD:", StringComparison.Ordinal))
        {
            // >PASSWORD:Need 'Auth' username/password
            // >PASSWORD:Need 'Private Key' password
            // >PASSWORD:Verification Failed: 'Auth'
            var text = line[10..];
            var kind = Between(text, '\'', '\'');
            if (kind is null)
                return null;
            if (text.StartsWith("Verification Failed", StringComparison.Ordinal))
                return new ManagementEvent.PasswordRejected(kind);
            if (text.StartsWith("Need ", StringComparison.Ordinal))
                return new ManagementEvent.NeedPassword(kind, text.Contains("username/password", StringComparison.Ordinal));
            return null;
        }

        if (line.StartsWith(">STATE:", StringComparison.Ordinal))
        {
            // >STATE:1700000000,CONNECTED,SUCCESS,10.8.0.2,203.0.113.5,1194,,
            var fields = line[7..].Split(',');
            if (fields.Length < 3)
                return null;
            var address = fields.Length > 3 && IPAddress.TryParse(fields[3], out _) ? fields[3] : null;
            return new ManagementEvent.State(fields[1], fields[2], address);
        }

        if (line.StartsWith(">LOG:", StringComparison.Ordinal))
        {
            // >LOG:1700000000,I,message (the message itself may contain commas)
            var parts = line[5..].Split(',', 3);
            return parts.Length == 3 ? new ManagementEvent.Log(parts[2]) : null;
        }

        return null;
    }

    /// <summary>Quotes a value for a management command: backslash and double quote are escaped.</summary>
    internal static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string? Between(string text, char open, char close)
    {
        var start = text.IndexOf(open);
        var end = start < 0 ? -1 : text.IndexOf(close, start + 1);
        return end > start ? text[(start + 1)..end] : null;
    }

    public void Dispose()
    {
        _reader.Dispose();
        _tcp.Dispose();
    }
}
