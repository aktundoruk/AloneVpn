import AloneVpnKit
import SwiftUI

/// Adding a server the consumer way: address, username, password. The
/// profile is fetched from the server and checked; storing it and connecting
/// come with the tunnel (Faz 1).
struct AddServerView: View {
    @State private var server = ""
    @State private var username = ""
    @State private var password = ""
    @State private var busy = false
    @State private var outcome: Outcome?
    @State private var pendingFingerprint: String?

    enum Outcome {
        case profile(SanitizedProfile)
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
                    case .profile(let profile):
                        LabeledContent("Sunucu", value: profile.server ?? "?")
                        ForEach(profile.removed, id: \.self) { note in
                            Text(note).font(.footnote).foregroundStyle(.secondary)
                        }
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
                outcome = .profile(ProfileSanitizer.sanitize(text))
            case .untrustedCertificate(let presented):
                pendingFingerprint = presented
            case .failed(let message):
                outcome = .failure(message)
            }
        }
    }
}
