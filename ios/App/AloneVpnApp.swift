import SwiftUI

@main
struct AloneVpnApp: App {
    var body: some Scene {
        WindowGroup {
            NavigationStack {
                AddServerView()
            }
        }
    }
}
