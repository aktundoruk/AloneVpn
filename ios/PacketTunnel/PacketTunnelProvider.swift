import AloneVpnKit
import NetworkExtension

/// The VPN itself, run by iOS in its own process. Until the OpenVPN library
/// (Partout) is linked it refuses to start, so nothing half-made ever carries
/// traffic.
final class PacketTunnelProvider: NEPacketTunnelProvider {
    override func startTunnel(options: [String: NSObject]?, completionHandler: @escaping (Error?) -> Void) {
        completionHandler(NEVPNError(.configurationInvalid))
    }

    override func stopTunnel(with reason: NEProviderStopReason, completionHandler: @escaping () -> Void) {
        completionHandler()
    }
}
