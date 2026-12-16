import Foundation
import Observation
import TunnelRuntime

/// Connects and disconnects through Partout. The simulator cannot run a
/// Network Extension, so there a stand-in tunnel answers instead.
@MainActor @Observable
final class VpnController {
    private let tunnel: PartoutTunnelObservable
    var lastError: String?

    init(store: ServerStore) {
        tunnel = PartoutTunnelObservable(tunnel: Self.makeTunnel(events: store.events))
    }

    /// Built outside the main actor: the tunnel calls these closures from its own.
    private nonisolated static func makeTunnel(events: AsyncStream<ProfilesEvent>) -> PartoutTunnel {
#if targetEnvironment(simulator)
        PartoutTunnel(strategy: FakeTunnelStrategy()) {
            SharedTunnelEnvironment(profileId: $0)
        }
#else
        let strategy = NETunnelStrategy(
            bundleIdentifier: AppIdentity.tunnelBundleId,
            source: events,
            coder: TunnelSetup.protocolCoder,
            fingerprint: { _ in UUID().uuidString }
        )
        return PartoutTunnel(strategy: strategy) { profileId in
            NETunnelEnvironment(profileId: profileId) {
                guard case .environment(let environment) = try await strategy.sendMessage(.environment(), to: $0)
                else { return nil }
                return environment
            }
        }
#endif
    }

    var status: TunnelStatus { tunnel.status }

    func connect(_ profile: Profile) {
        run { try await self.tunnel.connect(to: profile) }
    }

    func disconnect(_ profile: Profile) {
        run { try await self.tunnel.disconnect(from: profile.id) }
    }

    private func run(_ action: @escaping @MainActor () async throws -> Void) {
        lastError = nil
        Task {
            do {
                try await action()
            } catch {
                lastError = error.localizedDescription
            }
        }
    }
}
