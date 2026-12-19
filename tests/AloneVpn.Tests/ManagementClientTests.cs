using System.Net;
using System.Net.Sockets;
using System.Text;
using AloneVpn.Service;

namespace AloneVpn.Tests;

/// <summary>
/// The conversation with OpenVPN over a real socket, against a stand-in that
/// answers as OpenVPN does and can be told to lose commands the way it was
/// seen on Windows: the second of two commands arrives as a copy of the first.
/// </summary>
public class ManagementClientTests
{
    private const string Secret = "S3CRET";
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private sealed class FakeOpenVpn : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Func<int, string, string?, string?> _receive;
        private readonly Task _run;
        private bool _stateOn;

        /// <param name="receive">
        /// Given the number of a line (from 0), the line and the one before it, what OpenVPN
        /// gets to see; null when it gets nothing. By default every line as it was sent.
        /// </param>
        public FakeOpenVpn(Func<int, string, string?, string?>? receive = null)
        {
            _receive = receive ?? ((_, line, _) => line);
            _listener.Start();
            _run = RunAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        /// <summary>What OpenVPN got to see.</summary>
        public List<string> Seen { get; } = [];

        /// <summary>A command was already there before the previous one had been answered.</summary>
        public bool Crowded { get; private set; }

        private async Task RunAsync()
        {
            using var tcp = await _listener.AcceptTcpClientAsync(_stop.Token);
            await using var stream = tcp.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            await WriteAsync(stream, "ENTER PASSWORD:", end: "");

            var verified = false;
            string? before = null;
            for (var number = 0; await reader.ReadLineAsync(_stop.Token) is { } sent; number++)
            {
                await Task.Delay(20, _stop.Token); // time for a command that did not wait its turn to arrive
                Crowded |= tcp.Available > 0;

                var line = _receive(number, sent, before);
                before = sent;
                if (line is null)
                    continue;
                Seen.Add(line);

                if (!verified)
                {
                    verified = line == Secret;
                    await WriteAsync(stream, verified ? "SUCCESS: password is correct" : "ERROR: bad password");
                    if (verified)
                        await WriteAsync(stream, ">HOLD:Waiting for hold release:0");
                    continue;
                }

                await AnswerAsync(stream, line);
                if (line == "signal SIGTERM")
                    return;
            }
        }

        private async Task AnswerAsync(NetworkStream stream, string line)
        {
            switch (line.Split(' ')[0])
            {
                case "state":
                    _stateOn = true;
                    await WriteAsync(stream, "SUCCESS: real-time state notification set to ON");
                    break;
                case "hold":
                    await WriteAsync(stream, "SUCCESS: hold release succeeded");
                    await WriteAsync(stream, ">PASSWORD:Need 'Auth' username/password");
                    break;
                case "username":
                    await WriteAsync(stream, "SUCCESS: 'Auth' username entered, but not yet verified");
                    break;
                case "password":
                    await WriteAsync(stream, "SUCCESS: 'Auth' password entered, but not yet verified");
                    if (_stateOn)
                        await WriteAsync(stream, ">STATE:1700000000,CONNECTED,SUCCESS,10.8.0.2,203.0.113.5,1194,,");
                    break;
                case "signal":
                    await WriteAsync(stream, "SUCCESS: signal SIGTERM thrown");
                    break;
                default:
                    await WriteAsync(stream, $"ERROR: unknown command [{line}], enter 'help' for more options");
                    break;
            }
        }

        private async Task WriteAsync(NetworkStream stream, string text, string end = "\r\n") =>
            await stream.WriteAsync(Encoding.UTF8.GetBytes(text + end), _stop.Token);

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            try
            {
                _run.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // cancelled, or the client left first
            }

            _stop.Dispose();
        }
    }

    /// <summary>Does what the engine does until the tunnel is up; null when the connection ended first.</summary>
    private static async Task<string?> ConnectTunnelAsync(ManagementClient client)
    {
        using var limit = new CancellationTokenSource(Limit);
        while (await client.ReadAsync(limit.Token) is { } message)
        {
            switch (message)
            {
                case ManagementEvent.Hold:
                    client.ReleaseHold();
                    break;
                case ManagementEvent.NeedPassword:
                    client.SendCredentials("Auth", "testuser", "testpass");
                    break;
                case ManagementEvent.State { Name: "CONNECTED" } state:
                    return state.LocalAddress;
            }
        }

        return null;
    }

    private static readonly string[] Conversation =
    [
        Secret, "state on", "hold release", "username \"Auth\" \"testuser\"", "password \"Auth\" \"testpass\"",
    ];

    [Fact]
    public async Task CommandsGoOutOneAtATimeAndOnce()
    {
        using var openvpn = new FakeOpenVpn();
        using var client = await ManagementClient.ConnectAsync(openvpn.Port, Secret, CancellationToken.None);

        Assert.Equal("10.8.0.2", await ConnectTunnelAsync(client));
        Assert.Equal(Conversation, openvpn.Seen);
        Assert.False(openvpn.Crowded);
    }

    [Theory]
    [InlineData(1)] // "state on" arrives as the secret: the tunnel came up and nobody heard of it
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)] // the password arrives as the username: OpenVPN waited for it forever
    public async Task ACommandThatArrivesAsACopyOfTheOneBeforeIsSentAgain(int lost)
    {
        var log = new List<string>();
        using var openvpn = new FakeOpenVpn((number, line, before) => number == lost ? before : line);
        using var client = await ManagementClient.ConnectAsync(
            openvpn.Port, Secret, CancellationToken.None, line => { lock (log) log.Add(line); }, Short);

        Assert.Equal("10.8.0.2", await ConnectTunnelAsync(client));
        Assert.Contains(Conversation[lost], openvpn.Seen);
        lock (log)
        {
            Assert.NotEmpty(log);
            Assert.DoesNotContain(log, line => line.Contains("testpass") || line.Contains(Secret));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public async Task ACommandThatNeverArrivesIsSentAgain(int lost)
    {
        using var openvpn = new FakeOpenVpn((number, line, _) => number == lost ? null : line);
        using var client = await ManagementClient.ConnectAsync(
            openvpn.Port, Secret, CancellationToken.None, replyTimeout: Short);

        Assert.Equal("10.8.0.2", await ConnectTunnelAsync(client));
    }

    [Fact]
    public async Task AnOpenVpnThatNeverAnswersIsReported()
    {
        using var openvpn = new FakeOpenVpn((_, _, _) => null);
        using var client = await ManagementClient.ConnectAsync(
            openvpn.Port, Secret, CancellationToken.None, replyTimeout: TimeSpan.FromMilliseconds(20));

        await Assert.ThrowsAsync<UserError>(() => ConnectTunnelAsync(client));
    }

    [Fact]
    public async Task TheSameCommandTwiceInARowIsAnsweredTwice()
    {
        // Reconnecting without credentials: the only thing ever sent is another "hold release".
        using var openvpn = new FakeOpenVpn();
        using var client = await ManagementClient.ConnectAsync(openvpn.Port, Secret, CancellationToken.None);
        using var limit = new CancellationTokenSource(Limit);

        Assert.IsType<ManagementEvent.Hold>(await client.ReadAsync(limit.Token));
        client.ReleaseHold();
        client.ReleaseHold();
        Assert.IsType<ManagementEvent.NeedPassword>(await client.ReadAsync(limit.Token));
        Assert.IsType<ManagementEvent.NeedPassword>(await client.ReadAsync(limit.Token));
        Assert.Equal([Secret, "state on", "hold release", "hold release"], openvpn.Seen);
    }

    [Fact]
    public async Task ExitDoesNotWaitForUnansweredCommands()
    {
        // OpenVPN has stopped answering anything but the signal.
        using var openvpn = new FakeOpenVpn((number, line, _) => number == 0 || line.StartsWith("signal") ? line : null);
        using var client = await ManagementClient.ConnectAsync(
            openvpn.Port, Secret, CancellationToken.None, replyTimeout: TimeSpan.FromSeconds(1));
        using var limit = new CancellationTokenSource(Limit);

        Assert.IsType<ManagementEvent.Hold>(await client.ReadAsync(limit.Token));
        client.ReleaseHold();
        client.RequestExit();
        Assert.Null(await client.ReadAsync(limit.Token));
        Assert.Equal([Secret, "signal SIGTERM"], openvpn.Seen);
    }
}
