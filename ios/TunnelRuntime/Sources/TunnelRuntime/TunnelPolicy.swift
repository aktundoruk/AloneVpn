import Foundation

/// What a profile is not allowed to decide. The counterpart of the desktop
/// "Tüm trafik" mode: everything goes through the tunnel (IPv4 and IPv6),
/// names are resolved by AloneVpn's own DNS servers, and the server's pushed
/// routes, DNS and proxy are ignored.
public enum TunnelPolicy {
    public static let dnsServers = ["1.1.1.1", "1.0.0.1"]

    public enum Failure: Error, Equatable, CustomStringConvertible {
        case notOpenVPN

        public var description: String {
            switch self {
            case .notOpenVPN: "Bu dosya bir OpenVPN profili değil."
            }
        }
    }

    /// Builds the profile the tunnel runs from a profile text that has already
    /// passed `ProfileSanitizer`, plus the user's credentials.
    public static func makeProfile(
        id: Profile.ID = UniqueID(),
        name: String,
        ovpn: String,
        username: String,
        password: String
    ) throws -> Profile {
        guard let imported = try PartoutRuntime().importModule(from: ovpn) as? OpenVPNModule else {
            throw Failure.notOpenVPN
        }

        var openVPN = imported.builder()
        var configuration = openVPN.configurationBuilder ?? OpenVPN.Configuration.Builder()
        configuration.noPullMask = [.routes, .dns, .proxy]
        configuration.routingPolicies = [.IPv4, .IPv6]
        openVPN.configurationBuilder = configuration
        openVPN.credentials = OpenVPN.Credentials.Builder(username: username, password: password).build()

        let dns = try DNSModule.Builder(servers: dnsServers).build()

        var profile = Profile.Builder(id: id, name: name, modules: [try openVPN.build(), dns], activatingModules: true)
        profile.behavior = ProfileBehavior(disconnectsOnSleep: false, includesAllNetworks: false)
        return try profile.build()
    }
}

/// What the app and the extension share to hand a profile to iOS and back.
public enum TunnelSetup {
    /// The profile travels in the VPN configuration iOS keeps for the app.
    /// Faz 2 moves it into the shared keychain group (`KeychainNEProtocolCoder`),
    /// which needs the developer team's identifier.
    public static var protocolCoder: ProviderNEProtocolCoder {
        ProviderNEProtocolCoder(
            .global,
            tunnelBundleIdentifier: AppIdentity.tunnelBundleId,
            coder: BasicProfileCoder(),
            uid: 1
        )
    }

    /// Settings both processes can read; the App Group, or the process's own when that is not available.
    public static var sharedDefaults: UserDefaults {
        UserDefaults(suiteName: AppIdentity.appGroup) ?? .standard
    }

    /// Where the tunnel writes its log: the App Group, so the app can show it.
    public static var logDirectory: URL {
        FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: AppIdentity.appGroup)?
            .appending(components: "Library", "Caches")
            ?? FileManager.default.temporaryDirectory
    }
}
