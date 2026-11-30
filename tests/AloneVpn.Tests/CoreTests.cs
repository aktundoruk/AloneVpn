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
        Assert.Equal("OpenVPN TAP-Windows6", config.Windows.Adapter);
        Assert.Equal(9000, config.Windows.RouteMetric);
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
    public void Windows_tunnel_does_not_take_over_routing_or_dns()
    {
        var args = OpenVpnArgs.ForWindows(@"C:\vpn\p.ovpn", "OpenVPN TAP-Windows6", 9000, "up", "down");
        var line = string.Join(' ', args);

        Assert.Equal(["--config", @"C:\vpn\p.ovpn"], args.Take(2));
        Assert.Contains("--route-nopull", args);
        Assert.Contains("--disable-dco", args);
        Assert.Equal("OpenVPN TAP-Windows6", args[args.IndexOf("--dev-node") + 1]);
        Assert.Contains("--route 0.0.0.0 0.0.0.0 vpn_gateway 9000", line);
        Assert.DoesNotContain("--auth-user-pass", args);
    }

    [Fact]
    public void Auth_file_overrides_the_profile_prompt()
    {
        var args = OpenVpnArgs.ForWindows(@"C:\vpn\p.ovpn", "tap", 9000, "up", "down", @"C:\vpn\auth.txt");

        Assert.Equal(["--auth-user-pass", @"C:\vpn\auth.txt"], args.TakeLast(2));
        Assert.True(args.IndexOf("--auth-user-pass") > args.IndexOf("--config"));
    }

    [Theory]
    [InlineData("""{ "windows": { "routeMetric": 5 } }""")] // would compete with the normal default route
    [InlineData("""{ "windows": { "adapter": "" } }""")]
    public void Unsafe_windows_values_are_rejected(string json) =>
        Assert.Throws<UserError>(() => AppConfig.Parse(json));

    [Theory]
    [InlineData("""{ "windows": { "apps": [""] } }""")]   // empty would mean "every program"
    [InlineData("""{ "windows": { "apps": ["  "] } }""")]
    [InlineData("""{ "windows": { "socksPort": 0 } }""")]
    public void Dangerous_app_and_port_values_are_rejected(string json) =>
        Assert.Throws<UserError>(() => AppConfig.Parse(json));

    [Fact]
    public void Redirector_config_sends_only_the_listed_apps_to_the_local_proxy()
    {
        var json = System.Text.Json.JsonDocument.Parse(
            AloneVpn.Windows.ProxiFyreConfig.Build(["Discord.exe"], 1080, dnsServer: null)).RootElement;
        var rule = json.GetProperty("proxies")[0];

        Assert.Equal(1, json.GetProperty("proxies").GetArrayLength());
        Assert.Equal(["Discord.exe"], rule.GetProperty("appNames").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal("127.0.0.1:1080", rule.GetProperty("socks5ProxyEndpoint").GetString());
        Assert.Equal(["TCP", "UDP"], rule.GetProperty("supportedProtocols").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal(["IPv4"], rule.GetProperty("supportedAddressFamilies").EnumerateArray().Select(a => a.GetString()));
        Assert.Contains("openvpn.exe", json.GetProperty("excludes").EnumerateArray().Select(a => a.GetString()));
        Assert.False(json.TryGetProperty("dns", out _)); // DNS stays on the normal connection by default
    }

    [Fact]
    public void Redirector_config_can_send_dns_through_the_proxy()
    {
        var json = System.Text.Json.JsonDocument.Parse(
            AloneVpn.Windows.ProxiFyreConfig.Build(["Discord.exe"], 1080, dnsServer: "1.1.1.1")).RootElement;
        var dns = json.GetProperty("dns");

        Assert.Equal("Proxy", dns.GetProperty("mode").GetString());
        Assert.Equal(json.GetProperty("proxies")[0].GetProperty("id").GetString(), dns.GetProperty("proxyId").GetString());
        Assert.Equal("1.1.1.1", dns.GetProperty("serverOverride").GetString());
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\ProxiFyre\\ProxiFyre.exe\" -displayname x", @"C:\Program Files\ProxiFyre\ProxiFyre.exe")]
    [InlineData(@"C:\Tools\ProxiFyre.exe -service", @"C:\Tools\ProxiFyre.exe")]
    [InlineData("", null)]
    public void Service_image_path_is_reduced_to_the_executable(string imagePath, string? expected) =>
        Assert.Equal(expected, AloneVpn.Windows.ProxiFyreConfig.ExecutableFromImagePath(imagePath));

    [Fact]
    public void Windows_adapter_names_may_contain_spaces()
    {
        var env = new Dictionary<string, string>
        {
            ["dev"] = "OpenVPN TAP-Windows6",
            ["ifconfig_local"] = "10.8.0.2",
            ["ifconfig_netmask"] = "255.255.255.0",
        };

        Assert.Throws<UserError>(() => TunnelInfo.FromEnvironment(env, []));
        Assert.Equal("OpenVPN TAP-Windows6", TunnelInfo.FromEnvironment(env, [], linuxDeviceName: false).Device);
    }

    [Fact]
    public void Hook_command_line_is_quoted_for_openvpn()
    {
        var line = OpenVpnArgs.HookCommandLine(
            ["/opt/my apps/alonevpn"], "hook-up", ["--ns", "alonevpn"], windowsPaths: false);

        Assert.Equal("\"/opt/my apps/alonevpn\" hook-up --ns alonevpn", line);
    }

    [Fact]
    public void Windows_hook_paths_use_forward_slashes()
    {
        // OpenVPN on Windows refuses a script path with backslashes before it even connects.
        var plain = OpenVpnArgs.HookCommandLine(
            [@"E:\Tools\alonevpn.exe"], "hook-up", [], windowsPaths: true);
        var spaced = OpenVpnArgs.HookCommandLine(
            [@"C:\Program Files\AloneVpn\alonevpn.exe"], "hook-down", [], windowsPaths: true);

        Assert.Equal("E:/Tools/alonevpn.exe hook-up", plain);
        Assert.Equal("\"C:/Program Files/AloneVpn/alonevpn.exe\" hook-down", spaced);
    }

    [Fact]
    public void Windows_hook_is_told_where_the_state_file_is()
    {
        // The hook cannot find ProgramData itself: OpenVPN runs it with an almost empty environment.
        var line = OpenVpnArgs.HookCommandLine(
            [@"E:\Tools\alonevpn.exe"], "hook-up", ["--state", @"C:\ProgramData\AloneVpn\state.json"],
            windowsPaths: true);

        Assert.Equal("E:/Tools/alonevpn.exe hook-up --state C:/ProgramData/AloneVpn/state.json", line);
        Assert.DoesNotContain('\\', line);
    }

    [Theory]
    [InlineData()]
    [InlineData("--state", "state.json")] // relative: would land in whatever directory OpenVPN runs in
    public void Windows_hook_refuses_to_guess_the_state_file(params string[] args) =>
        Assert.Throws<UserError>(() => AloneVpn.Windows.WindowsHook.Down(args));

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
