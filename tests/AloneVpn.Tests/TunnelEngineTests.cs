using System.Diagnostics;
using AloneVpn.Ipc;
using AloneVpn.Service;

namespace AloneVpn.Tests;

/// <summary>
/// What the service does with an OpenVPN that connects, never connects, or
/// goes away: the engine is run against a stand-in OpenVPN that is a real
/// process (tests/FakeOpenVpn), because starting, outliving and killing a
/// process is the very thing under test.
/// </summary>
public class TunnelEngineTests : IDisposable
{
    /// <summary>Notes every call the engine makes, in order.</summary>
    private sealed class RecordingPlatform(string plan) : ITunnelPlatform
    {
        private readonly List<string> _calls = [];

        public List<string> Calls
        {
            get
            {
                lock (_calls)
                    return [.. _calls];
            }
        }

        private void Note(string call)
        {
            lock (_calls)
                _calls.Add(call);
        }

        public int SocksPort => 1080;
        public bool RedirectorInstalled => true;
        public bool RedirectorActive => false;
        public bool LaunchesApps => false;
        public bool SupportsFullTunnel => false;
        public bool SupportsTunnelDns => false;
        public void CheckReady() { }
        public void BeforeStart() => Note("BeforeStart");

        public List<string> OpenVpnArguments(
            string openvpnPath, string configPath, int managementPort, string secretPath, TunnelMode mode) =>
            ["--management", "127.0.0.1", managementPort.ToString(), secretPath, "--plan", plan];

        public void TunnelUp(string address) => Note("TunnelUp");
        public void TunnelDown() => Note("TunnelDown");
        public void Interrupted() => Note("Interrupted");
        public void AfterStop() => Note("AfterStop");
        public void AppsChanged() { }
        public void Launch(CallerIdentity? caller, LaunchRequest request) { }
        public TunnelCounters? ReadCounters() => null;
        public Task<double?> ProbeLatencyAsync(CancellationToken cancellation) => Task.FromResult<double?>(null);
    }

    private static readonly string FakeOpenVpn = Path.Combine(
        AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "FakeOpenVpn.exe" : "FakeOpenVpn");

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "alonevpn-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _plan;
    private readonly ServiceStore _store;
    private readonly LogBuffer _log = new();
    private readonly RecordingPlatform _platform;
    private readonly string _profile;
    private TunnelEngine? _engine;

    public TunnelEngineTests()
    {
        _plan = Path.Combine(_directory, "plan");
        Directory.CreateDirectory(_plan);
        _store = new ServiceStore(_directory, new FakeProtector());
        _platform = new RecordingPlatform(_plan);
        _profile = _store.Import("Ev", "client\nremote 203.0.113.1 1194\n").Profile.Id;
    }

