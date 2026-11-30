using System.Text;

namespace AloneVpn.Ipc;

public enum TlsKeyMode
{
    None,

    /// <summary>The shared key only signs the handshake ("tls-auth").</summary>
    TlsAuth,

    /// <summary>The shared key also encrypts the handshake ("tls-crypt").</summary>
    TlsCrypt,
}

/// <summary>What a user types in to describe an OpenVPN server by hand.</summary>
/// <param name="Ca">The server's CA certificate, as PEM text.</param>
/// <param name="Certificate">Client certificate (PEM); given together with <paramref name="PrivateKey"/> or not at all.</param>
/// <param name="Cipher">Data cipher for servers that do not negotiate one, e.g. "AES-256-CBC".</param>
/// <param name="ExtraLines">Additional directives, one per line. The service still filters them.</param>
public sealed record ManualProfile(
    string Host,
    int Port,
    bool Tcp,
    bool NeedsCredentials,
    string Ca,
    string? Certificate = null,
    string? PrivateKey = null,
    TlsKeyMode TlsKeyMode = TlsKeyMode.None,
    string? TlsKey = null,
    string? Cipher = null,
    string? ExtraLines = null);

/// <summary>The entered values cannot make a working profile; the message says which one and why.</summary>
public sealed class ProfileInputException(string message) : Exception(message);

/// <summary>Writes the text of an .ovpn client profile from values entered by hand.</summary>
public static class ProfileBuilder
{
    public static string Build(ManualProfile profile)
    {
        var host = profile.Host.Trim();
        if (host.Length is 0 or > 253 || !host.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or ':'))
            throw new ProfileInputException("Sunucu adresi bir alan adı ya da IP adresi olmalı (ör. vpn.ornek.com).");
        if (profile.Port is < 1 or > 65535)
            throw new ProfileInputException("Port 1 ile 65535 arasında olmalı.");

        var ca = Pem(profile.Ca, "CA sertifikası", "-----BEGIN CERTIFICATE-----", required: true)!;
        var certificate = Pem(profile.Certificate, "İstemci sertifikası", "-----BEGIN CERTIFICATE-----", required: false);
        var key = Pem(profile.PrivateKey, "İstemci anahtarı", "PRIVATE KEY-----", required: false);
        if (certificate is null != key is null)
            throw new ProfileInputException("İstemci sertifikası ve istemci anahtarı birlikte verilmeli.");
        if (certificate is null && !profile.NeedsCredentials)
            throw new ProfileInputException(
                "Sunucuya kimlik kanıtlamak için kullanıcı adı/parola ya da istemci sertifikası gerekli.");

        var tlsKey = profile.TlsKeyMode == TlsKeyMode.None
            ? null
            : Pem(profile.TlsKey, "TLS anahtarı", "-----BEGIN OpenVPN Static key V1-----", required: true);

        var cipher = profile.Cipher?.Trim() ?? "";
        if (cipher.Length > 0 && !cipher.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new ProfileInputException("Şifreleme adı yalnızca harf, rakam ve tire içerebilir (ör. AES-256-CBC).");

        var text = new StringBuilder();
        text.Append("client\n");
        text.Append("dev tun\n");
        text.Append("proto ").Append(profile.Tcp ? "tcp" : "udp").Append('\n');
        text.Append("remote ").Append(host).Append(' ').Append(profile.Port).Append('\n');
        text.Append("resolv-retry infinite\n");
        text.Append("nobind\n");
        text.Append("persist-key\n");
        text.Append("persist-tun\n");
        text.Append("remote-cert-tls server\n"); // refuse a server that presents a client certificate
        if (profile.NeedsCredentials)
            text.Append("auth-user-pass\n");
        if (cipher.Length > 0)
        {
            text.Append("cipher ").Append(cipher).Append('\n');
            text.Append("data-ciphers-fallback ").Append(cipher).Append('\n');
        }

        text.Append("verb 3\n");

        foreach (var line in (profile.ExtraLines ?? "").Replace("\r\n", "\n").Split('\n'))
            if (line.Trim().Length > 0)
                text.Append(line.Trim()).Append('\n');

        Block(text, "ca", ca);
        if (certificate is not null)
        {
            Block(text, "cert", certificate);
            Block(text, "key", key!);
        }

        if (tlsKey is not null)
        {
            if (profile.TlsKeyMode == TlsKeyMode.TlsAuth)
                text.Append("key-direction 1\n"); // the client side of a tls-auth key
            Block(text, profile.TlsKeyMode == TlsKeyMode.TlsAuth ? "tls-auth" : "tls-crypt", tlsKey);
        }

        return text.ToString();
    }

    /// <summary>Checks and tidies pasted PEM text; null when empty and not required.</summary>
    private static string? Pem(string? value, string label, string marker, bool required)
    {
        var text = (value ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (text.Length == 0)
            return required ? throw new ProfileInputException($"{label} gerekli.") : null;
        if (!text.Contains(marker, StringComparison.Ordinal))
            throw new ProfileInputException($"{label} beklenen biçimde değil (\"{marker}\" satırı yok).");

        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        // A line starting with '<' would close the surrounding block of the profile.
        if (lines.Any(l => l.StartsWith('<')))
            throw new ProfileInputException($"{label} geçersiz bir satır içeriyor.");
        return string.Join('\n', lines);
    }

    private static void Block(StringBuilder text, string name, string content) =>
        text.Append('<').Append(name).Append(">\n").Append(content).Append("\n</").Append(name).Append(">\n");
}
