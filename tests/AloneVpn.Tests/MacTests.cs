using AloneVpn.Ipc;
using AloneVpn.Mac;
using AloneVpn.OpenVpn;
using AloneVpn.Service;

namespace AloneVpn.Tests;

/// <summary>
/// The parts of the macOS backend that are plain text or data; the rest needs
/// root and a real server (see CLAUDE.md).
/// </summary>
public class MacTests
{
    [Fact]
    public void Peer_identity_is_read_from_the_macos_credential_structure()
    {
        // struct xucred { u_int version = 0; uid_t uid = 501; short ngroups = 2; gid_t groups[] = { 20, 12, ... } }
        var credentials = new byte[76];
        BitConverter.GetBytes(501u).CopyTo(credentials, 4);
        BitConverter.GetBytes((short)2).CopyTo(credentials, 8);
        BitConverter.GetBytes(20u).CopyTo(credentials, 12);
        BitConverter.GetBytes(12u).CopyTo(credentials, 16);

        Assert.Equal(new CallerIdentity(501, 20), UnixControlServer.ParseXucred(credentials));
        Assert.Null(UnixControlServer.ParseXucred(credentials.AsSpan(0, 8))); // truncated
        Assert.Null(UnixControlServer.ParseXucred(new byte[76]));            // no groups reported
    }

    [Fact]
    public void Mac_tunnel_leaves_routing_and_dns_alone_and_runs_nothing()
    {
        var args = OpenVpnArgs.ForMacService("/var/db/alonevpn/run/active.ovpn", 7505, "/var/db/alonevpn/run/management.pw");

        Assert.Equal(["--config", "/var/db/alonevpn/run/active.ovpn"], args.Take(2));
        Assert.Equal("utun", args[args.IndexOf("--dev") + 1]);
        Assert.Contains("--route-nopull", args);
        Assert.Equal("disable", args[args.IndexOf("--dns-updown") + 1]);
        Assert.DoesNotContain("--redirect-gateway", args);
        Assert.DoesNotContain("--up", args);
        Assert.DoesNotContain("--script-security", args);
    }

    [Fact]
    public void Mac_full_tunnel_routes_everything_refuses_ipv6_and_sets_dns_through_openvpns_script()
    {
        var args = OpenVpnArgs.ForMacService(
            "/var/db/alonevpn/run/active.ovpn", 7505, "/var/db/alonevpn/run/management.pw",
            new FullTunnel(["1.1.1.1", "1.0.0.1"], BlockIpv6: true), "/usr/local/lib/alonevpn/dns-updown");

        Assert.Contains("--route-nopull", args); // still: the server decides nothing
        Assert.Equal(["def1", "ipv6"], args.Skip(args.IndexOf("--redirect-gateway") + 1).Take(2));
        Assert.Contains("--block-ipv6", args);
        Assert.Contains("--ifconfig-ipv6", args);
        Assert.Equal(["server", "0", "address", "1.1.1.1", "1.0.0.1"], args.Skip(args.IndexOf("--dns") + 1).Take(5));
        Assert.Equal("/usr/local/lib/alonevpn/dns-updown", args[args.IndexOf("--dns-updown") + 1]);
        Assert.Equal("2", args[args.IndexOf("--script-security") + 1]);
        Assert.DoesNotContain("--dhcp-option", args);
    }

    [Fact]
    public void Mac_full_tunnel_is_refused_without_the_dns_script() =>
        // Everything through the tunnel but name lookups outside it would be a leak, not a mode.
        Assert.Throws<UserError>(() => OpenVpnArgs.ForMacService(
            "c", 7505, "p", new FullTunnel(["1.1.1.1"], BlockIpv6: true), dnsUpdown: null));

    [Fact]
    public void App_bundle_executable_is_found_by_declared_name_then_bundle_name_then_only_file()
    {
        var root = Path.Combine(Path.GetTempPath(), "alonevpn-macapps-" + Guid.NewGuid().ToString("N"));
        try
        {
            string Bundle(string name, params string[] files)
            {
                var bundle = Path.Combine(root, name + ".app");
                var folder = Directory.CreateDirectory(Path.Combine(bundle, "Contents", "MacOS")).FullName;
                foreach (var file in files)
                    File.WriteAllText(Path.Combine(folder, file), "");
                return bundle;
            }

            var declared = Bundle("Discord", "Discord", "Discord Helper");
            var byBundleName = Bundle("Telegram", "Telegram", "updater");
            var onlyFile = Bundle("Oddly Named", "launcher");
            var ambiguous = Bundle("Unclear", "one", "two");

            Assert.EndsWith("Discord Helper", MacApps.ExecutablePath(declared, "Discord Helper"));
            Assert.EndsWith(Path.Combine("MacOS", "Telegram"), MacApps.ExecutablePath(byBundleName, null));
            Assert.EndsWith("launcher", MacApps.ExecutablePath(onlyFile, "missing"));
            Assert.Null(MacApps.ExecutablePath(ambiguous, null));
            Assert.Null(MacApps.ExecutablePath(Path.Combine(root, "Nothing.app"), null));
            // A declared name must not lead outside the bundle.
            Assert.EndsWith(Path.Combine("MacOS", "Telegram"), MacApps.ExecutablePath(byBundleName, "../../../../etc/passwd"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
