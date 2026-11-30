using AloneVpn.Ipc;
using AloneVpn.Mac;
using AloneVpn.OpenVpn;
using AloneVpn.Service;

namespace AloneVpn.Tests;

/// <summary>
/// The macOS backend cannot be run here; these pin down the parts that are
/// plain text or data, so that what is tried on a Mac is at least what was meant.
/// </summary>
public class MacTests
{
    [Fact]
    public void Pf_rules_translate_then_route_the_group_and_refuse_its_ipv6()
    {
        var rules = MacPf.Rules("utun5", "10.8.0.2", 701);

        Assert.Equal(
            "nat on utun5 inet from any to any -> 10.8.0.2\n" +
            "pass out quick route-to utun5 inet proto { tcp, udp } from any to any group 701 keep state\n" +
            "block return out quick inet6 proto { tcp, udp } from any to any group 701\n",
            rules);
    }

    [Theory]
    [InlineData("utun5; pass all", "10.8.0.2")] // would add a rule of its own
    [InlineData("", "10.8.0.2")]
    [InlineData("utun5", "10.8.0.2 } pass")]
    [InlineData("utun5", "fd00::2")]             // the tunnel is IPv4 only
    public void Pf_rules_are_not_built_from_unexpected_values(string device, string address) =>
        Assert.Throws<UserError>(() => MacPf.Rules(device, address, 701));

    [Fact]
    public void Pf_enable_token_is_read_from_pfctl_output()
    {
        Assert.Equal("17592186044419", MacPf.EnableToken("pf enabled\nToken : 17592186044419\n"));
        Assert.Null(MacPf.EnableToken("pfctl: pf already enabled\n"));
    }

    [Fact]
    public void Group_id_is_read_from_dscl_output()
    {
        Assert.Equal(701u, MacPf.GroupId("PrimaryGroupID: 701\n"));
        Assert.Null(MacPf.GroupId("<dscl_cmd> DS Error: -14136 (eDSRecordNotFound)\n"));
    }

    [Fact]
    public void Program_is_started_in_the_users_session_through_our_own_helper() =>
        Assert.Equal(
            ["asuser", "501", "/usr/local/lib/alonevpn/alonevpn", "drop-exec"],
            MacLauncher.Command(501, ["/usr/local/lib/alonevpn/alonevpn"]));

    [Fact]
    public void Helper_is_told_to_run_as_the_caller_with_the_tunnel_group_first()
    {
        var request = new LaunchRequest(
            ["/Applications/Discord.app/Contents/MacOS/Discord"],
            new Dictionary<string, string> { ["HOME"] = "/Users/u", ["BAD=NAME"] = "x" },
            "/Users/u");

        var payload = MacLauncher.BuildPayload(new CallerIdentity(501, 20), 701, request, [20, 12, 61, 701]);

        Assert.Equal(501u, payload.UserId);
        Assert.Equal(701u, payload.GroupId);
        Assert.Equal([701u, 20u, 12u, 61u], payload.Groups);
        Assert.Equal("/Users/u", payload.WorkingDirectory);
        Assert.Equal(["/Applications/Discord.app/Contents/MacOS/Discord"], payload.Command);
        Assert.Equal(new Dictionary<string, string> { ["HOME"] = "/Users/u" }, payload.Environment);
    }

    [Fact]
    public void Tunnel_group_survives_when_the_user_has_more_groups_than_the_system_allows()
    {
        var many = Enumerable.Range(1000, 40).Select(g => (uint)g);

        var payload = MacLauncher.BuildPayload(
            new CallerIdentity(501, 20), 701, new LaunchRequest(["/bin/true"]), many);

        Assert.Equal(16, payload.Groups.Length);
        Assert.Equal(701u, payload.Groups[0]);
    }

    [Fact]
    public void Nothing_is_launched_as_root_or_without_a_program()
    {
        Assert.Throws<UserError>(() => MacLauncher.BuildPayload(
            new CallerIdentity(0, 0), 701, new LaunchRequest(["/bin/sh"]), []));
        Assert.Throws<UserError>(() => MacLauncher.BuildPayload(
            new CallerIdentity(501, 20), 701, new LaunchRequest([]), []));
    }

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
    public void Mac_tunnel_leaves_routing_and_dns_alone_and_needs_no_hook()
    {
        var args = OpenVpnArgs.ForMacService("/var/db/alonevpn/run/active.ovpn", 7505, "/var/db/alonevpn/run/management.pw");

        Assert.Equal(["--config", "/var/db/alonevpn/run/active.ovpn"], args.Take(2));
        Assert.Equal("utun", args[args.IndexOf("--dev") + 1]);
        Assert.Contains("--route-nopull", args);
        Assert.DoesNotContain("--up", args);
        Assert.DoesNotContain("--script-security", args);
    }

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
