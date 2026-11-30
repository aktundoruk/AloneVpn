using AloneVpn.OpenVpn;
using AloneVpn.Net;

namespace AloneVpn.Tests;

public class TunnelInfoTests
{
    private static Dictionary<string, string> SubnetEnv() => new()
    {
        ["dev"] = "alonetun0",
        ["tun_mtu"] = "1400",
        ["ifconfig_local"] = "10.8.0.2",
        ["ifconfig_netmask"] = "255.255.255.0",
        ["route_vpn_gateway"] = "10.8.0.1",
    };

    [Theory]
    [InlineData("255.255.255.0", 24)]
    [InlineData("255.255.255.255", 32)]
    [InlineData("255.255.252.0", 22)]
    [InlineData("0.0.0.0", 0)]
    public void Netmask_converts_to_prefix(string mask, int prefix) =>
        Assert.Equal(prefix, IpText.NetmaskToPrefix(mask));

    [Theory]
    [InlineData("255.0.255.0")]
    [InlineData("255.255")]
    [InlineData("not-a-mask")]
    public void Bad_netmask_is_rejected(string mask) =>
        Assert.Throws<UserError>(() => IpText.NetmaskToPrefix(mask));

    [Theory]
    [InlineData("10.8")] // IPAddress.TryParse would read this as 10.0.0.8
    [InlineData("1")]
    [InlineData("")]
    [InlineData("fe80::1%eth0")]
    public void Shorthand_and_scoped_addresses_are_rejected(string text) =>
        Assert.Null(IpText.Normalize(text));

    [Fact]
    public void Subnet_topology_uses_netmask()
    {
        var info = TunnelInfo.FromEnvironment(SubnetEnv(), []);

        Assert.Equal("alonetun0", info.Device);
        Assert.Equal(1400, info.Mtu);
        Assert.Equal("10.8.0.2", info.Local4);
        Assert.Equal(24, info.Prefix4);
        Assert.Null(info.Peer4);
        Assert.Null(info.Local6);
    }

    [Fact]
    public void Point_to_point_topology_uses_peer()
    {
        var env = SubnetEnv();
        env.Remove("ifconfig_netmask");
        env["ifconfig_remote"] = "10.8.0.5";

        var info = TunnelInfo.FromEnvironment(env, []);

        Assert.Equal("10.8.0.5", info.Peer4);
        Assert.Equal(32, info.Prefix4);
    }

    [Fact]
    public void Missing_address_is_an_error()
    {
        var env = SubnetEnv();
        env.Remove("ifconfig_local");

        Assert.Throws<UserError>(() => TunnelInfo.FromEnvironment(env, []));
    }

    [Fact]
    public void Device_name_with_shell_characters_is_rejected()
    {
        var env = SubnetEnv();
        env["dev"] = "tun0; reboot";

        Assert.Throws<UserError>(() => TunnelInfo.FromEnvironment(env, []));
    }

    [Fact]
    public void Pushed_dns_is_read_in_push_order()
    {
        var env = SubnetEnv();
        env["foreign_option_2"] = "dhcp-option DNS 10.8.0.53";
        env["foreign_option_1"] = "dhcp-option DNS 10.8.0.1";
        env["foreign_option_3"] = "dhcp-option DOMAIN example.test";

        var info = TunnelInfo.FromEnvironment(env, []);

        Assert.Equal(["10.8.0.1", "10.8.0.53"], info.Dns);
    }

    [Fact]
    public void Modern_dns_push_wins_over_classic()
    {
        var env = SubnetEnv();
        env["foreign_option_1"] = "dhcp-option DNS 10.8.0.1";
        env["dns_server_0_address_1"] = "10.8.0.99";

        var info = TunnelInfo.FromEnvironment(env, []);

        Assert.Equal(["10.8.0.99", "10.8.0.1"], info.Dns);
    }

    [Fact]
    public void Config_dns_replaces_pushed_dns()
    {
        var env = SubnetEnv();
        env["foreign_option_1"] = "dhcp-option DNS 10.8.0.1";

        var info = TunnelInfo.FromEnvironment(env, ["9.9.9.9"]);

        Assert.Equal(["9.9.9.9"], info.Dns);
    }

    [Fact]
    public void Built_in_dns_is_used_when_nothing_is_pushed()
    {
        var info = TunnelInfo.FromEnvironment(SubnetEnv(), []);

        Assert.Equal(TunnelInfo.BuiltInDns, info.Dns);
    }

    [Fact]
    public void Ipv6_dns_is_dropped_without_an_ipv6_tunnel()
    {
        var env = SubnetEnv();
        env["foreign_option_1"] = "dhcp-option DNS6 fd00::1";
        env["foreign_option_2"] = "dhcp-option DNS 10.8.0.1";

        var info = TunnelInfo.FromEnvironment(env, []);

        Assert.Equal(["10.8.0.1"], info.Dns);
    }

    [Fact]
    public void Ipv6_tunnel_is_picked_up()
    {
        var env = SubnetEnv();
        env["ifconfig_ipv6_local"] = "fd00::2";
        env["ifconfig_ipv6_netbits"] = "112";
        env["foreign_option_1"] = "dhcp-option DNS6 fd00::1";

        var info = TunnelInfo.FromEnvironment(env, []);

        Assert.Equal("fd00::2", info.Local6);
        Assert.Equal(112, info.Prefix6);
        Assert.Equal(["fd00::1"], info.Dns);
    }
}
