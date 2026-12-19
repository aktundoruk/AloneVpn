using System.Text.Json;
using AloneVpn.Ipc;
using AloneVpn.Service;

namespace AloneVpn.Tests;

public class ProfileSanitizerTests
{
    private const string TypicalProfile =
        """
        # exported by the server
        client
        dev tun
        remote vpn.example.net 1194 udp
        remote vpn.example.net 443 tcp
        cipher AES-256-CBC
        setenv FORWARD_COMPATIBLE 1
        setenv opt tls-version-min 1.0 or-highest
        auth-user-pass
        key-direction 1
        <ca>
        -----BEGIN CERTIFICATE-----
        MIIB
        -----END CERTIFICATE-----
        </ca>
        <tls-auth>
        0123abcd
        </tls-auth>
        """;

    [Fact]
    public void Ordinary_client_profile_survives_intact()
    {
        var result = ProfileSanitizer.Sanitize(TypicalProfile);

        Assert.Empty(result.Removed);
        Assert.Equal("vpn.example.net:1194", result.Server);
        Assert.True(result.NeedsCredentials);
        Assert.Contains("cipher AES-256-CBC\n", result.Text);
        Assert.Contains("setenv opt tls-version-min 1.0 or-highest\n", result.Text);
        Assert.Contains("<ca>\n-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----\n</ca>\n", result.Text);
        Assert.Contains("<tls-auth>\n0123abcd\n</tls-auth>\n", result.Text);
        Assert.DoesNotContain("exported by", result.Text);
    }

    [Theory]
    [InlineData("up C:\\evil.bat")]                 // runs a program
    [InlineData("--up C:\\evil.bat")]
    [InlineData("down /tmp/x.sh")]
    [InlineData("route-up x.cmd")]
    [InlineData("tls-verify x.cmd")]
    [InlineData("plugin evil.dll")]                 // loads code into OpenVPN
    [InlineData("pkcs11-providers evil.dll")]
    [InlineData("script-security 3")]
    [InlineData("log C:\\Windows\\System32\\x.dll")] // writes a file as the service
    [InlineData("log-append x")]
    [InlineData("status x")]
    [InlineData("writepid x")]
    [InlineData("config other.ovpn")]               // pulls in an unchecked file
    [InlineData("management 0.0.0.0 7505")]         // opens a control port
    [InlineData("cd C:\\")]
    [InlineData("dev-node other")]
    [InlineData("setenv opt up C:\\evil.bat")]      // the same, smuggled as "optional"
    [InlineData("setenv PATH C:\\evil")]
    [InlineData("some-future-directive x")]         // unknown means not allowed
    public void Anything_that_could_run_or_write_is_removed(string directive)
    {
        var result = ProfileSanitizer.Sanitize($"client\nremote a.example 1194\n{directive}\n");

        Assert.Single(result.Removed);
        Assert.Equal("client\nremote a.example 1194\n", result.Text);
    }

    [Theory]
    [InlineData("ca ca.crt")]
    [InlineData("cert client.crt")]
    [InlineData("key client.key")]
    [InlineData("tls-auth ta.key 1")]
    public void Key_material_must_be_inline_not_a_file_to_read(string directive)
    {
        var result = ProfileSanitizer.Sanitize($"client\nremote a.example 1194\n{directive}\n");

        Assert.Single(result.Removed);
        Assert.DoesNotContain(directive, result.Text);
    }

    [Fact]
    public void Credentials_file_argument_is_dropped_but_the_need_is_kept()
    {
        var result = ProfileSanitizer.Sanitize("remote a.example 1194\nauth-user-pass C:\\secrets.txt\n");

        Assert.True(result.NeedsCredentials);
        Assert.Contains("auth-user-pass\n", result.Text);
        Assert.DoesNotContain("secrets", result.Text);
    }

    [Fact]
    public void Routing_directives_vanish_without_a_warning()
    {
        var result = ProfileSanitizer.Sanitize(
            "remote a.example 1194\nredirect-gateway def1\nroute 10.0.0.0 255.0.0.0\ndhcp-option DNS 10.0.0.1\nblock-outside-dns\n");

        Assert.Empty(result.Removed); // not dangerous, just not the profile's decision here
        Assert.Equal("remote a.example 1194\n", result.Text);
    }

