# AloneVpn

Yalnızca seçtiğin uygulamaların trafiğini tünele sokan OpenVPN istemcisi. Sistemin geri kalanı normal internet bağlantısını kullanmaya devam eder.

## Durum

| Platform | Durum |
|---|---|
| Linux | Çalışıyor (network namespace). Sahte bir OpenVPN ile uçtan uca test edildi; gerçek bir sunucuya karşı henüz denenmedi. |
| Windows | Henüz yazılmadı. Tasarım [yol haritasında](#yol-haritası). |

## Linux'ta kullanım

Gerekenler: `openvpn`, `iproute2`, `sudo`, `setpriv` (util-linux) ve bir `.ovpn` profili.

```sh
# 1. Tüneli aç (ön planda çalışır, Ctrl+C ile kapanır)
sudo alonevpn up --profile ~/vpn/sunucu.ovpn

# 2. Başka bir terminalde: uygulamayı tünelin içinde başlat
alonevpn run discord

# Kontrol: tünelin dış IP'si görünmeli
alonevpn run curl -s https://ifconfig.me

alonevpn status
sudo alonevpn down
```

`alonevpn run` ile başlatılmayan hiçbir şey VPN'e girmez. `run` ile başlatılan uygulama da VPN dışına çıkamaz: tünel düşerse bağlantısı kesilir, normal hatta geri dönmez.

### Ayar dosyası (isteğe bağlı)

`/etc/alonevpn/config.json` ya da `--config <dosya>`:

```jsonc
{
  "profile": "/etc/alonevpn/sunucu.ovpn",
  "openVpnPath": null,              // boşsa PATH'te aranır
  "linux": {
    "namespace": "alonevpn",
    "tunName": "alonetun0",
    "dns": []                       // doluysa sunucunun gönderdiği DNS yerine bunlar kullanılır
  }
}
```

DNS sırası: ayardaki `dns` → sunucunun gönderdiği → `1.1.1.1`, `1.0.0.1`.

## Nasıl çalışır (Linux)

1. `up`, `alonevpn` adında bir network namespace açar. İçinde yalnızca `lo` vardır.
2. OpenVPN ana namespace'te çalışır (sunucuya normal hattan bağlanır) ama arayüzü kendisi ayarlamaz (`--ifconfig-noexec --route-noexec`).
3. Tünel kurulunca OpenVPN `--up` kancası olarak yine `alonevpn`'i çağırır. Kanca `tun` arayüzünü namespace'in içine taşır, adresini ve varsayılan rotayı orada kurar.
4. `run`, programı `ip netns exec` ile bu namespace'te ve seni çağıran kullanıcı olarak başlatır.
5. Namespace'e özel `resolv.conf` ve `nsswitch.conf` yazılır; DNS sorguları da tünelden gider (systemd-resolved üzerinden sızmaz).

Namespace'te tünelden başka çıkış olmadığı için ayrı bir kill-switch gerekmez.

### Bilinen sınırlar

- Uygulamanın `alonevpn run` ile başlatılması gerekir; zaten çalışan bir süreç tünele alınamaz.
- Profilde `user`/`group` ile yetki düşürme varsa, yeniden bağlanmada kanca çalışamaz.
- `run`, masaüstü oturum değişkenlerini korumak için `sudo -E` kullanır; sudoers ayarın buna izin vermelidir.

## Geliştirme

.NET 10 SDK gerekir.

```sh
dotnet test AloneVpn.slnx

# Tek dosyalık Linux çıktısı
dotnet publish src/AloneVpn -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -o artifacts/linux-x64

# Uçtan uca test (root; VPN sunucusu gerekmez, sahte bir openvpn kullanır)
sudo tests/integration/run.sh "$PWD/artifacts/linux-x64/alonevpn"
```

## Yol haritası

1. **Linux'ta gerçek sunucu testi** ve ilk sürüm.
2. **Windows arka ucu.** Windows'ta uygulama bazlı yönlendirme yerleşik değil, bu yüzden:
   - OpenVPN varsayılan rotayı değiştirmeden bağlanır.
   - Bir Windows servisi [WinDivert](https://reqrypt.org/windivert.html) ile giden paketleri yakalar, paketin hangi `.exe`'ye ait olduğuna bakar.
   - Listedeki uygulamaların (ör. `Discord.exe` ve alt süreçleri) paketleri VPN arayüzüne çevrilir, dönüş paketleri geri çevrilir. Discord ses kanalları UDP kullandığı için TCP ve UDP birlikte ele alınacak.
   - DNS ve kill-switch ayrıca yazılacak.
3. **Arayüz.** Uygulama listesini düzenlemek ve bağlan/kes için küçük bir pencere.
