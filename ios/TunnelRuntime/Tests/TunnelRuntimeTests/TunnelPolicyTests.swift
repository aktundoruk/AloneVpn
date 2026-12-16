import Testing
@testable import TunnelRuntime

struct TunnelPolicyTests {
    /// Shaped like a profile from the server kit (`sunucu/`): username and
    /// password plus a per-user tls-crypt-v2 key. The key and certificate
    /// below are syntactically plausible placeholders, not real material.
    static let profile = """
        client
        dev tun
        proto tcp
        remote vpn.example.net 443
        remote-cert-tls server
        auth-user-pass
        data-ciphers AES-256-GCM
        redirect-gateway def1
        <ca>
        \(TestMaterial.ca)
        </ca>
        <tls-crypt-v2>
        \(TestMaterial.tlsCryptV2)
        </tls-crypt-v2>
        """

    @Test func profileCarriesOurRoutingAndDNS() throws {
        let sanitized = ProfileSanitizer.sanitize(Self.profile)
        let profile = try TunnelPolicy.makeProfile(
            name: "vpn.example.net", ovpn: sanitized.text, username: "kullanici", password: "parola")

        let openVPN = try #require(profile.modules.compactMap { $0 as? OpenVPNModule }.first)
        let configuration = try #require(openVPN.configuration)
        #expect(Set(configuration.noPullMask ?? []) == [.routes, .dns, .proxy])
        #expect(Set(configuration.routingPolicies ?? []) == [.IPv4, .IPv6])
        #expect(configuration.authUserPass == true)
        #expect(configuration.tlsWrap != nil)
        #expect(openVPN.credentials?.username == "kullanici")

        let dns = try #require(profile.modules.compactMap { $0 as? DNSModule }.first)
        #expect(dns.servers.map(\.rawValue) == TunnelPolicy.dnsServers)
        #expect(profile.activeModulesIds == Set(profile.modules.map(\.id)))
    }

    @Test func somethingElseIsRefused() {
        #expect(throws: (any Error).self) {
            try TunnelPolicy.makeProfile(name: "x", ovpn: "hello\n", username: "a", password: "b")
        }
    }
}