    [Fact]
    public void Unknown_and_unterminated_blocks_are_removed()
    {
        var unknown = ProfileSanitizer.Sanitize("remote a.example 1194\n<script>\nevil\n</script>\nverb 3\n");
        var open = ProfileSanitizer.Sanitize("remote a.example 1194\n<ca>\nMIIB\nverb 3\n");

        Assert.Equal("remote a.example 1194\nverb 3\n", unknown.Text);
        Assert.Single(unknown.Removed);
        Assert.Equal("remote a.example 1194\n", open.Text);
        Assert.Single(open.Removed);
    }

    [Fact]
    public void Connection_blocks_are_checked_line_by_line()
    {
        var result = ProfileSanitizer.Sanitize(
            "client\n<connection>\nremote a.example 443 tcp\nup evil.bat\n</connection>\n");

        Assert.Equal("client\n<connection>\nremote a.example 443 tcp\n</connection>\n", result.Text);
        Assert.Equal("a.example:443", result.Server);
        Assert.Single(result.Removed);
    }
}

public class ManagementProtocolTests
{
    [Fact]
    public void Hold_and_credential_requests_are_recognised()
    {
        Assert.IsType<ManagementEvent.Hold>(ManagementClient.Parse(">HOLD:Waiting for hold release:0"));

        var auth = Assert.IsType<ManagementEvent.NeedPassword>(
            ManagementClient.Parse(">PASSWORD:Need 'Auth' username/password"));
        Assert.Equal("Auth", auth.Kind);
        Assert.True(auth.UsernameToo);

        var key = Assert.IsType<ManagementEvent.NeedPassword>(
            ManagementClient.Parse(">PASSWORD:Need 'Private Key' password"));
        Assert.Equal("Private Key", key.Kind);
        Assert.False(key.UsernameToo);
    }

    [Fact]
    public void Rejected_password_is_recognised()
    {
        var rejected = Assert.IsType<ManagementEvent.PasswordRejected>(
            ManagementClient.Parse(">PASSWORD:Verification Failed: 'Auth'"));

        Assert.Equal("Auth", rejected.Kind);
    }

    [Fact]
    public void Connected_state_carries_the_tunnel_address()
    {
        var state = Assert.IsType<ManagementEvent.State>(
            ManagementClient.Parse(">STATE:1700000000,CONNECTED,SUCCESS,10.8.0.2,203.0.113.5,1194,,"));

        Assert.Equal("CONNECTED", state.Name);
        Assert.Equal("10.8.0.2", state.LocalAddress);
    }

    [Fact]
    public void Exit_state_carries_its_reason_and_no_address()
    {
        var state = Assert.IsType<ManagementEvent.State>(
            ManagementClient.Parse(">STATE:1700000000,EXITING,auth-failure,,,,,"));

        Assert.Equal("auth-failure", state.Detail);
        Assert.Null(state.LocalAddress);
    }

    [Fact]
    public void Fatal_error_is_recognised() =>
        Assert.Equal(
            "ERROR: could not read Auth username/password/ok/string from management interface",
            Assert.IsType<ManagementEvent.Fatal>(ManagementClient.Parse(
                ">FATAL:ERROR: could not read Auth username/password/ok/string from management interface")).Message);

    [Theory]
    [InlineData("ENTER PASSWORD:SUCCESS: password is correct")] // prompt glued to the reply
    [InlineData("SUCCESS: hold release succeeded")]
    [InlineData(">INFO:OpenVPN Management Interface Version 6 -- type 'help' for more info")]
    [InlineData("")]
    public void Replies_and_banners_are_ignored(string line) =>
        Assert.Null(ManagementClient.Parse(line));

    [Fact]
    public void Prompt_glued_to_a_notification_does_not_hide_it() =>
        Assert.IsType<ManagementEvent.Hold>(ManagementClient.Parse("ENTER PASSWORD:>HOLD:Waiting for hold release:0"));

