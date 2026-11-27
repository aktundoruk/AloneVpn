using AloneVpn.Cli;
using AloneVpn.Config;
using AloneVpn.OpenVpn;

namespace AloneVpn.Tests;

public class CoreTests
{
    [Fact]
    public void Empty_config_has_defaults()
    {
        var config = AppConfig.Parse("{}");

        Assert.Null(config.Profile);
        Assert.Equal("alonevpn", config.Linux.Namespace);
        Assert.Equal("alonetun0", config.Linux.TunName);
        Assert.Empty(config.Linux.Dns);
        Assert.Empty(config.Windows.Apps);
    }

    [Fact]
    public void Config_is_read_with_comments_and_any_casing()
    {
        var config = AppConfig.Parse(
            """
            {
              // which profile to connect with
              "profile": "/etc/alonevpn/home.ovpn",
              "linux": { "namespace": "vpn1", "dns": ["9.9.9.9"] },
              "Windows": { "apps": ["Discord.exe"] },
            }
            """);

        Assert.Equal("/etc/alonevpn/home.ovpn", config.Profile);
        Assert.Equal("vpn1", config.Linux.Namespace);
        Assert.Equal(["9.9.9.9"], config.Linux.Dns);
        Assert.Equal(["Discord.exe"], config.Windows.Apps);
    }

    [Theory]
    [InlineData("""{ "linux": { "namespace": "../etc" } }""")]
    [InlineData("""{ "linux": { "tunName": "a-name-longer-than-15" } }""")]
    [InlineData("""{ "linux": { "dns": ["not-an-ip"] } }""")]
    public void Unsafe_config_values_are_rejected(string json) =>
        Assert.Throws<UserError>(() => AppConfig.Parse(json));

    [Theory]
    [InlineData("OpenVPN 2.6.14 x86_64-pc-linux-gnu [SSL (OpenSSL)]", 2, 6)]
    [InlineData("OpenVPN 2.5.11 amd64-pc-linux-gnu", 2, 5)]
    public void OpenVpn_version_is_parsed(string output, int major, int minor) =>
        Assert.Equal(new Version(major, minor), OpenVpnBinary.ParseVersion(output));

    [Fact]
    public void Unknown_version_output_gives_null() =>
        Assert.Null(OpenVpnBinary.ParseVersion("command not found"));

    [Fact]
    public void Dco_is_disabled_only_where_the_option_exists()
    {
        var modern = OpenVpnArgs.ForLinuxNamespace("/p.ovpn", "alonetun0", new Version(2, 6), "up", "down");
        var legacy = OpenVpnArgs.ForLinuxNamespace("/p.ovpn", "alonetun0", new Version(2, 5), "up", "down");

        Assert.Contains("--disable-dco", modern);
        Assert.DoesNotContain("--disable-dco", legacy);
    }

    [Fact]
    public void OpenVpn_does_not_configure_the_host_and_overrides_follow_the_profile()
    {
        var args = OpenVpnArgs.ForLinuxNamespace("/p.ovpn", "alonetun0", new Version(2, 6), "up", "down");

        Assert.Equal(["--config", "/p.ovpn"], args.Take(2));
        Assert.Contains("--ifconfig-noexec", args);
        Assert.Contains("--route-noexec", args);
        Assert.Equal("alonetun0", args[args.IndexOf("--dev") + 1]);
    }

    [Fact]
    public void Hook_command_line_is_quoted_for_openvpn()
    {
        var line = OpenVpnArgs.HookCommandLine(["/opt/my apps/alonevpn"], "hook-up", "--ns", "alonevpn");

        Assert.Equal("\"/opt/my apps/alonevpn\" \"hook-up\" \"--ns\" \"alonevpn\"", line);
    }

    [Fact]
    public void Options_stop_at_the_wrapped_command()
    {
        var parsed = ParsedArgs.Parse(["--config", "c.json", "discord", "--config", "x"], "config");

        Assert.Equal("c.json", parsed.Options["config"]);
        Assert.Equal(["discord", "--config", "x"], parsed.Positional);
    }

    [Fact]
    public void Double_dash_passes_everything_through()
    {
        var parsed = ParsedArgs.Parse(["--", "--version"], "config");

        Assert.Equal(["--version"], parsed.Positional);
    }

    [Fact]
    public void Unknown_option_is_an_error() =>
        Assert.Throws<UserError>(() => ParsedArgs.Parse(["--nope"], "config"));
}
