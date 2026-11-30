using System.Text;

namespace AloneVpn.Service;

/// <param name="Text">The profile reduced to directives the service is willing to run.</param>
/// <param name="Removed">Human-readable notes about what was left out, for showing to the user.</param>
/// <param name="Server">First "remote" as host:port.</param>
internal sealed record SanitizedProfile(
    string Text, IReadOnlyList<string> Removed, string? Server, bool NeedsCredentials);

/// <summary>
/// The service runs OpenVPN with full privileges on a profile that an
/// unprivileged user handed it. An OpenVPN profile can name scripts and
/// plugins to run, files to write and files to read, so a profile is only
/// ever used after passing through this allowlist. Anything not known to be
/// harmless is dropped, including directives added to OpenVPN in the future.
/// </summary>
internal static class ProfileSanitizer
{
    /// <summary>Directives that only describe how to reach and authenticate the server.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        "client", "pull", "tls-client", "nobind", "float",
        "dev", "dev-type", "proto", "port", "rport", "remote", "remote-random", "remote-random-hostname",
        "resolv-retry", "server-poll-timeout", "connect-timeout", "connect-retry", "connect-retry-max",
        "persist-key", "persist-tun", "explicit-exit-notify",
        "remote-cert-tls", "ns-cert-type", "verify-x509-name", "remote-cert-eku", "remote-cert-ku",
        "cipher", "data-ciphers", "data-ciphers-fallback", "ncp-ciphers", "auth", "key-direction",
        "tls-version-min", "tls-version-max", "tls-cipher", "tls-ciphersuites", "tls-groups", "tls-cert-profile",
        "reneg-sec", "reneg-bytes", "reneg-pkts", "hand-window", "tran-window", "tls-timeout",
        "comp-lzo", "compress", "allow-compression",
        "keepalive", "ping", "ping-restart", "ping-exit", "ping-timer-rem", "inactive",
        "tun-mtu", "tun-mtu-extra", "mssfix", "fragment", "link-mtu", "mtu-disc",
        "sndbuf", "rcvbuf", "verb", "mute", "mute-replay-warnings",
        "auth-nocache", "push-peer-info", "peer-fingerprint",
    };

    /// <summary>
    /// Directives about routing and DNS. They are not dangerous, but AloneVpn
    /// decides what goes through the tunnel, so they are left out silently.
    /// </summary>
    private static readonly HashSet<string> RoutingHandledByUs = new(StringComparer.Ordinal)
    {
        "route", "route-ipv6", "route-gateway", "route-metric", "route-delay", "route-nopull", "route-noexec",
        "redirect-gateway", "redirect-private", "dhcp-option", "dns", "block-outside-dns", "register-dns",
        "pull-filter", "topology", "ifconfig", "ifconfig-ipv6", "block-ipv6", "allow-pull-fqdn",
    };

    /// <summary>Inline blocks that carry key material, which is exactly what a profile is for.</summary>
    private static readonly HashSet<string> InlineBlocks = new(StringComparer.Ordinal)
    {
        "ca", "cert", "key", "tls-auth", "tls-crypt", "tls-crypt-v2", "extra-certs", "pkcs12", "secret",
        "peer-fingerprint",
    };

    private static readonly HashSet<string> SafeEnvironmentNames = new(StringComparer.Ordinal)
    {
        "FORWARD_COMPATIBLE", "PUSH_PEER_INFO",
    };

    public static SanitizedProfile Sanitize(string profile)
    {
        var output = new StringBuilder();
        var removed = new List<string>();
        string? server = null;
        var needsCredentials = false;

        var lines = profile.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
                continue;

            if (line[0] == '<')
            {
                i = CopyBlock(lines, i, output, removed, ref server);
                continue;
            }

            var kept = SanitizeDirective(line, removed, ref server, ref needsCredentials);
            if (kept is not null)
                output.Append(kept).Append('\n');
        }

        return new SanitizedProfile(output.ToString(), removed, server, needsCredentials);
    }

    /// <summary>Returns the line to keep, or null when the directive is dropped.</summary>
    private static string? SanitizeDirective(
        string line, List<string> removed, ref string? server, ref bool needsCredentials)
    {
        var words = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var name = words[0].TrimStart('-'); // "--verb 3" is accepted in files as well

        switch (name)
        {
            case "auth-user-pass":
                // With an argument it names a file to read; the service supplies credentials itself.
                needsCredentials = true;
                return "auth-user-pass";

            case "setenv":
                // "setenv opt X ..." means "apply option X if this client knows it": judge X itself.
                if (words.Length >= 3 && words[1] == "opt")
                {
                    var inner = SanitizeDirective(
                        string.Join(' ', words[2..]), removed, ref server, ref needsCredentials);
                    return inner is null ? null : $"setenv opt {inner}";
                }

                if (words.Length >= 2 && (SafeEnvironmentNames.Contains(words[1]) || words[1].StartsWith("UV_")))
                    return line;
                removed.Add($"{line}  (ortam değişkeni ayarlamaya izin verilmiyor)");
                return null;

            case "remote":
                if (server is null && words.Length >= 2)
                    server = words.Length >= 3 ? $"{words[1]}:{words[2]}" : words[1];
                return line;
        }

        if (Allowed.Contains(name))
            return line;
        if (RoutingHandledByUs.Contains(name))
            return null;

        if (InlineBlocks.Contains(name))
        {
            // Outside a block these name a file for the service to read.
            removed.Add($"{name} ...  (dosya yolu; anahtar ve sertifikalar profilin içine gömülü olmalı)");
            return null;
        }

        removed.Add($"{Shorten(line)}  (izin verilen ayarlar arasında değil)");
        return null;
    }

    /// <summary>Handles "&lt;name&gt; ... &lt;/name&gt;" starting at <paramref name="start"/>; returns the index of its last line.</summary>
    private static int CopyBlock(
        string[] lines, int start, StringBuilder output, List<string> removed, ref string? server)
    {
        var opening = lines[start].Trim();
        var name = opening.Trim('<', '>');
        var closing = $"</{name}>";
        var end = start + 1;
        while (end < lines.Length && lines[end].Trim() != closing)
            end++;

        if (!opening.EndsWith('>') || end >= lines.Length)
        {
            removed.Add($"{Shorten(opening)}  (kapanmayan blok)");
            return lines.Length;
        }

        if (InlineBlocks.Contains(name))
        {
            output.Append(opening).Append('\n');
            for (var i = start + 1; i < end; i++)
                output.Append(lines[i].Trim()).Append('\n');
            output.Append(closing).Append('\n');
        }
        else if (name == "connection")
        {
            // A connection block holds ordinary directives for one server; judge each of them.
            var block = new StringBuilder();
            var ignoredCredentials = false;
            for (var i = start + 1; i < end; i++)
            {
                var inner = lines[i].Trim();
                if (inner.Length == 0 || inner[0] is '#' or ';' or '<')
                    continue;
                var kept = SanitizeDirective(inner, removed, ref server, ref ignoredCredentials);
                if (kept is not null)
                    block.Append(kept).Append('\n');
            }

            if (block.Length > 0)
                output.Append(opening).Append('\n').Append(block).Append(closing).Append('\n');
        }
        else
        {
            removed.Add($"<{name}> bloğu  (izin verilen bloklar arasında değil)");
        }

        return end;
    }

    private static string Shorten(string line) => line.Length <= 60 ? line : line[..57] + "...";
}
