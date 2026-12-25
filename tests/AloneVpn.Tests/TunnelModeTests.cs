using System.Text.Json;
using AloneVpn.Ipc;
using AloneVpn.OpenVpn;
using AloneVpn.Service;

namespace AloneVpn.Tests;

/// <summary>
/// The switch between "the listed programs" and "the whole machine": how
/// OpenVPN is started for each, and how the choice is kept and reported.
/// </summary>
public class TunnelModeTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "alonevpn-test-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceStore _store;
    private readonly LogBuffer _log = new();

    public TunnelModeTests() => _store = new ServiceStore(_directory, new FakeProtector());

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private TunnelEngine Engine(bool supportsFullTunnel) =>
        new(_store, _log, new StubPlatform(supportsFullTunnel), Path.Combine(_directory, "run"));

    private static List<string> Arguments(FullTunnel? fullTunnel) =>
        OpenVpnArgs.ForWindowsService("active.ovpn", "OpenVPN TAP-Windows6", 9000, 7505, "management.pw", fullTunnel);

    /// <summary>The words that follow an option, e.g. "--route" -> "0.0.0.0 0.0.0.0 vpn_gateway 9000".</summary>
    private static List<string> ValuesOf(List<string> arguments, string option)
    {
        var found = new List<string>();
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] != option)
                continue;
            var end = i + 1;
            while (end < arguments.Count && !arguments[end].StartsWith("--", StringComparison.Ordinal))
                end++;
            found.Add(string.Join(' ', arguments[(i + 1)..end]));
        }

        return found;
    }

    [Fact]
    public void For_the_listed_programs_only_the_machine_keeps_its_own_routing()
    {
        var arguments = Arguments(null);

        Assert.Contains("--route-nopull", arguments);
        Assert.Equal(["0.0.0.0 0.0.0.0 vpn_gateway 9000"], ValuesOf(arguments, "--route"));
        Assert.DoesNotContain("--redirect-gateway", arguments);
        Assert.DoesNotContain("--block-outside-dns", arguments);
        Assert.DoesNotContain("--dhcp-option", arguments);
        Assert.DoesNotContain("--block-ipv6", arguments);
    }

    [Fact]
    public void For_all_traffic_everything_is_redirected_and_the_leaks_are_closed()
    {
        var arguments = Arguments(new FullTunnel(["1.1.1.1", "1.0.0.1"], BlockIpv6: true));

        Assert.Equal(["def1 ipv6"], ValuesOf(arguments, "--redirect-gateway"));
        Assert.Equal(["DNS 1.1.1.1", "DNS 1.0.0.1"], ValuesOf(arguments, "--dhcp-option"));
        Assert.Contains("--block-outside-dns", arguments);
        Assert.Contains("--block-ipv6", arguments);
        Assert.Single(ValuesOf(arguments, "--ifconfig-ipv6"));
        // The high-metric route exists so that nothing uses the tunnel by accident; here everything should.
        Assert.Empty(ValuesOf(arguments, "--route"));
    }

    [Fact]
    public void The_server_never_decides_routing_or_dns_in_either_mode()
    {
        Assert.Contains("--route-nopull", Arguments(null));
        Assert.Contains("--route-nopull", Arguments(new FullTunnel(["1.1.1.1"], BlockIpv6: true)));
    }

    [Fact]
    public void Without_ipv6_on_the_adapter_nothing_ipv6_is_asked_of_it()
    {
        var arguments = Arguments(new FullTunnel(["1.1.1.1"], BlockIpv6: false));

        Assert.Equal(["def1"], ValuesOf(arguments, "--redirect-gateway"));
        Assert.DoesNotContain("--block-ipv6", arguments);
        Assert.DoesNotContain("--ifconfig-ipv6", arguments);
        Assert.Contains("--block-outside-dns", arguments);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Our_arguments_come_after_the_profile_so_they_win(bool fullTunnel)
    {
        var arguments = Arguments(fullTunnel ? new FullTunnel(["1.1.1.1"], BlockIpv6: true) : null);

        Assert.Equal("--config", arguments[0]);
        Assert.Equal(1, arguments.Count(a => a == "--config"));
        Assert.Contains("--management-hold", arguments);
    }

    [Fact]
    public void The_listed_programs_are_the_default()
    {
        Assert.Equal(TunnelMode.SelectedApps, _store.Mode());
        Assert.Equal(TunnelMode.SelectedApps, Engine(supportsFullTunnel: true).Status().Mode);
    }

    [Fact]
    public void A_system_can_default_to_the_whole_machine_until_the_user_chooses()
    {
        var mac = Path.Combine(_directory, "mac");
        var store = new ServiceStore(mac, new FakeProtector(), TunnelMode.AllTraffic);
        Assert.Equal(TunnelMode.AllTraffic, store.Mode());

        store.SetMode(TunnelMode.SelectedApps);
        Assert.Equal(TunnelMode.SelectedApps, new ServiceStore(mac, new FakeProtector(), TunnelMode.AllTraffic).Mode());
    }

    [Fact]
    public void The_choice_survives_a_restart()
    {
        _store.SetApps(["Discord.exe"]);
        _store.SetMode(TunnelMode.AllTraffic);

        var reopened = new ServiceStore(_directory, new FakeProtector());

        Assert.Equal(TunnelMode.AllTraffic, reopened.Mode());
        Assert.Equal(["Discord.exe"], reopened.Apps()); // the list waits for the way back
    }

    [Fact]
    public void A_store_from_before_the_switch_existed_means_the_listed_programs()
    {
        File.WriteAllText(Path.Combine(_directory, "store.json"), """{ "Profiles": [], "Apps": ["Discord.exe"] }""");

        var store = new ServiceStore(_directory, new FakeProtector());

        Assert.Equal(TunnelMode.SelectedApps, store.Mode());
        Assert.Equal(["Discord.exe"], store.Apps());
    }

    [Fact]
    public void A_value_nobody_defined_is_not_all_traffic()
    {
        File.WriteAllText(Path.Combine(_directory, "store.json"), """{ "Profiles": [], "Apps": [], "Mode": 7 }""");

        Assert.Equal(TunnelMode.SelectedApps, new ServiceStore(_directory, new FakeProtector()).Mode());
        Assert.Throws<UserError>(() => _store.SetMode((TunnelMode)7));
    }

    [Fact]
    public void Choosing_all_traffic_is_kept_and_reported()
    {
        using var engine = Engine(supportsFullTunnel: true);

        engine.SetMode(TunnelMode.AllTraffic);

        var status = engine.Status();
        Assert.Equal(TunnelMode.AllTraffic, status.Mode);
        Assert.True(status.FullTunnelAvailable);
        Assert.Equal(TunnelPhase.Disconnected, status.Phase); // nothing was connected, nothing is started
        Assert.Equal(TunnelMode.AllTraffic, _store.Mode());

        engine.SetMode(TunnelMode.SelectedApps);
        Assert.Equal(TunnelMode.SelectedApps, engine.Status().Mode);
    }

    [Fact]
    public void A_system_that_cannot_carry_everything_says_so_and_refuses()
    {
        using var engine = Engine(supportsFullTunnel: false);

        Assert.False(engine.Status().FullTunnelAvailable);
        Assert.Throws<UserError>(() => engine.SetMode(TunnelMode.AllTraffic));
        Assert.Equal(TunnelMode.SelectedApps, _store.Mode());
    }

    [Fact]
    public void A_stored_choice_the_system_cannot_honour_is_not_reported_as_in_effect()
    {
        _store.SetMode(TunnelMode.AllTraffic);
        using var engine = Engine(supportsFullTunnel: false);

        Assert.Equal(TunnelMode.SelectedApps, engine.Status().Mode);
    }

    [Fact]
    public void The_protocol_sets_the_mode_and_answers_with_the_status()
    {
        var tunnel = new FakeTunnel();
        var dispatcher = new ControlDispatcher(tunnel, _store, _log);

        var answer = Call(dispatcher, Methods.SetMode, new ModeRequest(TunnelMode.AllTraffic));

        Assert.True(answer.Ok, answer.Error);
        Assert.Equal(TunnelMode.AllTraffic, tunnel.Mode);
        Assert.Equal(TunnelMode.AllTraffic, answer.Result!.Value.Deserialize<StatusDto>(Protocol.Json)!.Mode);
        Assert.Contains("\"allTraffic\"", answer.Result!.Value.GetRawText());
    }

    [Fact]
    public void A_mode_that_does_not_exist_is_refused()
    {
        var tunnel = new FakeTunnel();
        var dispatcher = new ControlDispatcher(tunnel, _store, _log);

        var answer = Call(dispatcher, Methods.SetMode, new { mode = "everything" });

        Assert.False(answer.Ok);
        Assert.Equal(TunnelMode.SelectedApps, tunnel.Mode);
    }

    [Fact]
    public void A_status_from_an_older_service_reads_as_no_switch()
    {
        const string old = """
            {"phase":"connected","profileId":"a","profileName":"Ev","tunnelAddress":"10.8.0.2","since":null,
             "lastError":null,"socksPort":1080,"engineInstalled":true,"redirectorInstalled":true,
             "redirectorActive":true,"version":"0.3.0","launchesApps":false,"metrics":null}
            """;

        var status = JsonSerializer.Deserialize<StatusDto>(old, Protocol.Json)!;

        Assert.False(status.FullTunnelAvailable);
        Assert.Equal(TunnelMode.SelectedApps, status.Mode);
        Assert.False(status.TunnelDnsAvailable);
        Assert.False(status.DnsThroughTunnel);
    }

    // ---- name lookups through the tunnel -----------------------------------

    [Fact]
    public void The_choice_to_send_name_lookups_through_the_tunnel_is_kept_and_reported()
    {
        using (var engine = new TunnelEngine(
                   _store, _log, new StubPlatform(false, supportsTunnelDns: true), Path.Combine(_directory, "run")))
        {
            Assert.True(engine.Status().TunnelDnsAvailable);
            Assert.False(engine.Status().DnsThroughTunnel); // lookups stay on the normal connection until asked

            engine.SetDnsThroughTunnel(true);

            Assert.True(engine.Status().DnsThroughTunnel);
        }

        // Kept in the service's own file: another start of the service still knows.
        var reopened = new ServiceStore(_directory, new FakeProtector());
        Assert.True(reopened.DnsThroughTunnel());
    }

    [Fact]
    public void A_system_that_cannot_redirect_name_lookups_says_so_and_refuses()
    {
        _store.SetDnsThroughTunnel(true); // a file carried over from a system that could
        using var engine = Engine(supportsFullTunnel: true);

        Assert.False(engine.Status().TunnelDnsAvailable);
        Assert.False(engine.Status().DnsThroughTunnel);
        Assert.Throws<UserError>(() => engine.SetDnsThroughTunnel(false));
    }

    [Fact]
    public void The_protocol_sets_the_choice_for_name_lookups()
    {
        var tunnel = new FakeTunnel();
        var dispatcher = new ControlDispatcher(tunnel, _store, _log);

        var answer = Call(dispatcher, Methods.SetDns, new DnsRequest(true));

        Assert.True(answer.Ok, answer.Error);
        Assert.True(tunnel.DnsThroughTunnel);
    }

    private static Response Call(ControlDispatcher dispatcher, string method, object parameters)
    {
        var request = new Request(3, method, JsonSerializer.SerializeToElement(parameters, Protocol.Json));
        return JsonSerializer.Deserialize<Response>(
            dispatcher.Handle(JsonSerializer.Serialize(request, Protocol.Json)), Protocol.Json)!;
    }
}
