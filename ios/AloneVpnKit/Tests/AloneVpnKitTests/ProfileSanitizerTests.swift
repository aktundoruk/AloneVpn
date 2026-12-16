import Testing
@testable import AloneVpnKit

/// The same cases as the desktop `ProfileSanitizerTests`.
struct ProfileSanitizerTests {
    static let typicalProfile = """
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
        """

    @Test func ordinaryClientProfileSurvivesIntact() {
        let result = ProfileSanitizer.sanitize(Self.typicalProfile)

        #expect(result.removed.isEmpty)
        #expect(result.server == "vpn.example.net:1194")
        #expect(result.needsCredentials)
        #expect(result.text.contains("cipher AES-256-CBC\n"))
        #expect(result.text.contains("setenv opt tls-version-min 1.0 or-highest\n"))
        #expect(result.text.contains("<ca>\n-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----\n</ca>\n"))
        #expect(result.text.contains("<tls-auth>\n0123abcd\n</tls-auth>\n"))
        #expect(!result.text.contains("exported by"))
    }

    @Test func tlsCryptV2KeyIsKept() {
        let result = ProfileSanitizer.sanitize(
            "client\nremote a.example 443 tcp\n<tls-crypt-v2>\n-----BEGIN OpenVPN tls-crypt-v2 client key-----\nAAAA\n-----END OpenVPN tls-crypt-v2 client key-----\n</tls-crypt-v2>\n")

        #expect(result.removed.isEmpty)
        #expect(result.text.contains("<tls-crypt-v2>\n-----BEGIN OpenVPN tls-crypt-v2 client key-----\nAAAA\n"))
    }

    @Test(arguments: [
        "up C:\\evil.bat", "--up C:\\evil.bat", "down /tmp/x.sh", "route-up x.cmd", "tls-verify x.cmd",
        "plugin evil.dll", "pkcs11-providers evil.dll", "script-security 3", "log /tmp/x", "log-append x",
        "management 0.0.0.0 7505", "setenv PATH /tmp",
    ])
    func anythingThatCouldRunOrWriteIsRemoved(directive: String) {
        let result = ProfileSanitizer.sanitize("client\nremote a.example 1194\n\(directive)\n")

        #expect(result.removed.count == 1)
        #expect(result.text == "client\nremote a.example 1194\n")
    }

    @Test(arguments: ["ca ca.crt", "cert client.crt", "key client.key", "tls-auth ta.key 1"])
    func keyMaterialMustBeInlineNotAFileToRead(directive: String) {
        let result = ProfileSanitizer.sanitize("client\nremote a.example 1194\n\(directive)\n")

        #expect(result.removed.count == 1)
        #expect(!result.text.contains(directive))
    }

    @Test func credentialsFileArgumentIsDroppedButTheNeedIsKept() {
        let result = ProfileSanitizer.sanitize("remote a.example 1194\nauth-user-pass /etc/secrets.txt\n")

        #expect(result.needsCredentials)
        #expect(result.text.contains("auth-user-pass\n"))
        #expect(!result.text.contains("secrets"))
    }

    @Test func routingDirectivesVanishWithoutAWarning() {
        let result = ProfileSanitizer.sanitize(
            "remote a.example 1194\nredirect-gateway def1\nroute 10.0.0.0 255.0.0.0\ndhcp-option DNS 10.0.0.1\nblock-outside-dns\n")

        #expect(result.removed.isEmpty)
        #expect(result.text == "remote a.example 1194\n")
    }

    @Test func unknownAndUnterminatedBlocksAreRemoved() {
        let unknown = ProfileSanitizer.sanitize("remote a.example 1194\n<script>\nevil\n</script>\nverb 3\n")
        let open = ProfileSanitizer.sanitize("remote a.example 1194\n<ca>\nMIIB\nverb 3\n")

        #expect(unknown.text == "remote a.example 1194\nverb 3\n")
        #expect(unknown.removed.count == 1)
        #expect(open.text == "remote a.example 1194\n")
        #expect(open.removed.count == 1)
    }

    @Test func connectionBlocksAreCheckedLineByLine() {
        let result = ProfileSanitizer.sanitize(
            "client\n<connection>\nremote a.example 443 tcp\nup evil.bat\n</connection>\n")

        #expect(result.text == "client\n<connection>\nremote a.example 443 tcp\n</connection>\n")
        #expect(result.server == "a.example:443")
        #expect(result.removed.count == 1)
    }

    @Test func windowsLineEndingsAreAccepted() {
        let result = ProfileSanitizer.sanitize("client\r\nremote a.example 1194\r\nverb 3\r\n")

        #expect(result.text == "client\nremote a.example 1194\nverb 3\n")
    }
}
