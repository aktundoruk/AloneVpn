import SwiftUI
import TunnelRuntime

/// Connect and disconnect: the whole phone goes through the VPN ("Tüm trafik").
struct HomeView: View {
    let store: ServerStore
    let vpn: VpnController
    @State private var confirmRemove = false

    var body: some View {
        if let profile = store.profile {
            Form {
                Section {
                    LabeledContent("Durum", value: vpn.status.turkish)
                    LabeledContent("Sunucu", value: profile.name)
                    Button(vpn.status == .inactive ? "Bağlan" : "Bağlantıyı kes") {
                        vpn.status == .inactive ? vpn.connect(profile) : vpn.disconnect(profile)
                    }
                } footer: {
                    Text("Bağlıyken telefonun bütün trafiği VPN'den geçer.")
                }

                if let error = vpn.lastError {
                    Section {
                        Text(error).foregroundStyle(.red)
                    }
                }

                Section {
                    Button("Sunucuyu kaldır", role: .destructive) { confirmRemove = true }
                        .disabled(vpn.status != .inactive)
                }
            }
            .navigationTitle("AloneVpn")
            .confirmationDialog("Sunucu kaldırılsın mı?", isPresented: $confirmRemove, titleVisibility: .visible) {
                Button("Kaldır", role: .destructive) { store.remove() }
            } message: {
                Text("Kullanıcı adı ve parola da silinir.")
            }
        }
    }
}

extension TunnelStatus {
    var turkish: String {
        switch self {
        case .inactive: "Bağlı değil"
        case .activating: "Bağlanıyor…"
        case .active: "Bağlı"
        case .deactivating: "Bağlantı kesiliyor…"
        }
    }
}
