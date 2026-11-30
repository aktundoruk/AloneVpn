using AloneVpn.Linux;
using AloneVpn.OpenVpn;

namespace AloneVpn.Tests;

public class LinuxPlanTests
{
    private static readonly TunnelInfo Subnet =
        new("alonetun0", 1500, "10.8.0.2", 24, null, null, 64, ["10.8.0.1"]);

    private static string[] Lines(List<string[]> plan) => plan.Select(step => string.Join(' ', step)).ToArray();

    [Fact]
    public void First_connect_moves_the_device_then_configures_it()
    {
        var plan = Lines(HookPlan.Build(Subnet, "alonevpn", deviceInRootNamespace: true));

        Assert.Equal(
        [
            "ip link set dev alonetun0 netns alonevpn",
            "ip -n alonevpn addr flush dev alonetun0",
            "ip -n alonevpn link set dev alonetun0 mtu 1500 up",
            "ip -n alonevpn addr add 10.8.0.2/24 dev alonetun0",
            "ip -n alonevpn route replace default dev alonetun0",
        ], plan);
    }

    [Fact]
    public void Reconnect_does_not_move_the_device_again()
    {
        var plan = Lines(HookPlan.Build(Subnet, "alonevpn", deviceInRootNamespace: false));

        Assert.DoesNotContain(plan, line => line.Contains(" netns "));
        Assert.Equal("ip -n alonevpn addr flush dev alonetun0", plan[0]);
    }

    [Fact]
    public void Point_to_point_address_uses_peer_syntax()
    {
        var p2p = Subnet with { Prefix4 = 32, Peer4 = "10.8.0.5" };

        var plan = Lines(HookPlan.Build(p2p, "alonevpn", deviceInRootNamespace: true));

        Assert.Contains("ip -n alonevpn addr add 10.8.0.2 peer 10.8.0.5 dev alonetun0", plan);
    }

    [Fact]
    public void Ipv6_adds_address_and_default_route()
    {
        var dual = Subnet with { Local6 = "fd00::2", Prefix6 = 64 };

        var plan = Lines(HookPlan.Build(dual, "alonevpn", deviceInRootNamespace: true));

        Assert.Contains("ip -n alonevpn -6 addr add fd00::2/64 dev alonetun0", plan);
        Assert.Contains("ip -n alonevpn -6 route replace default dev alonetun0", plan);
    }

    [Fact]
    public void Resolv_conf_lists_at_most_three_servers()
    {
        var text = DnsFiles.ResolvConf(["10.0.0.1", "10.0.0.2", "10.0.0.3", "10.0.0.4"]);

        Assert.Contains("nameserver 10.0.0.1\nnameserver 10.0.0.2\nnameserver 10.0.0.3\n", text);
        Assert.DoesNotContain("10.0.0.4", text);
    }

    [Fact]
    public void Nsswitch_hosts_line_is_forced_through_resolv_conf()
    {
        const string host = "passwd: files systemd\nhosts: mymachines resolve [!UNAVAIL=return] files myhostname dns\nnetworks: files\n";

        var rewritten = DnsFiles.Nsswitch(host);

        Assert.Equal("passwd: files systemd\nhosts: files dns\nnetworks: files\n", rewritten);
    }

    [Fact]
    public void Nsswitch_without_hosts_line_gets_one()
    {
        Assert.Equal("passwd: files\nhosts: files dns\n", DnsFiles.Nsswitch("passwd: files\n"));
    }

    [Fact]
    public void Normal_user_goes_through_sudo_and_drops_back_to_itself()
    {
        var env = new Dictionary<string, string>
        {
            ["PATH"] = "/home/u/bin:/usr/bin",
            ["HOME"] = "/home/u",
            ["USER"] = "u",
        };

        var plan = LinuxRun.BuildPlan("alonevpn", 1000, 1000, env, ["discord", "--start-minimized"]);

        Assert.Equal(
            "sudo -E -- ip netns exec alonevpn setpriv --reuid=1000 --regid=1000 --init-groups -- " +
            "env -u SUDO_USER -u SUDO_UID -u SUDO_GID -u SUDO_COMMAND " +
            "PATH=/home/u/bin:/usr/bin HOME=/home/u USER=u discord --start-minimized",
            string.Join(' ', plan));
    }

    [Fact]
    public void Sudo_invocation_drops_to_the_sudo_user()
    {
        var env = new Dictionary<string, string> { ["SUDO_UID"] = "1000", ["SUDO_GID"] = "1001" };

        var plan = LinuxRun.BuildPlan("alonevpn", 0, 0, env, ["discord"]);

        Assert.Equal(
            "ip netns exec alonevpn setpriv --reuid=1000 --regid=1001 --init-groups -- discord",
            string.Join(' ', plan));
    }

    [Fact]
    public void Plain_root_runs_as_root()
    {
        var plan = LinuxRun.BuildPlan("alonevpn", 0, 0, new Dictionary<string, string>(), ["curl", "ifconfig.me"]);

        Assert.Equal("ip netns exec alonevpn curl ifconfig.me", string.Join(' ', plan));
    }
}