    [Fact]
    public void Credentials_are_quoted_so_they_cannot_break_out_of_the_command() =>
        Assert.Equal("\"pa\\\"ss\\\\word\"", ManagementClient.Quote("pa\"ss\\word"));

    [Fact]
    public void The_interface_password_does_not_reach_the_log_when_OpenVPN_prints_it() =>
        Assert.Equal(
            "MANAGEMENT: CMD '***'",
            TunnelEngine.ForLog("2026-01-01 10:00:00 MANAGEMENT: CMD '0A1B2C3D'", "0A1B2C3D"));
}

public class ServiceStoreTests : IDisposable
{
    private const string Profile = "client\nremote vpn.example.net 1194 udp\nauth-user-pass\n";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "alonevpn-test-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceStore _store;
    private readonly FakeTunnel _tunnel = new();
    private readonly ControlDispatcher _dispatcher;

    public ServiceStoreTests()
    {
        _store = new ServiceStore(_directory, new FakeProtector());
        _dispatcher = new ControlDispatcher(_tunnel, _store, new LogBuffer());
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private Response Call(string method, object? parameters = null)
    {
        var request = new Request(7, method,
            parameters is null ? null : JsonSerializer.SerializeToElement(parameters, Protocol.Json));
        return JsonSerializer.Deserialize<Response>(
            _dispatcher.Handle(JsonSerializer.Serialize(request, Protocol.Json)), Protocol.Json)!;
    }

    private T Result<T>(Response response)
    {
        Assert.True(response.Ok, response.Error);
        return response.Result!.Value.Deserialize<T>(Protocol.Json)!;
    }

    [Fact]
    public void Imported_profile_is_listed_and_survives_a_restart()
    {
        var imported = _store.Import("Ev", Profile);

        var reopened = new ServiceStore(_directory, new FakeProtector()).Profiles();

        var profile = Assert.Single(reopened);
        Assert.Equal(imported.Profile.Id, profile.Id);
        Assert.Equal("Ev", profile.Name);
        Assert.Equal("vpn.example.net:1194", profile.Server);
        Assert.True(profile.NeedsCredentials);
        Assert.False(profile.HasCredentials);
    }

    [Fact]
    public void Something_that_is_not_a_profile_is_refused() =>
        Assert.Throws<UserError>(() => _store.Import("x", "hello world"));

    [Fact]
    public void Password_round_trips_but_is_not_stored_in_the_clear()
    {
        var id = _store.Import("Ev", Profile).Profile.Id;

        _store.SetCredentials(id, "kullanici", "s3cret-Parola!");

        var opened = _store.Open(id);
        Assert.Equal("kullanici", opened.Username);
        Assert.Equal("s3cret-Parola!", opened.Password);
        Assert.True(_store.Find(id)!.HasCredentials);
        foreach (var file in Directory.GetFiles(_directory, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("s3cret-Parola!", File.ReadAllText(file));
    }

    [Fact]
    public void Profile_tampered_with_on_disk_is_still_sanitized_when_used()
    {
        var id = _store.Import("Ev", Profile).Profile.Id;
        var file = Directory.GetFiles(Path.Combine(_directory, "profiles")).Single();
        File.AppendAllText(file, "\nup C:\\evil.bat\nplugin evil.dll\n");

        var opened = _store.Open(id);

        Assert.DoesNotContain("evil", opened.Config.Text);
    }

    [Theory]
    [InlineData("")]     // would mean "every program" to the redirector
    [InlineData("   ")]
    public void Empty_app_entry_is_refused(string entry) =>
        Assert.Throws<UserError>(() => _store.SetApps(["Discord.exe", entry]));

    [Fact]
    public void Apps_are_trimmed_and_deduplicated()
    {
        _store.SetApps([" Discord.exe ", "discord.exe", "Telegram.exe"]);

        Assert.Equal(["Discord.exe", "Telegram.exe"], _store.Apps());
    }

    [Fact]
    public void Protocol_import_then_list_then_delete()
    {
        var imported = Result<ImportProfileResult>(Call(Methods.ImportProfile, new ImportProfileRequest("İş", Profile + "up evil.bat\n")));
        Assert.Single(imported.RemovedDirectives);

        var listed = Result<List<ProfileDto>>(Call(Methods.ListProfiles));
        Assert.Equal("İş", Assert.Single(listed).Name);

        var afterDelete = Result<List<ProfileDto>>(Call(Methods.DeleteProfile, new ProfileIdRequest(imported.Profile.Id)));
        Assert.Empty(afterDelete);
    }

    [Fact]
    public void Profile_in_use_cannot_be_deleted()
    {
        var id = _store.Import("Ev", Profile).Profile.Id;
        _tunnel.Phase = TunnelPhase.Connected;
        _tunnel.ProfileId = id;

        var response = Call(Methods.DeleteProfile, new ProfileIdRequest(id));

        Assert.False(response.Ok);
        Assert.Single(_store.Profiles());
    }

    [Fact]
    public void Setting_apps_tells_the_tunnel_to_apply_them()
    {
        var apps = Result<AppsDto>(Call(Methods.SetApps, new AppsDto(["Discord.exe"])));

        Assert.Equal(["Discord.exe"], apps.Apps);
        Assert.Equal(1, _tunnel.AppsChangedCalls);
    }

    [Fact]
    public void Connect_reaches_the_tunnel_and_status_comes_back()
    {
        var status = Result<StatusDto>(Call(Methods.Connect, new ProfileIdRequest("abc")));

        Assert.Equal("abc", _tunnel.ConnectedTo);
        Assert.Equal(TunnelPhase.Disconnected, status.Phase);
        Assert.Equal(1080, status.SocksPort);
    }

    [Fact]
    public void Bad_requests_get_an_error_answer_with_the_same_id()
    {
        var unknown = Call("no.such.method");
        var missing = Call(Methods.Connect);
        var garbage = JsonSerializer.Deserialize<Response>(_dispatcher.Handle("this is not json"), Protocol.Json)!;

        Assert.False(unknown.Ok);
        Assert.Equal(7, unknown.Id);
        Assert.False(missing.Ok);
        Assert.False(garbage.Ok);
    }

    [Fact]
    public void Log_returns_only_lines_after_the_given_one()
    {
        var log = new LogBuffer(capacity: 3);
        foreach (var line in new[] { "a", "b", "c", "d" })
            log.Add(line);

        var (last, all) = log.After(0);
        var (_, newer) = log.After(3);

        Assert.Equal(4, last);
        Assert.Equal(3, all.Count); // the oldest line fell out
        Assert.EndsWith(" d", Assert.Single(newer));
    }
}

public class ProfileUpdateTests : IDisposable
{
    private const string Profile = "client\nremote vpn.example.net 1194 udp\nauth-user-pass\n";
    private const string Moved = "client\nremote 203.0.113.5 443 tcp\nauth-user-pass\nup evil.bat\n";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "alonevpn-test-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceStore _store;
    private readonly FakeTunnel _tunnel = new();
    private readonly ControlDispatcher _dispatcher;

    public ProfileUpdateTests()
    {
        _store = new ServiceStore(_directory, new FakeProtector());
        _dispatcher = new ControlDispatcher(_tunnel, _store, new LogBuffer());
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private Response Call(string method, object? parameters = null)
    {
        var request = new Request(7, method,
            parameters is null ? null : JsonSerializer.SerializeToElement(parameters, Protocol.Json));
        return JsonSerializer.Deserialize<Response>(
            _dispatcher.Handle(JsonSerializer.Serialize(request, Protocol.Json)), Protocol.Json)!;
    }

    [Fact]
    public void Renaming_keeps_everything_else()
    {
        var id = _store.Import("Ev", Profile).Profile.Id;
        _store.SetCredentials(id, "kullanici", "parola-1");

        var updated = _store.Update(id, "  İş yeri  ", null);

        Assert.Equal("İş yeri", updated.Profile.Name);
        Assert.Equal(id, updated.Profile.Id);
        Assert.Equal("vpn.example.net:1194", updated.Profile.Server);
        Assert.True(updated.Profile.HasCredentials);
        Assert.Empty(updated.RemovedDirectives);
        Assert.Equal("parola-1", _store.Open(id).Password);
    }

    [Fact]
    public void New_connection_settings_replace_the_old_and_keep_the_credentials()
    {
        var id = _store.Import("Ev", Profile).Profile.Id;
        _store.SetCredentials(id, "kullanici", "parola-1");

        var updated = _store.Update(id, null, Moved);

        Assert.Equal("Ev", updated.Profile.Name);
        Assert.Equal("203.0.113.5:443", updated.Profile.Server);
        Assert.Single(updated.RemovedDirectives); // the script line is reported, as on import
        var opened = _store.Open(id);
        Assert.Contains("203.0.113.5", opened.Config.Text);
        Assert.DoesNotContain("evil", opened.Config.Text);
        Assert.Equal("kullanici", opened.Username);
        Assert.Equal("parola-1", opened.Password);
        Assert.Single(_store.Profiles());
    }

    [Fact]
    public void An_update_survives_a_restart()
    {
        var id = _store.Import("Ev", Profile).Profile.Id;
        _store.Update(id, "Yeni ad", Moved);

        var reopened = new ServiceStore(_directory, new FakeProtector());

        var profile = Assert.Single(reopened.Profiles());
        Assert.Equal("Yeni ad", profile.Name);
        Assert.Equal("203.0.113.5:443", profile.Server);
    }

    [Theory]
    [InlineData("", null)]                              // an empty name
    [InlineData("a\nb", null)]                          // a control character in the name
    [InlineData(null, "this is not a profile")]         // no remote line
    [InlineData(null, null)]                            // nothing to change
    public void Unusable_updates_are_refused_and_change_nothing(string? name, string? content)
    {
        var id = _store.Import("Ev", Profile).Profile.Id;

        Assert.Throws<UserError>(() => _store.Update(id, name, content));

        var profile = Assert.Single(_store.Profiles());
        Assert.Equal("Ev", profile.Name);
        Assert.Equal("vpn.example.net:1194", profile.Server);
    }

    [Fact]
    public void An_unknown_profile_cannot_be_updated() =>
        Assert.Throws<UserError>(() => _store.Update("nope", "Ad", null));

    [Fact]
    public void Protocol_update_changes_name_and_settings()
    {
        var id = _store.Import("Ev", Profile).Profile.Id;

        var response = Call(Methods.UpdateProfile, new UpdateProfileRequest(id, "İş", Moved));

        Assert.True(response.Ok, response.Error);
        var result = response.Result!.Value.Deserialize<ImportProfileResult>(Protocol.Json)!;
        Assert.Equal("İş", result.Profile.Name);
        Assert.Equal("203.0.113.5:443", result.Profile.Server);
    }

    [Fact]
    public void The_profile_in_use_can_be_renamed_but_not_given_other_settings()
    {
        var id = _store.Import("Ev", Profile).Profile.Id;
        _tunnel.Phase = TunnelPhase.Connected;
        _tunnel.ProfileId = id;

        var settings = Call(Methods.UpdateProfile, new UpdateProfileRequest(id, null, Moved));
        var rename = Call(Methods.UpdateProfile, new UpdateProfileRequest(id, "Başka ad"));

        Assert.False(settings.Ok);
        Assert.Contains("bağlantıyı kesin", settings.Error);
        Assert.True(rename.Ok, rename.Error);
        var profile = Assert.Single(_store.Profiles());
        Assert.Equal("Başka ad", profile.Name);
        Assert.Equal("vpn.example.net:1194", profile.Server);
    }

    [Fact]
    public void Another_profile_can_be_changed_while_one_is_in_use()
    {
        var used = _store.Import("Ev", Profile).Profile.Id;
        var other = _store.Import("İş", Profile).Profile.Id;
        _tunnel.Phase = TunnelPhase.Connected;
        _tunnel.ProfileId = used;

        Assert.True(Call(Methods.UpdateProfile, new UpdateProfileRequest(other, null, Moved)).Ok);
    }
}
