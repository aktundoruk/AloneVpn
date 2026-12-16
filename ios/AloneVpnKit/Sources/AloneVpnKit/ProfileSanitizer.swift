import Foundation

/// A profile reduced to the directives AloneVpn is willing to use.
public struct SanitizedProfile: Equatable, Sendable {
    /// The profile text that is kept.
    public let text: String
    /// Human-readable notes about what was left out, for showing to the user.
    public let removed: [String]
    /// The first "remote" as host:port.
    public let server: String?
    public let needsCredentials: Bool
}

/// The counterpart of the desktop service's `ProfileSanitizer`, with the same
/// allowlist. On iOS there is no privileged process to protect, but the rule
/// is the same: a profile describes how to reach and authenticate the server,
/// nothing more. AloneVpn decides routing and DNS; scripts, plugins and files
/// are never used. Keep the lists in step with the C# version.
public enum ProfileSanitizer {
    /// Directives that only describe how to reach and authenticate the server.
    static let allowed: Set<String> = [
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
    ]

    /// Routing and DNS: not dangerous, but not the profile's decision, so dropped silently.
    static let routingHandledByUs: Set<String> = [
        "route", "route-ipv6", "route-gateway", "route-metric", "route-delay", "route-nopull", "route-noexec",
        "redirect-gateway", "redirect-private", "dhcp-option", "dns", "block-outside-dns", "register-dns",
        "pull-filter", "topology", "ifconfig", "ifconfig-ipv6", "block-ipv6", "allow-pull-fqdn",
    ]

    /// Inline blocks that carry key material, which is exactly what a profile is for.
    static let inlineBlocks: Set<String> = [
        "ca", "cert", "key", "tls-auth", "tls-crypt", "tls-crypt-v2", "extra-certs", "pkcs12", "secret",
        "peer-fingerprint",
    ]

    static let safeEnvironmentNames: Set<String> = ["FORWARD_COMPATIBLE", "PUSH_PEER_INFO"]

    public static func sanitize(_ profile: String) -> SanitizedProfile {
        var state = State()
        let lines = profile
            .replacingOccurrences(of: "\r\n", with: "\n")
            .replacingOccurrences(of: "\r", with: "\n")
            .components(separatedBy: "\n")

        var i = 0
        while i < lines.count {
            let line = trim(lines[i])
            if line.isEmpty || line.hasPrefix("#") || line.hasPrefix(";") {
                i += 1
                continue
            }
            if line.hasPrefix("<") {
                i = copyBlock(lines, start: i, state: &state) + 1
                continue
            }
            var needsCredentials = state.needsCredentials
            if let kept = sanitizeDirective(line, state: &state, needsCredentials: &needsCredentials) {
                state.output += kept + "\n"
            }
            state.needsCredentials = needsCredentials
            i += 1
        }

        return SanitizedProfile(
            text: state.output, removed: state.removed, server: state.server,
            needsCredentials: state.needsCredentials)
    }

    private struct State {
        var output = ""
        var removed: [String] = []
        var server: String?
        var needsCredentials = false
    }

    /// Returns the line to keep, or nil when the directive is dropped.
    private static func sanitizeDirective(
        _ line: String, state: inout State, needsCredentials: inout Bool
    ) -> String? {
        let words = line.split(whereSeparator: { $0 == " " || $0 == "\t" }).map(String.init)
        let name = String(words[0].drop(while: { $0 == "-" })) // "--verb 3" is accepted in files as well

        switch name {
        case "auth-user-pass":
            // With an argument it names a file to read; AloneVpn supplies credentials itself.
            needsCredentials = true
            return "auth-user-pass"

        case "setenv":
            // "setenv opt X ..." means "apply option X if this client knows it": judge X itself.
            if words.count >= 3 && words[1] == "opt" {
                let inner = sanitizeDirective(
                    words[2...].joined(separator: " "), state: &state, needsCredentials: &needsCredentials)
                return inner.map { "setenv opt \($0)" }
            }
            if words.count >= 2 && (safeEnvironmentNames.contains(words[1]) || words[1].hasPrefix("UV_")) {
                return line
            }
            state.removed.append("\(line)  (ortam değişkeni ayarlamaya izin verilmiyor)")
            return nil

        case "remote":
            if state.server == nil && words.count >= 2 {
                state.server = words.count >= 3 ? "\(words[1]):\(words[2])" : words[1]
            }
            return line

        default:
            break
        }

        if allowed.contains(name) { return line }
        if routingHandledByUs.contains(name) { return nil }

        if inlineBlocks.contains(name) {
            // Outside a block these name a file to read.
            state.removed.append("\(name) ...  (dosya yolu; anahtar ve sertifikalar profilin içine gömülü olmalı)")
            return nil
        }

        state.removed.append("\(shorten(line))  (izin verilen ayarlar arasında değil)")
        return nil
    }

    /// Handles "<name> ... </name>" starting at `start`; returns the index of its last line.
    private static func copyBlock(_ lines: [String], start: Int, state: inout State) -> Int {
        let opening = trim(lines[start])
        let name = opening.trimmingCharacters(in: CharacterSet(charactersIn: "<>"))
        let closing = "</\(name)>"
        var end = start + 1
        while end < lines.count && trim(lines[end]) != closing {
            end += 1
        }

        if !opening.hasSuffix(">") || end >= lines.count {
            state.removed.append("\(shorten(opening))  (kapanmayan blok)")
            return lines.count
        }

        if inlineBlocks.contains(name) {
            state.output += opening + "\n"
            for i in (start + 1)..<end {
                state.output += trim(lines[i]) + "\n"
            }
            state.output += closing + "\n"
        } else if name == "connection" {
            // A connection block holds ordinary directives for one server; judge each of them.
            var block = ""
            var ignoredCredentials = false
            for i in (start + 1)..<end {
                let inner = trim(lines[i])
                if inner.isEmpty || inner.hasPrefix("#") || inner.hasPrefix(";") || inner.hasPrefix("<") {
                    continue
                }
                if let kept = sanitizeDirective(inner, state: &state, needsCredentials: &ignoredCredentials) {
                    block += kept + "\n"
                }
            }
            if !block.isEmpty {
                state.output += opening + "\n" + block + closing + "\n"
            }
        } else {
            state.removed.append("<\(name)> bloğu  (izin verilen bloklar arasında değil)")
        }

        return end
    }

    private static func trim(_ s: String) -> String {
        s.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private static func shorten(_ line: String) -> String {
        line.count <= 60 ? line : String(line.prefix(57)) + "..."
    }
}
