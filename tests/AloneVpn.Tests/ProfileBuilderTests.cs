using AloneVpn.Ipc;
using AloneVpn.Service;

namespace AloneVpn.Tests;

public class ProfileBuilderTests
{
    private const string Ca = "-----BEGIN CERTIFICATE-----\nMIIBca\n-----END CERTIFICATE-----";
    private const string Cert = "-----BEGIN CERTIFICATE-----\nMIIBclient\n-----END CERTIFICATE-----";
    private const string Key = "-----BEGIN PRIVATE KEY-----\nMIIEkey\n-----END PRIVATE KEY-----";
    private const string StaticKey =
        "-----BEGIN OpenVPN Static key V1-----\n0123abcd\n-----END OpenVPN Static key V1-----";

    private static ManualProfile Minimal => new("vpn.example.net", 1194, Tcp: false, NeedsCredentials: true, Ca);

    [Fact]
    public void Password_only_profile_has_the_basics()
    {
        var text = ProfileBuilder.Build(Minimal);

        Assert.StartsWith("client\ndev tun\nproto udp\nremote vpn.example.net 1194\n", text);
        Assert.Contains("auth-user-pass\n", text);
        Assert.Contains("remote-cert-tls server\n", text);
        Assert.Contains("<ca>\n-----BEGIN CERTIFICATE-----\nMIIBca\n-----END CERTIFICATE-----\n</ca>\n", text);
        Assert.DoesNotContain("<cert>", text);
        Assert.DoesNotContain("tls-auth", text);
    }

    [Fact]
    public void Everything_a_built_profile_contains_is_accepted_by_the_service()
    {
        var full = Minimal with
        {
            Tcp = true, Port = 443,
            Certificate = Cert, PrivateKey = Key,
            TlsKeyMode = TlsKeyMode.TlsAuth, TlsKey = StaticKey,
            Cipher = "AES-256-CBC",
        };

        var sanitized = ProfileSanitizer.Sanitize(ProfileBuilder.Build(full));

        Assert.Empty(sanitized.Removed);
        Assert.Equal("vpn.example.net:443", sanitized.Server);
        Assert.True(sanitized.NeedsCredentials);
        Assert.Contains("proto tcp\n", sanitized.Text);
        Assert.Contains("cipher AES-256-CBC\ndata-ciphers-fallback AES-256-CBC\n", sanitized.Text);
        Assert.Contains("key-direction 1\n<tls-auth>\n", sanitized.Text);
        Assert.Contains("<cert>\n", sanitized.Text);
        Assert.Contains("<key>\n", sanitized.Text);
    }

    [Fact]
    public void Tls_crypt_key_gets_no_direction()
    {
        var text = ProfileBuilder.Build(Minimal with { TlsKeyMode = TlsKeyMode.TlsCrypt, TlsKey = StaticKey });

        Assert.Contains("<tls-crypt>\n", text);
        Assert.DoesNotContain("key-direction", text);
    }

    [Fact]
    public void Certificate_only_profile_does_not_ask_for_a_password()
    {
        var text = ProfileBuilder.Build(Minimal with { NeedsCredentials = false, Certificate = Cert, PrivateKey = Key });

        Assert.DoesNotContain("auth-user-pass", text);
    }

    [Fact]
    public void Pasted_text_with_windows_line_endings_and_blank_lines_is_tidied()
    {
        var text = ProfileBuilder.Build(Minimal with { Ca = "\r\n  -----BEGIN CERTIFICATE-----\r\n\r\nMIIBca\r\n-----END CERTIFICATE-----\r\n" });

        Assert.Contains("<ca>\n-----BEGIN CERTIFICATE-----\nMIIBca\n-----END CERTIFICATE-----\n</ca>\n", text);
        Assert.DoesNotContain('\r', text);
    }

    [Fact]
    public void Extra_lines_are_included_and_dangerous_ones_die_in_the_service()
    {
        var text = ProfileBuilder.Build(Minimal with { ExtraLines = "reneg-sec 0\nup C:\\evil.bat" });

        var sanitized = ProfileSanitizer.Sanitize(text);

        Assert.Contains("reneg-sec 0\n", sanitized.Text);
        Assert.DoesNotContain("evil", sanitized.Text);
        Assert.Single(sanitized.Removed);
    }

    public static TheoryData<ManualProfile> Invalid => new()
    {
        Minimal with { Host = "" },
        Minimal with { Host = "vpn example.net" },
        Minimal with { Host = "vpn.example.net\nup evil" },
        Minimal with { Port = 0 },
        Minimal with { Port = 70000 },
        Minimal with { Ca = "" },
        Minimal with { Ca = "just some text" },
        Minimal with { Ca = Ca + "\n</ca>\nup evil.bat" },             // tries to close the block early
        Minimal with { Certificate = Cert },                            // certificate without its key
        Minimal with { PrivateKey = Key },
        Minimal with { NeedsCredentials = false },                      // no way to authenticate at all
        Minimal with { TlsKeyMode = TlsKeyMode.TlsAuth },               // mode chosen, key missing
        Minimal with { TlsKeyMode = TlsKeyMode.TlsCrypt, TlsKey = Ca }, // wrong kind of key
        Minimal with { Cipher = "AES-256-CBC\nup evil" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Unusable_input_is_refused_with_a_reason(ManualProfile profile)
    {
        var error = Assert.Throws<ProfileInputException>(() => ProfileBuilder.Build(profile));

        Assert.NotEmpty(error.Message);
    }
}
