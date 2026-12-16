import CryptoKit
import Foundation

/// The outcome of asking a server for a profile.
public enum ServerProfileResult: Equatable, Sendable {
    /// The server returned a profile.
    case success(profile: String)
    /// The server's identity could not be verified (typically a self-signed
    /// certificate). Nothing was sent to it. The caller may show the
    /// fingerprint to the user and, if they accept it, ask again with it.
    case untrustedCertificate(fingerprint: String)
    /// It did not work; the message is meant for the user.
    case failed(message: String)
}

/// Downloads a user's profile from an OpenVPN Access Server (or the profile
/// service in `sunucu/`): an HTTPS request to `/rest/GetUserlogin`,
/// authenticated with the VPN username and password. The counterpart of the
/// desktop `AccessServerClient`.
public enum AccessServerClient {
    static let timeout: TimeInterval = 20

    /// - Parameters:
    ///   - server: "vpn.example.com", "vpn.example.com:943" or a full https:// address.
    ///   - trustedFingerprint: a certificate fingerprint the user has accepted for
    ///     this server, from an earlier `.untrustedCertificate`.
    public static func fetchProfile(
        server: String, username: String, password: String, trustedFingerprint: String? = nil
    ) async -> ServerProfileResult {
        guard let address = profileAddress(server) else {
            return .failed(message: "Sunucu adresi geçersiz. Örnek: vpn.ornek.com ya da 203.0.113.5")
        }

        let guardian = TrustGuardian(trustedFingerprint: trustedFingerprint)
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = timeout
        configuration.urlCache = nil
        let session = URLSession(configuration: configuration, delegate: guardian, delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }

        do {
            let (data, response) = try await session.data(for: request(address, username, password))
            let status = (response as? HTTPURLResponse)?.statusCode ?? 0
            return interpret(status: status, body: String(decoding: data, as: UTF8.self))
        } catch {
            if let presented = guardian.refusedFingerprint {
                // The TLS handshake was refused before any request (and so before the password) was sent.
                return .untrustedCertificate(fingerprint: presented)
            }
            if (error as? URLError)?.code == .timedOut {
                return .failed(message: "Sunucu zamanında yanıt vermedi.")
            }
            return .failed(message: "Sunucuya ulaşılamadı: \(error.localizedDescription)")
        }
    }

    static func request(_ address: URL, _ username: String, _ password: String) -> URLRequest {
        var request = URLRequest(url: address)
        request.httpMethod = "GET"
        let credentials = Data("\(username):\(password)".utf8).base64EncodedString()
        request.setValue("Basic \(credentials)", forHTTPHeaderField: "Authorization")
        return request
    }

    /// Turns the server's answer into a result for the user.
    static func interpret(status: Int, body: String) -> ServerProfileResult {
        if status == 200 {
            return body.contains("remote ")
                ? .success(profile: body)
                : .failed(message: "Sunucu bir profil yerine başka bir şey gönderdi.")
        }

        let message = errorMessage(body)
        switch status {
        case 401 where message.contains("CRV1"):
            return .failed(message:
                "Bu hesap iki adımlı doğrulama istiyor; profil bu yolla alınamıyor. Profil dosyasını içe aktarın.")
        case 401, 403:
            return .failed(message: "Sunucu kullanıcı adını ya da parolayı kabul etmedi.")
        case 404:
            return .failed(message:
                "Bu adreste profil veren bir OpenVPN Access Server bulunamadı. Profil dosyasını içe aktarın.")
        default:
            return .failed(message: "Sunucu profili vermedi (\(status)\(message.isEmpty ? "" : ": " + message)).")
        }
    }

    /// The address of the profile download for what the user typed; nil if it is not a server address.
    public static func profileAddress(_ server: String) -> URL? {
        var text = server.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty || text.contains(where: { $0.isWhitespace }) { return nil }
        let lower = text.lowercased()
        if lower.hasPrefix("http://") { return nil } // the password would travel unencrypted
        if !lower.hasPrefix("https://") { text = "https://" + text }

        guard let parts = URLComponents(string: text),
              let host = parts.host, !host.isEmpty,
              parts.user == nil, parts.password == nil
        else { return nil }

        var address = URLComponents()
        address.scheme = "https"
        address.host = host
        address.port = parts.port
        address.path = "/rest/GetUserlogin"
        return address.url
    }

    /// SHA-256 of a certificate, written as colon-separated upper-case hex.
    public static func fingerprint(_ certificate: Data) -> String {
        SHA256.hash(data: certificate).map { String(format: "%02X", $0) }.joined(separator: ":")
    }

    /// Access Server reports errors as a small XML document; this extracts its message.
    static func errorMessage(_ body: String) -> String {
        let reader = ErrorReader()
        let parser = XMLParser(data: Data(body.utf8))
        parser.delegate = reader
        guard parser.parse() else { return "" }
        return (reader.fields["Message"] ?? reader.fields["Synopsis"] ?? "")
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }
}

/// Collects the text of the root element's children (`<Error><Message>…`).
private final class ErrorReader: NSObject, XMLParserDelegate {
    var fields: [String: String] = [:]
    private var depth = 0
    private var current: String?

    func parser(_ parser: XMLParser, didStartElement name: String, namespaceURI: String?,
                qualifiedName: String?, attributes: [String: String] = [:]) {
        depth += 1
        current = depth == 2 ? name : nil
    }

    func parser(_ parser: XMLParser, foundCharacters string: String) {
        if let current { fields[current, default: ""] += string }
    }

    func parser(_ parser: XMLParser, didEndElement name: String, namespaceURI: String?, qualifiedName: String?) {
        depth -= 1
        current = nil
    }
}

/// Accepts the server when the system trusts its certificate, or when its
/// fingerprint is the one the user accepted. Never follows a redirect: the
/// password must not travel to some other host.
final class TrustGuardian: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
    private let trustedFingerprint: String?
    private let lock = NSLock()
    private var refused: String?

    init(trustedFingerprint: String?) {
        self.trustedFingerprint = trustedFingerprint
    }

    /// The fingerprint of a certificate that was refused, if one was.
    var refusedFingerprint: String? {
        lock.withLock { refused }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest) async -> URLRequest? {
        nil
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didReceive challenge: URLAuthenticationChallenge)
        async -> (URLSession.AuthChallengeDisposition, URLCredential?) {
        guard challenge.protectionSpace.authenticationMethod == NSURLAuthenticationMethodServerTrust,
              let trust = challenge.protectionSpace.serverTrust
        else { return (.performDefaultHandling, nil) }

        if SecTrustEvaluateWithError(trust, nil) {
            return (.useCredential, URLCredential(trust: trust))
        }

        guard let chain = SecTrustCopyCertificateChain(trust) as? [SecCertificate], let leaf = chain.first else {
            return (.cancelAuthenticationChallenge, nil)
        }
        let presented = AccessServerClient.fingerprint(SecCertificateCopyData(leaf) as Data)
        if presented == trustedFingerprint {
            return (.useCredential, URLCredential(trust: trust))
        }

        lock.withLock { refused = presented }
        return (.cancelAuthenticationChallenge, nil)
    }
}
