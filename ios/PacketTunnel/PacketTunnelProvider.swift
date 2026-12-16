import NetworkExtension
import TunnelRuntime

/// The VPN itself, run by iOS in a process of its own. The profile arrives in
/// the VPN configuration the app saved (`TunnelSetup.protocolCoder`); Partout
/// runs OpenVPN with it.
final class PacketTunnelProvider: NEPacketTunnelProvider, @unchecked Sendable {
    private var runtime: PartoutProviderRuntime?

    override func startTunnel(options: [String: NSObject]?, completionHandler: @escaping (Error?) -> Void) {
        let done = Callback(completionHandler)
        Task {
            do {
                try await start()
                done.call(nil)
            } catch {
                PartoutLog.shared.flush()
                done.call(error)
            }
        }
    }

    override func stopTunnel(with reason: NEProviderStopReason, completionHandler: @escaping () -> Void) {
        let done = Callback(completionHandler)
        Task {
            await runtime?.stopTunnel()
            runtime = nil
            PartoutLog.shared.flush()
            done.call()
        }
    }

    override func handleAppMessage(_ messageData: Data, completionHandler: ((Data?) -> Void)? = nil) {
        let done = completionHandler.map(Callback.init)
        Task {
            let reply = await runtime?.handleAppMessage(messageData)
            done?.call(reply)
        }
    }

    override func sleep(completionHandler: @escaping () -> Void) {
        let done = Callback(completionHandler)
        Task {
            await runtime?.sleep()
            done.call()
        }
    }

    override func wake() {
        runtime?.wake()
    }

    private func start() async throws {
        PartoutLoggingBackend.configure(
            url: TunnelSetup.logDirectory.appending(component: "tunnel.log"),
            options: .withDefaults(format: "%t - %c %m", maxLevel: .info, maxSize: 100_000, maxHistoryLines: 2000),
            privateData: false
        )
        let profile = try Profile(withNEProvider: self, decoder: TunnelSetup.protocolCoder)
        let runtime = try PartoutProviderRuntime(
            provider: self,
            profile: profile,
            options: .init(dnsFallbackServers: TunnelPolicy.dnsServers, logsSnapshots: false),
            defaults: TunnelSetup.sharedDefaults,
            cacheDir: FileManager.default.temporaryDirectory.path()
        )
        self.runtime = runtime
        try await runtime.startTunnel()
    }
}

/// Carries an Objective-C completion handler into a task. Each is called once.
private struct Callback<each Value>: @unchecked Sendable {
    let body: (repeat each Value) -> Void
    init(_ body: @escaping (repeat each Value) -> Void) { self.body = body }
    func call(_ value: repeat each Value) { body(repeat each value) }
}
