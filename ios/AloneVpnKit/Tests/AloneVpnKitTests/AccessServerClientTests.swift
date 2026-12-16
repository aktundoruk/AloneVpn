import Foundation
import Testing
@testable import AloneVpnKit

/// The same cases as the desktop `AccessServerClientTests`.
struct AccessServerClientTests {
    static func error(_ message: String) -> String {
        "<?xml version=\"1.0\"?><Error><Type>Authorization Required</Type><Synopsis>x</Synopsis><Message>\(message)</Message></Error>"
    }

    @Test(arguments: [
        ("vpn.example.net", "https://vpn.example.net/rest/GetUserlogin"),
        ("  vpn.example.net  ", "https://vpn.example.net/rest/GetUserlogin"),
        ("vpn.example.net:943", "https://vpn.example.net:943/rest/GetUserlogin"),
        ("203.0.113.5", "https://203.0.113.5/rest/GetUserlogin"),
        ("https://vpn.example.net/?src=connect", "https://vpn.example.net/rest/GetUserlogin"),
        ("HTTPS://vpn.example.net", "https://vpn.example.net/rest/GetUserlogin"),
    ])
    func typedServerBecomesTheProfileAddress(typed: String, expected: String) {
        #expect(AccessServerClient.profileAddress(typed)?.absoluteString == expected)
    }

    @Test(arguments: ["", "vpn example.net", "http://vpn.example.net", "HTTP://vpn.example.net",
                      "https://user:pw@vpn.example.net"])
    func unusableServerAddressesAreRefused(typed: String) {
        #expect(AccessServerClient.profileAddress(typed) == nil)
    }

    @Test func credentialsAreSentAsBasicAuth() throws {
        let request = AccessServerClient.request(
            URL(string: "https://vpn.example.net/rest/GetUserlogin")!, "kullanici", "pärola")

        let header = try #require(request.value(forHTTPHeaderField: "Authorization"))
        #expect(header.hasPrefix("Basic "))
        let decoded = try #require(Data(base64Encoded: String(header.dropFirst("Basic ".count))))
        #expect(String(decoding: decoded, as: UTF8.self) == "kullanici:pärola")
    }

    @Test func profileIsReturned() {
        let body = "client\nremote vpn.example.net 1194 udp\nauth-user-pass\n"
        #expect(AccessServerClient.interpret(status: 200, body: body) == .success(profile: body))
    }

    @Test func rejectedCredentialsAreReportedAsSuch() {
        guard case .failed(let message) = AccessServerClient.interpret(
            status: 401, body: Self.error("Authentication failed")) else {
            Issue.record("expected a failure"); return
        }
        #expect(message.contains("kabul etmedi"))
    }

    @Test func twoFactorChallengeIsExplained() {
        guard case .failed(let message) = AccessServerClient.interpret(
            status: 401, body: Self.error("CRV1:R,E:abc:ZG9ydWs=:Enter Authenticator Code")) else {
            Issue.record("expected a failure"); return
        }
        #expect(message.contains("iki adımlı"))
    }

    @Test func serverWithoutTheInterfaceIsExplained() {
        guard case .failed(let message) = AccessServerClient.interpret(
            status: 404, body: "<html>not found</html>") else {
            Issue.record("expected a failure"); return
        }
        #expect(message.contains("bulunamadı"))
    }

    @Test func aWebPageInsteadOfAProfileIsNotAccepted() {
        guard case .failed = AccessServerClient.interpret(status: 200, body: "<html><body>Login</body></html>") else {
            Issue.record("expected a failure"); return
        }
    }

    @Test func otherErrorsCarryTheServersMessage() {
        #expect(AccessServerClient.interpret(status: 500, body: Self.error("Disk full"))
            == .failed(message: "Sunucu profili vermedi (500: Disk full)."))
    }

    @Test func fingerprintIsColonSeparatedSha256() {
        #expect(AccessServerClient.fingerprint(Data("abc".utf8))
            == "BA:78:16:BF:8F:01:CF:EA:41:41:40:DE:5D:AE:22:23:B0:03:61:A3:96:17:7A:9C:B4:10:FF:61:F2:00:15:AD")
    }
}
