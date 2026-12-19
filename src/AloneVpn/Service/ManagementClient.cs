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
///
/// Commands go out one at a time, each only after OpenVPN has answered the one
/// before it, and again when no answer comes. This is not politeness: on
/// Windows the second of two commands sent back to back has been seen to
/// arrive as a copy of the first. With "state on" lost that way the tunnel was
/// up and nobody here ever heard of it; with the password lost OpenVPN waited
/// for it forever.
/// </summary>
internal sealed class ManagementClient : IDisposable
{
    private const string PasswordPrompt = "ENTER PASSWORD:";

    /// <summary>How long OpenVPN has to answer a command before it is sent again. It answers at once unless it is busy.</summary>
    private static readonly TimeSpan DefaultReplyTimeout = TimeSpan.FromSeconds(1);

    /// <summary>How often a command is sent before giving up on this OpenVPN.</summary>
    private const int MaxAttempts = 15;

    /// <param name="Name">What the log may call it; never contains a secret.</param>
    private sealed record Command(string Line, string Name);

    private readonly TcpClient _tcp;
    private readonly StreamReader _reader;
    private readonly Stream _stream;
    private readonly Action<string>? _log;
    private readonly TimeSpan _replyTimeout;
    private readonly Timer _resend;

    // Everything below is guarded by the lock: commands are added by the engine's
    // threads, answered on the reading one and sent again on the timer's.
    private readonly Lock _gate = new();
    private readonly Queue<Command> _waiting = new();
    private Command? _current;
    private int _attempts;
    private (string Line, string Reply)? _previous;
    private bool _closed;
    private bool _unresponsive;

    private ManagementClient(TcpClient tcp, Action<string>? log, TimeSpan replyTimeout)
    {
        _tcp = tcp;
        _log = log;
        _replyTimeout = replyTimeout;
        _stream = tcp.GetStream();
        _reader = new StreamReader(_stream, Encoding.UTF8);
        _resend = new Timer(_ => SendAgain());
    }

    /// <summary>Connects, authenticates with the interface password and switches on notifications.</summary>
    /// <param name="log">Told when a command had to be sent again.</param>
    public static async Task<ManagementClient> ConnectAsync(
        int port, string secret, CancellationToken cancellation,
        Action<string>? log = null, TimeSpan? replyTimeout = null)
    {
        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(IPAddress.Loopback, port, cancellation);
            var client = new ManagementClient(tcp, log, replyTimeout ?? DefaultReplyTimeout);
            client.Send(secret, "parola"); // answers the "ENTER PASSWORD:" prompt
            client.Send("state on");
            return client;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    public void ReleaseHold() => Send("hold release");

    public void SendCredentials(string kind, string? username, string password)
    {
        if (username is not null)
            Send($"username {Quote(kind)} {Quote(username)}", "username");
        Send($"password {Quote(kind)} {Quote(password)}", "password");
    }

    /// <summary>Asks OpenVPN to exit. Goes out at once: nothing still waiting matters any more.</summary>
    public void RequestExit()
    {
        lock (_gate)
        {
            _waiting.Clear();
            Start(new Command("signal SIGTERM", "signal SIGTERM"));
        }
    }

    private void Send(string line, string? name = null)
    {
        var command = new Command(line, name ?? line);
        lock (_gate)
        {
            if (_current is null)
                Start(command);
            else
                _waiting.Enqueue(command);
        }
    }

    private void Start(Command command)
    {
        _current = command;
        _attempts = 0;
        Write();
    }

    private void Write()
    {
        if (_closed || _current is null)
            return;

        _attempts++;
        _resend.Change(_replyTimeout, Timeout.InfiniteTimeSpan);
        try
        {
            _stream.Write(Encoding.UTF8.GetBytes(_current.Line + "\n"));
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // OpenVPN is gone; the reader loop notices and ends the session.
        }
    }

    /// <summary>The timer's: the current command has had no answer.</summary>
    private void SendAgain()
    {
        string name;
        lock (_gate)
        {
            // The answer may have come while the timer was already firing.
            if (_closed || _current is null)
                return;

            if (_attempts >= MaxAttempts)
            {
                _unresponsive = true;
                _tcp.Close(); // wakes the reader, which reports it
                return;
            }

            name = _current.Name;
            Write();
        }

        _log?.Invoke($"OpenVPN yanıt vermedi, komut yeniden gönderildi: {name}");
    }

    /// <summary>Takes an answer to a command and sends the next one.</summary>
    private void Answered(string reply)
    {
        // An error means OpenVPN got something else than what was sent (none of our commands
        // is refused otherwise), so the command is still unanswered and will be sent again.
        if (!reply.StartsWith("SUCCESS:", StringComparison.Ordinal))
            return;

        lock (_gate)
        {
            if (_current is null)
                return;

            // The same answer as last time, to a different command: OpenVPN has seen the
            // previous command twice, and this one not yet.
            if (_previous is { } previous && previous.Reply == reply && previous.Line != _current.Line)
                return;

            _previous = (_current.Line, reply);
            _current = null;
            _resend.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            if (_waiting.TryDequeue(out var next))
                Start(next);
        }
    }

    /// <summary>The next event; null when OpenVPN closed the connection.</summary>
    /// <exception cref="UserError">OpenVPN is running but does not answer.</exception>
    public async Task<ManagementEvent?> ReadAsync(CancellationToken cancellation)
    {
        while (true)
        {
            string? line;
            try
            {
                line = await _reader.ReadLineAsync(cancellation);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                line = null;
            }

            if (line is null)
            {
                lock (_gate)
                {
                    if (_unresponsive)
                        throw new UserError("OpenVPN komutlara yanıt vermiyor. Yeniden bağlanmayı deneyin.");
                }

                return null;
            }

            line = WithoutPrompt(line);
            if (line.StartsWith("SUCCESS:", StringComparison.Ordinal) || line.StartsWith("ERROR:", StringComparison.Ordinal))
                Answered(line);
            else if (Parse(line) is { } parsed)
                return parsed;
        }
    }

    /// <summary>The password prompt has no line ending, so it is glued to whatever follows.</summary>
    private static string WithoutPrompt(string line)
    {
        while (line.StartsWith(PasswordPrompt, StringComparison.Ordinal))
            line = line[PasswordPrompt.Length..];
        return line;
    }

    /// <summary>Turns one line into an event; null for lines we have no use for (command replies, banners).</summary>
    internal static ManagementEvent? Parse(string line)
    {
        line = WithoutPrompt(line);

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
        lock (_gate)
            _closed = true;
        _resend.Dispose();
        _reader.Dispose();
        _tcp.Dispose();
    }
}
