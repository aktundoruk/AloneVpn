import Foundation
import Observation
import TunnelRuntime

/// The user's server: one profile, password included, kept in the keychain.
/// It also feeds Partout's tunnel strategy with the profiles it may install.
@MainActor @Observable
final class ServerStore {
    private(set) var profile: Profile?

    @ObservationIgnored let events: AsyncStream<ProfilesEvent>
    @ObservationIgnored private let continuation: AsyncStream<ProfilesEvent>.Continuation
    @ObservationIgnored private let keychain = AppleKeychain(.global, service: AppIdentity.appBundleId)
    @ObservationIgnored private let coder = BasicProfileCoder()
    private static let key = "profile"

    init() {
        (events, continuation) = AsyncStream.makeStream(of: ProfilesEvent.self)
        profile = (try? keychain.password(for: Self.key)).flatMap { try? coder.profile(fromString: $0) }
        continuation.yield(.snapshot(profile.map { [$0] } ?? []))
    }

    func save(_ profile: Profile) throws {
        try keychain.set(password: try coder.string(fromProfile: profile), for: Self.key)
        if let old = self.profile, old.id != profile.id {
            continuation.yield(.changes([.remove(old.id)]))
        }
        self.profile = profile
        continuation.yield(.changes([.upsert(profile)]))
    }

    func remove() {
        guard let profile else { return }
        _ = keychain.removePassword(for: Self.key)
        self.profile = nil
        continuation.yield(.changes([.remove(profile.id)]))
    }
}
