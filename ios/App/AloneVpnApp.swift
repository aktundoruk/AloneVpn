import SwiftUI
import TunnelRuntime

@main
struct AloneVpnApp: App {
    @State private var store: ServerStore
    @State private var vpn: VpnController

    init() {
        let store = ServerStore()
        _store = State(initialValue: store)
        _vpn = State(initialValue: VpnController(store: store))
    }

    var body: some Scene {
        WindowGroup {
            NavigationStack {
                if store.profile == nil {
                    AddServerView(store: store)
                } else {
                    HomeView(store: store, vpn: vpn)
                }
            }
        }
    }
}
