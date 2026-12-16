# AloneVpn iOS planı

Durum: 2026-12-16. Apple Developer hesabı hafta sonu alınacak; o zamana kadar hesap ve Xcode gerektirmeyen işler yapılıyor.

## Ne olacak, ne olmayacak

- **Yalnızca "Tüm trafik".** iOS, belirli uygulamaları tünele almayı (per-app VPN) yalnızca bir kurumun yönettiği (MDM) cihazlarda açıyor; sıradan bir uygulama bunu kendisi kuramıyor. Bu yüzden iPhone'da bütün telefon VPN'e girer, program listesi olmaz.
- **Sunucu ekleme masaüstündeki gibi:** sunucu adresi, kullanıcı adı, parola. Uygulama profili sunucudan indirir (`/rest/GetUserlogin`, `sunucu/` kitindeki servis). Profil dosyasını içe aktarmak "gelişmiş" seçenek olarak kalır.
- **Masaüstü motoru taşınmıyor.** iPhone'da `openvpn` programı çalıştırılamaz; servis, SOCKS5 vekili ve yönetim arayüzü de yok. Yerine iOS'un VPN parçası (Network Extension, `NEPacketTunnelProvider`) ve bir OpenVPN kütüphanesi gelir.
- **Bağlantı koptuğunda trafik dışarı sızmasın:** iOS'ta `includeAllNetworks` var (masaüstünde olmayan bir "kill switch"); Faz 2'de denenecek.

## Kütüphane: Partout

| | Partout | OpenVPN 3 |
|---|---|---|
| Dil | Zig/C çekirdek, Swift bağlantıları, SwiftPM ile eklenir | C++; iOS'a bağlamak için ayrıca sarmalayıcı yazmak gerekir (OpenVPNAdapter artık geliştirilmiyor) |
| tls-crypt-v2 (sunucumuz kullanıyor) | var (`session_negotiator.zig`, HARD_RESET_CLIENT_V3) | var (`openvpn/crypto/tls_crypt_v2.hpp`) |
| Bakım | etkin (Passepartout uygulamasının temeli) | etkin (OpenVPN Connect'in temeli) |
| Lisans | GPLv3; ticari lisansı ayrıca satılıyor | AGPLv3 |
| Android | aynı kütüphanenin Android (VpnService) bağlantısı var | ayrı iş |

Öneri: **Partout.** Swift'ten doğrudan kullanılıyor, Android tarafında da aynı kütüphane seçilebilir. Risk: OpenVPN'in kendi kodu değil, yeniden yazılmış bir protokol; Faz 1'de gerçek sunucuyla (tls-crypt-v2, parola, DCO'lu sunucu) denenmeden kesinleşmez. Olmazsa OpenVPN 3'e dönülür.

**Lisans sonucu:** GPLv3 bir kütüphaneyle birleşen uygulama da GPLv3 koşullarıyla dağıtılmalı. Partout'un kendi açıklaması GPL'in App Store'a uygun olmadığını söylüyor. Kendi cihazlarımıza ve arkadaş cihazlarına kurmak için sorun yok; App Store gündeme gelirse ticari lisans ya da bir hukukçuya sormak gerekir. Bu, deponun kendi lisansı için de GPL-3.0'ı doğal seçim yapıyor (karar kullanıcının).

## Yapı

- `ios/AloneVpnKit` — Swift paketi: profil denetimi (`ProfileSanitizer`, masaüstündekinin karşılığı) ve sunucudan profil indirme (`AccessServerClient`). Xcode'suz test edilir: `swift test --package-path ios/AloneVpnKit`.
- `ios/TunnelRuntime` — OpenVPN motoru: Partout 0.178.0 ve o sürümün önceden derlenmiş çekirdeği (`PartoutNative.xcframework`, SHA-256'sı pakette sabit). `TunnelPolicy` bizim kurallarımızı uygular: her şey tünelden (IPv4 ve IPv6), DNS 1.1.1.1/1.0.0.1, sunucunun gönderdiği yönlendirme/DNS/proxy yok sayılır. `swift test --package-path ios/TunnelRuntime`.
- `ios/AloneVpn.xcodeproj` — iki hedef:
  - **AloneVpn** (SwiftUI, `com.alonevpn.ios`): sunucu ekleme (adres + kullanıcı adı + parola), bağlan/kes, sunucuyu kaldırma. Sunucu, parolasıyla birlikte Keychain'de. Simülatörde Partout'un sahte tüneli kullanılır.
  - **PacketTunnel** (`com.alonevpn.ios.tunnel`): `NEPacketTunnelProvider`, Partout'un çalışma zamanını başlatır; günlüğü App Group'a yazar.
  - Profil şimdilik iOS'un sakladığı VPN yapılandırmasının içinde uzantıya gider; ortak Keychain grubuna taşımak ekip kimliği gerektiriyor (Faz 2).
- Yayımlarken `THIRD-PARTY-NOTICES.md` iOS satırlarıyla (Partout GPL-3.0, OpenSSL, Zig/C çekirdeğin bağımlılıkları) genişletilmeli ve kaynakları sürümün yanında sunulmalı.

## Fazlar

- **Faz 0 — hesapsız (yapıldı, 2026-12-16):** kütüphane seçimi, ortak Swift kodu ve testleri, Xcode projesi, Partout bağlandı; simülatör ve cihaz için imzasız derleniyor.
- **Faz 1 — hesap ve Xcode gelince:** Xcode kurulur (App Store'dan, kullanıcı). Xcode projesi (uygulama + uzantı, Network Extension yeteneği, App Group, Keychain grubu). Partout bağlanır. Kullanıcının iPhone'unda, elle konmuş bir profille ilk bağlantı: çıkış adresi VPN'in adresi mi, DNS tünelden mi, IPv6 kapalı mı, kesince her şey geri geliyor mu. Network Extension simülatörde çalışmaz; deneme gerçek cihazda olur.
- **Faz 2 — kullanıcı akışı:** adres + kullanıcı adı + parola ile sunucu ekleme, parolanın Keychain'de saklanması, bağlan/kes, durum ve trafik, `includeAllNetworks`, hata mesajları Türkçe.
- **Faz 3 — dağıtım:** kendi `ios-v<sürüm>` etiketleri (Mac'teki `mac-v` gibi). Yol kararı kullanıcının:
  - **TestFlight:** arkadaşlar davet bağlantısıyla kurar, güncellemeler kendiliğinden gelir; her yapı 90 gün geçerli ve Apple'ın kısa bir incelemesinden geçer.
  - **Ad Hoc:** yılda 100 kayıtlı cihaz, her cihazın kimliği önceden girilir, güncelleme elle.
  - **App Store:** lisans sorunu yüzünden şimdilik dışarıda.

## Kullanıcının kararları

1. Apple Developer hesabı — hafta sonu alınacak.
2. Dağıtım yolu (Faz 3): TestFlight mi, Ad Hoc mu.
3. Deponun kendi lisansı (GPL-3.0 bu kütüphaneyle uyumlu olan).
4. Paket kimliği: `com.alonevpn.ios` önerisi (Mac'teki `com.alonevpn.app` ile aynı aile).
