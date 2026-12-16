import TunnelRuntime
import SwiftUI

/// Adding a server the consumer way: address, username, password. The
/// profile is fetched from the server, checked, and stored with the
/// credentials; the home screen then offers to connect.
struct AddServerView: View {
    let store: ServerStore
    @State private var server = ""
    @State private var username = ""
    @State private var password = ""
    @State private var busy = false
    @State private var outcome: Outcome?
    @State private var pendingFingerprint: String?

    enum Outcome {
        case failure(String)
    }

    var body: some View {
        Form {
            Section {
                TextField("Sunucu adresi", text: $server)
                    .textContentType(.URL)
                    .keyboardType(.URL)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
                TextField("Kullanıcı adı", text: $username)
                    .textContentType(.username)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
                SecureField("Parola", text: $password)
                    .textContentType(.password)
            } footer: {
                Text("Örnek: vpn.ornek.com ya da 203.0.113.5")
            }

            Section {
                Button {
                    fetch(trusting: nil)
                } label: {
                    HStack {
                        Text("Sunucuyu ekle")
                        if busy {
                            Spacer()
                            ProgressView()
                        }
                    }
                }
                .disabled(busy || server.isEmpty || username.isEmpty || password.isEmpty)
            }

            if let outcome {
                Section {
                    switch outcome {
                    case .failure(let message):
                        Text(message).foregroundStyle(.red)
                    }
                }
            }
        }
        .navigationTitle("AloneVpn")
        .alert(
            "Sunucunun kimliği doğrulanamadı",
            isPresented: Binding(get: { pendingFingerprint != nil }, set: { if !$0 { pendingFingerprint = nil } }),
            presenting: pendingFingerprint
        ) { fingerprint in
            Button("Güven ve devam et") { fetch(trusting: fingerprint) }
            Button("Vazgeç", role: .cancel) {}
        } message: { fingerprint in
            Text("Sertifika parmak izi:\n\(fingerprint)\n\nYalnızca bu değer sunucunuzunkiyle aynıysa devam edin.")
        }
    }

    private func fetch(trusting fingerprint: String?) {
        busy = true
        outcome = nil
        Task {
            defer { busy = false }
            switch await AccessServerClient.fetchProfile(
                server: server, username: username, password: password, trustedFingerprint: fingerprint) {
            case .success(let text):
                let checked = ProfileSanitizer.sanitize(text)
                let host = AccessServerClient.profileAddress(server)?.host() ?? server
                do {
                    try store.save(TunnelPolicy.makeProfile(
                        name: host, ovpn: checked.text, username: username, password: password))
                } catch {
                    outcome = .failure("Sunucunun profili kullanılamadı: \(error)")
                }
            case .untrustedCertificate(let presented):
                pendingFingerprint = presented
            case .failed(let message):
                outcome = .failure(message)
            }
        }
    }
}