    public void Dispose()
    {
        _engine?.Dispose();
        foreach (var id in Runs())
        {
            try
            {
                using var left = Process.GetProcessById(id);
                left.Kill();
                left.WaitForExit();
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException
                                          or System.ComponentModel.Win32Exception)
            {
                // gone already, which is what every test expects
            }
        }

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // a stand-in that is still letting go of its folder; the system's cleanup takes it
        }
    }

    /// <param name="plan">What the stand-in does each time it is started; the last line repeats.</param>
    private TunnelEngine Engine(string[] plan, TimeSpan? connectLimit = null, TimeSpan? pause = null)
    {
        File.WriteAllLines(Path.Combine(_plan, "plan.txt"), plan);
        _engine = new TunnelEngine(
            _store, _log, _platform, Path.Combine(_directory, "run"),
            new EngineTimings(
                connectLimit ?? TimeSpan.FromSeconds(30), [pause ?? TimeSpan.FromMilliseconds(100)],
                SettledAfter: TimeSpan.FromSeconds(60)),
            () => FakeOpenVpn);
        return _engine;
    }

    /// <summary>The process ids of the stand-ins started so far.</summary>
    private List<int> Runs()
    {
        var path = Path.Combine(_plan, "runs.txt");
        try
        {
            return File.Exists(path) ? File.ReadAllLines(path).Select(int.Parse).ToList() : [];
        }
        catch (IOException)
        {
            return []; // being written right now
        }
    }

    private static bool IsRunning(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void WaitFor(Func<bool> condition, string what, int seconds = 15)
    {
        var limit = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(limit.Elapsed < TimeSpan.FromSeconds(seconds), $"timed out waiting for: {what}");
            Thread.Sleep(20);
        }
    }

    private static int Count(List<string> calls, string call) => calls.Count(c => c == call);

    [Fact]
    public void The_stand_in_is_where_the_tests_expect_it() => Assert.True(File.Exists(FakeOpenVpn), FakeOpenVpn);

    [Fact]
    public void A_tunnel_that_comes_up_is_reported_and_ends_when_asked()
    {
        var engine = Engine(["up"]);

        engine.Connect(_profile);
        WaitFor(() => engine.Status().Phase == TunnelPhase.Connected, "connected");
        Assert.Equal("10.8.0.2", engine.Status().TunnelAddress);

        engine.Disconnect();

        var status = engine.Status();
        Assert.Equal(TunnelPhase.Disconnected, status.Phase);
        Assert.Null(status.LastError);
        Assert.Equal(["BeforeStart", "TunnelUp", "AfterStop"], _platform.Calls);
        Assert.False(IsRunning(Assert.Single(Runs())));
    }

    [Theory]
    [InlineData("never")] // answers, but the tunnel never comes up: an address that leads nowhere
    [InlineData("silent")] // not even the management port opens
    public void A_first_attempt_that_gets_nowhere_ends_with_a_reason_instead_of_waiting_for_ever(string behaviour)
    {
        var engine = Engine([behaviour], connectLimit: TimeSpan.FromSeconds(1));

        engine.Connect(_profile);
        WaitFor(() => engine.Status().Phase == TunnelPhase.Disconnected, "the attempt to be given up");

        Assert.Contains("bağlanılamadı", engine.Status().LastError);
        // Nothing was ever up, so there is nothing to hold and nothing to try again.
        Assert.DoesNotContain("Interrupted", _platform.Calls);
        Assert.Equal(1, Count(_platform.Calls, "AfterStop"));
        var started = Assert.Single(Runs());
        WaitFor(() => !IsRunning(started), "the stand-in to be gone");
    }

    [Theory]
    [InlineData(1)] // fell over
    [InlineData(0)] // ended as if all were well; the user still did not ask for it
    public void When_OpenVPN_goes_away_the_tunnel_is_held_and_built_again(int exitCode)
    {
        var engine = Engine([$"up exit=300:{exitCode}", "up"], pause: TimeSpan.FromMilliseconds(700));

        engine.Connect(_profile);
        WaitFor(() => engine.Status().Phase == TunnelPhase.Reconnecting, "the interruption to be noticed");

        // In between: the user is told why, and the platform was told to hold, not to undo.
        var between = engine.Status();
        Assert.NotNull(between.LastError);
        Assert.Null(between.TunnelAddress);
        Assert.Equal(["BeforeStart", "TunnelUp", "Interrupted"], _platform.Calls);

        WaitFor(() => engine.Status().Phase == TunnelPhase.Connected, "the tunnel to be back");
        Assert.Null(engine.Status().LastError);
        Assert.Equal(2, Runs().Count);
        Assert.Equal(["BeforeStart", "TunnelUp", "Interrupted", "BeforeStart", "TunnelUp"], _platform.Calls);

        engine.Disconnect();
        Assert.Equal(TunnelPhase.Disconnected, engine.Status().Phase);
        Assert.Null(engine.Status().LastError);
        Assert.Equal(1, Count(_platform.Calls, "AfterStop"));
        Assert.All(Runs(), id => Assert.False(IsRunning(id)));
    }

    [Fact]
    public void It_keeps_trying_for_as_long_as_OpenVPN_keeps_going_away()
    {
        var engine = Engine(["up exit=100:1"], pause: TimeSpan.FromMilliseconds(50));

        engine.Connect(_profile);
        WaitFor(() => Runs().Count >= 4, "the fourth start");

        Assert.NotEqual(TunnelPhase.Disconnected, engine.Status().Phase);
        Assert.DoesNotContain("AfterStop", _platform.Calls);
    }

    [Fact]
    public void Disconnecting_during_the_pause_ends_it_at_once_and_starts_nothing_more()
    {
        var engine = Engine(["up exit=200:1"], pause: TimeSpan.FromSeconds(60));

        engine.Connect(_profile);
        WaitFor(() => engine.Status().Phase == TunnelPhase.Reconnecting, "the interruption to be noticed");

        var taken = Stopwatch.StartNew();
        engine.Disconnect();

        Assert.True(taken.Elapsed < TimeSpan.FromSeconds(5), $"disconnecting took {taken.Elapsed}");
        var status = engine.Status();
        Assert.Equal(TunnelPhase.Disconnected, status.Phase);
        Assert.Null(status.LastError); // the user asked for this; nothing went wrong
        Assert.Single(Runs());
        Assert.Equal(1, Count(_platform.Calls, "AfterStop"));
    }

    [Theory]
    [InlineData("authfail")]
    [InlineData("authfail-state")]
    public void A_password_the_server_rejects_is_not_tried_again(string rejection)
    {
        var engine = Engine(["up exit=200:1", rejection]);

        engine.Connect(_profile);
        WaitFor(() => Runs().Count == 2 && engine.Status().Phase == TunnelPhase.Disconnected, "the connection to end");

        Assert.Contains("reddetti", engine.Status().LastError);
        Thread.Sleep(500); // longer than the pause: a third start would have happened by now
        Assert.Equal(2, Runs().Count);
        Assert.Equal(1, Count(_platform.Calls, "AfterStop"));
    }

    [Fact]
    public void A_new_connection_can_be_made_after_one_that_was_given_up()
    {
        var engine = Engine(["never", "up"], connectLimit: TimeSpan.FromSeconds(1));
        engine.Connect(_profile);
        WaitFor(() => engine.Status().Phase == TunnelPhase.Disconnected, "the attempt to be given up");

        engine.Connect(_profile);

        WaitFor(() => engine.Status().Phase == TunnelPhase.Connected, "connected");
        Assert.Null(engine.Status().LastError);
    }
}
