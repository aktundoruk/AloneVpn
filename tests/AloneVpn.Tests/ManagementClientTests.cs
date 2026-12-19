using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AloneVpn.Service;

namespace AloneVpn.Tests;

/// <summary>
/// The conversation with OpenVPN over a real socket, against a stand-in that
/// answers as OpenVPN does and can be told to lose commands the way OpenVPN
/// 2.7.9 does on Windows: the second of two commands arrives as a copy of the
/// first. One test at the end talks to a real OpenVPN when it is told where one is.
/// </summary>
public class ManagementClientTests
{
    private const string Secret = "S3CRET";
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private sealed class FakeOpenVpn : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Func<int, string, string?, string?> _receive;
        private readonly Func<string, bool> _slow;
        private readonly Task _run;
        private bool _stateOn;

        /// <param name="receive">
        /// Given the number of a line (from 0), the line and the one before it, what OpenVPN
        /// gets to see; null when it gets nothing. By default every line as it was sent.
        /// </param>
        /// <param name="slow">Commands whose answer takes longer than the client waits before it sends again.</param>
        public FakeOpenVpn(Func<int, string, string?, string?>? receive = null, Func<string, bool>? slow = null)
        {
            _receive = receive ?? ((_, line, _) => line);
            _slow = slow ?? (_ => false);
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
                    {
                        // The real one is not done with the password until its greeting is out.
                        await Task.Delay(20, _stop.Token);
                        Crowded |= tcp.Available > 0;
                        await WriteAsync(stream, ">INFO:OpenVPN Management Interface Version 5 -- type 'help' for more info");
                        await Task.Delay(20, _stop.Token);
                        Crowded |= tcp.Available > 0;
                        await WriteAsync(stream, ">HOLD:Waiting for hold release:0");
                    }

                    continue;
                }

                if (_slow(line))
                    await Task.Delay(Slow, _stop.Token);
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

    [Fact]
    public async Task TheLateAnswerToAnOvertakenCommandIsNotTakenForTheExits()
    {
        // "hold release" is answered late, after the exit overtook it and was lost twice.
        // Taking that answer for the exit's would end the repeating, and OpenVPN would stay.
        var signals = 0;
        using var openvpn = new FakeOpenVpn(
            (_, line, _) => line.StartsWith("signal") && ++signals <= 2 ? null : line,
            slow: line => line == "hold release");
        using var client = await ManagementClient.ConnectAsync(
            openvpn.Port, Secret, CancellationToken.None, replyTimeout: Short);
        using var limit = new CancellationTokenSource(Limit);

        Assert.IsType<ManagementEvent.Hold>(await client.ReadAsync(limit.Token));
        client.ReleaseHold();
        client.RequestExit();
        while (await client.ReadAsync(limit.Token) is not null)
        {
            // the password request that follows the late "hold release"
        }

        Assert.Equal("signal SIGTERM", openvpn.Seen[^1]);
    }

    /// <summary>
    /// The same conversation with a real OpenVPN: held on its management interface, asked for
    /// state notifications, released, given a user name and password, then told to exit. It
    /// never gets further than asking a documentation address, opens no adapter and needs no
    /// rights. OpenVPN 2.7.9 on Windows loses the second of two commands written back to back
    /// most of the time, so ten rounds without anything sent twice is not luck.
    /// </summary>
    [RealOpenVpnFact]
    public async Task ARealOpenVpnHearsEveryCommandTheFirstTime()
    {
        var openvpn = Environment.GetEnvironmentVariable(RealOpenVpnFactAttribute.Variable)!;
        var directory = Directory.CreateTempSubdirectory("alonevpn-test-").FullName;
        try
        {
            var profile = Path.Combine(directory, "test.ovpn");
            var secretFile = Path.Combine(directory, "management.pw");
            File.WriteAllText(profile,
                "client\ndev null\nproto udp\nremote 203.0.113.1 1194\nnobind\nauth-user-pass\n<ca>\n" + SelfSignedCertificate() + "</ca>\n");
            File.WriteAllText(secretFile, Secret);

            for (var round = 1; round <= 10; round++)
            {
                var port = FreePort();
                var start = new ProcessStartInfo(openvpn)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = directory,
                };
                foreach (var argument in (string[])
                         [
                             "--config", profile, "--management", "127.0.0.1", port.ToString(), secretFile,
                             "--management-hold", "--management-query-passwords",
                         ])
                    start.ArgumentList.Add(argument);

                using var process = Process.Start(start)!;
                try
                {
                    process.OutputDataReceived += (_, _) => { };
                    process.ErrorDataReceived += (_, _) => { };
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();

                    var repeated = new List<string>();
                    using var client = await AttachAsync(port, line => { lock (repeated) repeated.Add(line); });
                    using var limit = new CancellationTokenSource(Limit);
                    var credentialsSent = false;
                    string? stateAfterCredentials = null;
                    var heard = new List<string>();
                    while (true)
                    {
                        ManagementEvent? message;
                        try
                        {
                            message = await client.ReadAsync(limit.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            string again;
                            lock (repeated)
                                again = string.Join("; ", repeated);
                            Assert.Fail($"round {round}: stuck after [{string.Join(", ", heard)}]; sent again: [{again}]");
                            throw;
                        }

                        if (message is null)
                            break;
                        heard.Add(message is ManagementEvent.State s ? $"State {s.Name}" : message.GetType().Name);
                        switch (message)
                        {
                            case ManagementEvent.Hold:
                                client.ReleaseHold();
                                break;
                            case ManagementEvent.NeedPassword need:
                                client.SendCredentials("Auth", need.UsernameToo ? "testuser" : null, "testpass");
                                credentialsSent = true;
                                break;
                            // Only an OpenVPN that got "state on" reports states, and only one
                            // that got the password goes on to have a state to report.
                            case ManagementEvent.State state when credentialsSent && stateAfterCredentials is null:
                                stateAfterCredentials = state.Name;
                                client.RequestExit();
                                break;
                        }
                    }

                    Assert.True(stateAfterCredentials is not null, $"round {round}: no state after the password");
                    lock (repeated)
                        Assert.True(repeated.Count == 0, $"round {round}: {string.Join("; ", repeated)}");
                    Assert.True(process.WaitForExit(5000), $"round {round}: OpenVPN did not exit");
                }
                finally
                {
                    if (!process.HasExited)
                        process.Kill();
                    process.WaitForExit(); // it holds the directory until it is gone
                }
            }
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // a leftover folder must not hide what the test found
            }
        }
    }

    private static async Task<ManagementClient> AttachAsync(int port, Action<string> log)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await ManagementClient.ConnectAsync(port, Secret, CancellationToken.None, log);
            }
            catch (SocketException) when (attempt < 50)
            {
                await Task.Delay(100);
            }
        }
    }

    private static int FreePort()
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.LocalEndPoint!).Port;
    }

    /// <summary>Something for "ca": OpenVPN wants one before it starts, and never gets to use it.</summary>
    private static string SelfSignedCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=alonevpn-test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return certificate.ExportCertificatePem() + "\n";
    }
}

/// <summary>
/// A test that needs an OpenVPN program; skipped unless ALONEVPN_TEST_OPENVPN names one
/// (on Windows usually C:\Program Files\OpenVPN\bin\openvpn.exe).
/// </summary>
public sealed class RealOpenVpnFactAttribute : FactAttribute
{
    public const string Variable = "ALONEVPN_TEST_OPENVPN";

    public RealOpenVpnFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"set {Variable} to an openvpn program to run this against the real thing";
    }
}
