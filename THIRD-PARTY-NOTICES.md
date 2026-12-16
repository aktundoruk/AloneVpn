# Üçüncü taraf yazılımlar / Third-party software

AloneVpn'in kurulum dosyaları, başkalarının yazdığı aşağıdaki yazılımları içerir. Her birinin lisans metni ve telif notları [`licenses/`](licenses) klasöründedir; kurulumlar bu klasörü de taşır (Mac: `AloneVpn.app/Contents/Resources/Licenses`, Windows: kurulum klasöründe `licenses`).

AloneVpn's installers contain the software listed below. Its licence texts and copyright notices are in [`licenses/`](licenses), which the installers carry as well.

## Kurulumun içindekiler / Included in the installers

| Bileşen | Sürüm | Lisans | Sistem | Metin |
|---|---|---|---|---|
| .NET runtime | 10.0.16 | MIT (+ kendi üçüncü taraf notları) | Windows, Mac | `dotnet-LICENSE.txt`, `dotnet-THIRD-PARTY-NOTICES.txt` |
| Avalonia | 12.2.0 | MIT | Windows, Mac | `Avalonia-LICENSE.md`, `Avalonia-NOTICE.md` |
| Inter yazı tipi (Avalonia.Fonts.Inter) | 12.2.0 | SIL Open Font License 1.1 | Windows, Mac | `Inter-font-OFL.txt` |
| SkiaSharp, HarfBuzzSharp (Skia, HarfBuzz, FreeType, libpng, libjpeg-turbo, libwebp, expat, ICU …) | 3.119.4, 8.3.1.3 | MIT; içerdikleri yerel kütüphaneler BSD/MIT benzeri | Windows, Mac | `SkiaSharp-LICENSE.md`, `HarfBuzzSharp-LICENSE.txt`, `SkiaSharp-native-dependencies.txt` |
| ANGLE (Avalonia.Angle.Windows.Natives) | 2.1.27548 | BSD | Windows | `ANGLE-LICENSE.txt` |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | Windows, Mac | `CommunityToolkit-LICENSE.md`, `CommunityToolkit-THIRD-PARTY-NOTICES.txt` |
| MicroCom.Runtime | 0.11.7 | MIT | Windows, Mac | `MicroCom-LICENSE.txt` |
| Microsoft.IO.RecyclableMemoryStream | 3.0.1 | MIT | Windows, Mac | `RecyclableMemoryStream-LICENSE.txt` |
| Tmds.DBus.Protocol | 0.94.1 | MIT | Windows, Mac | `Tmds.DBus-LICENSE.txt` |
| OpenVPN | 2.7.10 | GPL 2.0 (OpenSSL ile bağlanma istisnasıyla) | Mac | `OpenVPN-COPYING.txt`, `OpenVPN-COPYRIGHT.GPL.txt` |
| OpenSSL (OpenVPN'in içine statik bağlı) | 3.5.10 | Apache 2.0 | Mac | `OpenSSL-LICENSE.txt` |
| OpenVPN'in macOS DNS betiği (`dns-updown`) | 2.7.10 | BSD 2-Clause | Mac | `OpenVPN-dns-updown-BSD-2-Clause.txt` |

The .NET libraries `System.*` and `Microsoft.Extensions.*` are part of .NET (MIT).

### OpenVPN ve OpenSSL'in kaynak kodu / Source code of OpenVPN and OpenSSL

Mac kurulumundaki `openvpn` programı, OpenVPN ve OpenSSL'in resmi kaynak kodundan, **değiştirilmeden**, [`scripts/build-openvpn-macos.sh`](scripts/build-openvpn-macos.sh) ile derlenir. Kullanılan kaynak arşivleri (`openvpn-<sürüm>.tar.gz`, `openssl-<sürüm>.tar.gz`) her Mac sürümünün GitHub sayfasında, kurulum dosyasıyla aynı yerde durur (GPL 2.0, madde 3: kaynak kodu programla aynı yerden sunulur).

The `openvpn` program in the Mac installer is built from the official, **unmodified** sources of OpenVPN and OpenSSL by `scripts/build-openvpn-macos.sh`. The source archives used are attached to every Mac release, offered from the same place as the installer (GPL 2.0, section 3).

## Kurulumun indirip kurdukları / Downloaded by the Windows setup

Windows kurulumu şunları içinde taşımaz; bilgisayarda yoksa yayıncılarının sitesinden indirip kurar. Her biri kendi lisansıyla gelir:

The Windows setup does not carry these; it downloads them from their publishers when missing. Each comes with its own licence:

| Bileşen | Lisans |
|---|---|
| [OpenVPN](https://openvpn.net/community/) (tünel motoru ve TAP sürücüsü) | GPL 2.0 |
| [Windows Packet Filter](https://www.ntkernel.com/windows-packet-filter/) (NT Kernel Resources) | [Yayıncının şartları](https://www.ntkernel.com/windows-packet-filter/licensing/): kişisel, eğitim ve kâr amacı gütmeyen kullanım için ücretsiz; ticari kullanım ayrı lisans ister |
| [ProxiFyre](https://github.com/wiresock/proxifyre) | AGPL 3.0 |
| [Microsoft Visual C++ çalışma zamanı](https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist) | Microsoft yazılım lisansı |

AloneVpn ücretsizdir ve satılmaz. Bir gün ücretli sunulursa Windows Packet Filter için ticari lisans alınmalı ya da bu bölüm yeniden yazılmalıdır.
