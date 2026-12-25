# AloneVpn

Yalnızca seçtiğin uygulamaların trafiğini tünele sokan OpenVPN istemcisi. Sistemin geri kalanı normal internet bağlantısını kullanmaya devam eder. İstersen tek tuşla bilgisayarın bütün trafiğini VPN'den geçirebilir, aynı tuşla geri dönebilirsin (Windows).

### İndir

| | |
|---|---|
| **Windows** (64 bit) | **[AloneVpn-Setup-0.6.0.exe](https://github.com/aktundoruk/AloneVpn/releases/download/v0.6.0/AloneVpn-Setup-0.6.0.exe)** · [kurulumda ne olur](#windowsa-kurulum) |
| **Mac** (Apple Silicon: M1 ve sonrası, macOS 12+) | **[AloneVpn-Setup-0.5.0.pkg](https://github.com/aktundoruk/AloneVpn/releases/download/mac-v0.5.0/AloneVpn-Setup-0.5.0.pkg)** · [kurulumda ne olur](#maca-kurulum) |
| Linux | hazır paket yok, [kaynaktan derlenir](#masaüstü-uygulaması-linux) |

Bağlantıya tıklayınca dosya iner; çift tıklayıp kurarsın. İçerdiği başka yazılımlar ve lisansları: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Windows ve Mac ayrı sürümlerle ilerler (Windows `v0.6.0`, Mac `mac-v0.5.0` gibi); bütün sürümler: [Releases](https://github.com/aktundoruk/AloneVpn/releases).

## Önce: bir OpenVPN sunucusu gerekir

AloneVpn yalnızca bir **istemcidir** ve şu an yalnızca **OpenVPN** ile çalışır (WireGuard ve diğer protokoller desteklenmez). İçinde hazır bir sunucu ya da VPN hizmeti yoktur: bağlanacağın bir OpenVPN sunucusunu önce kendin kurmalı ya da güvendiğin birinin sunucusunda hesabın olmalı. Elinde zaten bir sunucu adresi ile kullanıcı adı ve parola, ya da bir `.ovpn` dosyası varsa bu bölümü atlayabilirsin.

"Sunucu adresi, kullanıcı adı, parola" ile sunucu eklemenin iki yolu var. İkisi de denendi ve çalışıyor:

- **OpenVPN Access Server:** kurulumu en kısa olan yol. Lisans olmadan aynı anda en fazla **iki bağlantıya** izin verir.
- **OpenVPN topluluk sürümü + bu depodaki sunucu kiti:** ücretsiz ve açık kaynak, bağlantı sınırı yok. Kurulumu tek betik yapar.

Bunların dışında `.ovpn` dosyası veren herhangi bir OpenVPN sunucusu da kullanılabilir; bu durumda adres, kullanıcı adı ve parola yetmez, dosyayı içe aktarırsın (aşağıda).

### Yol 1: OpenVPN Access Server

1. **Bir sunucu kirala.** Dış IP adresi olan küçük bir sanal sunucu (VPS) yeterli; işletim sistemi olarak Ubuntu 22.04 / 24.04 LTS ya da Debian 13 seç. Sunucunun bulunduğu ülke, tünele alacağın uygulamaların internete çıkacağı yerdir. Güvenlik duvarında TCP 443, TCP 943 ve UDP 1194 açık olmalı.
2. **Access Server'ı kur.** Sunucuya SSH ile bağlanıp:

   ```sh
   sudo apt update && sudo apt upgrade
   curl -fsS https://packages.openvpn.net/as/install.sh -o /tmp/as-install.sh
   sudo bash /tmp/as-install.sh --yes
   ```

   Kurulum bittiğinde ekrana yönetici hesabını (`openvpn`) ve onun için üretilen parolayı yazar; bunu not al.
3. **Bir kullanıcı oluştur.** Tarayıcıda `https://SUNUCU-ADRESİ:943/admin` adresini aç (sertifika kendinden imzalı olduğu için tarayıcı uyarır; kendi sunucunda bu beklenir). Yönetici hesabıyla girip kullanıcı yönetiminden VPN için bir kullanıcı ve parola tanımla. Ağ ayarlarındaki sunucu adresinin, sunucunun dış IP adresi ya da alan adı olduğunu da kontrol et; istemcilere verilen profil bu adresi kullanır.
4. **AloneVpn'e ekle.** Uygulamada Sunucular → "Sunucu ekle…" ile sunucu adresini, kullanıcı adını ve parolayı gir. İlk seferde uygulama sunucunun sertifika parmak izini gösterip onay ister (kendinden imzalı sertifikada bu normaldir); onayladıktan sonra profil sunucudan alınır ve "Bağlan" ile bağlanabilirsin.

Güncel ve ayrıntılı anlatım için: [Access Server kurulum belgeleri](https://openvpn.net/as-docs/installation.html), [desteklenen sistemler](https://openvpn.net/as-docs/system-requirements/).

### Yol 2: OpenVPN topluluk sürümü + sunucu kiti

AloneVpn bir sunucuyu adres, kullanıcı adı ve parola ile eklerken Access Server'a özgü bir istek gönderir (`GET /rest/GetUserlogin`). [`sunucu/`](sunucu/BENIOKU.md) klasöründeki kit bu isteği taklit eden küçük bir profil servisi kurar. Böylece ücretsiz topluluk sürümüyle kurulmuş bir sunucu da Access Server gibi eklenebilir.

1. **Bir sunucu kirala.** Dış IP adresi olan küçük bir sanal sunucu yeterli. İşletim sistemi olarak **Ubuntu 26.04** ya da **Debian 13** seç. TCP 443'ü başka bir program (web sunucusu gibi) kullanmamalı. Sağlayıcının kendi güvenlik duvarı varsa UDP 1194 ve TCP 443'ü aç; sunucunun içindeki güvenlik duvarını kit ayarlar.
2. **Kiti çalıştır.** Sunucuya SSH ile bağlanıp (adres yerine sunucunun dış IP adresini ya da alan adını yaz):

   ```sh
   sudo apt update && sudo apt install -y git
   git clone https://github.com/aktundoruk/AloneVpn
   cd AloneVpn/sunucu
   sudo ./kur.sh 203.0.113.10
   ```

   Betik OpenVPN'i, sertifikaları, güvenlik duvarını ve profil servisini kurar. Sonunda profil servisinin sertifika parmak izini yazar; bunu not al.
3. **Bir kullanıcı oluştur.** `sudo vpn-kullanici ekle ayse` komutu parolayı sorar ve kullanıcının profilini hazırlar.
4. **AloneVpn'e ekle.** Sunucular → "Sunucu ekle…" ile sunucu adresini, kullanıcı adını ve parolayı gir. Uygulama ilk seferde sertifika parmak izini gösterip onay ister; kurulumun yazdığıyla aynı olmalı.

Kit, elle kurulmuş gerçek bir Ubuntu 26.04 sunucusunda (OpenVPN 2.7) curl, OpenVPN'in Linux istemcisi ve Windows'ta AloneVpn ile denendi. `kur.sh` betiği ise o kurulumun adımlarından yazıldı ve henüz sıfırdan bir sunucuda çalıştırılmadı. Ayrıntılar, kullanıcı yönetimi ve dosyaların yerleri: [sunucu/BENIOKU.md](sunucu/BENIOKU.md).

### Başka bir OpenVPN sunucusu

Topluluk sürümüyle kiti kullanmadan kurulmuş bir sunucu ([resmi kurulum rehberi](https://openvpn.net/community-resources/how-to/)) ya da sana `.ovpn` dosyası veren herhangi bir OpenVPN sunucusu da kullanılabilir. Sunucular → ".ovpn dosyasından ekle…" ile dosyayı seç, gerekiyorsa kullanıcı adı ve parolayı gir. Güvenlik nedeniyle dosyadaki betik çalıştıran ve dosya yazan satırlar kullanılmaz; uygulama hangilerini attığını bildirir.

Bağlanmak için sunucu tarafında AloneVpn'e özel bir ayar gerekmez: hangi programların tünelden geçeceğine istemci karar verir. Kit yalnızca adres, kullanıcı adı ve parola ile eklemeyi sağlar.

## Durum

| Platform | Durum |
|---|---|
| Windows | Masaüstü uygulaması ve arka plan servisi gerçek sunucu ve Discord ile denendi, çalışıyor. |
| Linux | Servis, masaüstü uygulaması ve komut satırı yazıldı. WSL'de sahte bir OpenVPN ve gerçek systemd ile uçtan uca test edildi; gerçek bir OpenVPN sunucusuna ve gerçek bir masaüstüne karşı henüz denenmedi. |
| macOS | Kurulum paketi, servis, uygulama ve **"Tüm trafik"** kipi gerçek sunucuyla denendi, çalışıyor (Apple Silicon, macOS 27). Programları tek tek tünele almak Mac'te **henüz yok**. Uygulama içi güncelleme yazıldı, gerçek bir sürümle henüz denenmedi. |

## Masaüstü uygulaması (Linux)

Gerekenler: `openvpn`, `iproute2`, `setpriv` (util-linux), systemd; arayüz için X11 kitaplıkları `libice6` ve `libsm6` (masaüstü dağıtımlarında kurulu gelir).

```sh
# Derleme (Windows ya da Linux'ta): artifacts/app-linux-x64 klasörünü üretir
dotnet publish src/AloneVpn -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -o artifacts/app-linux-x64
dotnet publish src/AloneVpn.App -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts/app-linux-x64

sudo ./alonevpn service install   # systemd servisi; bir kez
./AloneVpnApp                     # pencere uygulaması, normal kullanıcı olarak
```

Windows'tan farkı: Linux'ta bir program, tünelin içinde **başlatılırsa** VPN'i kullanır. Ana sayfadaki "Uygulama ekle" yüklü masaüstü uygulamalarını listeler; listeye eklediğin programı "Tünelde başlat" ile açarsın. Program zaten açıksa (ör. Discord tek kopya çalışır) önce kapatılmalıdır. Komut satırından aynısı: `alonevpn ctl launch discord`.

Program seni çağıran kullanıcı olarak, masaüstü oturumunun ortam değişkenleriyle çalışır; servis ortamı root yetkili hiçbir sürece vermez. Kayıtlı parolalar yalnızca root'un okuyabildiği `/var/lib/alonevpn` altında durur (Linux'ta sistem servisleri için DPAPI benzeri bir şifreli depo yok).

## Mac'e kurulum

Kurulum dosyasını [buradan indir](https://github.com/aktundoruk/AloneVpn/releases/download/mac-v0.5.0/AloneVpn-Setup-0.5.0.pkg) (Apple Silicon, macOS 12 ve sonrası; her sürümde [Releases](https://github.com/aktundoruk/AloneVpn/releases) sayfasında "Assets" altında `AloneVpn-Setup-<sürüm>.pkg` olarak da durur). Çift tıklamak yeterli; kurulum bir kez yönetici parolası ister. Kurulum:

- AloneVpn'i *Uygulamalar* klasörüne kurar.
- Arka plan servisini kurar ve başlatır (launchd); bilgisayar açılınca da çalışır. Servis, kendi `openvpn`'i ve DNS betiği yalnızca root'un yazabildiği `/usr/local/lib/alonevpn` altına kopyalanır. Homebrew ya da başka bir şey gerekmez.
- Bittiğinde uygulamayı açar. Yeniden çalıştırıldığında mevcut kurulumu günceller; sunucular ve kayıtlı parolalar (`/var/db/alonevpn`) korunur.

Paket bir Apple geliştirici kimliğiyle imzalı olmadığı için macOS ilk açılışta "doğrulanamadı" diyerek engeller. Bir kez izin vermek yeter:

1. Uyarıyı **Tamam** ile kapat.
2. **Sistem Ayarları → Gizlilik ve Güvenlik**'i aç, aşağı kaydır.
3. "AloneVpn-Setup… engellendi" satırının yanındaki **Yine de Aç**'a bas, parolanı gir. Kurulum başlar.

Kaldırmak için (henüz bir kaldırma düğmesi yok):

```sh
sudo /usr/local/lib/alonevpn/alonevpn service uninstall
sudo rm -rf /Applications/AloneVpn.app /usr/local/lib/alonevpn   # sunucular ve parolalar için ayrıca: /var/db/alonevpn
```

Paketi üretmek için (.NET 10 SDK ve Apple'ın komut satırı araçları, `xcode-select --install`, gerekir):

```sh
scripts/build-macos-pkg.sh        # artifacts/setup/AloneVpn-Setup-<sürüm>.pkg
```

Betik önce `scripts/build-openvpn-macos.sh` ile OpenSSL ve OpenVPN'i kaynaktan derler (sabitlenmiş SHA-256 özetleriyle doğrulanır), sonra uygulamayı `AloneVpn.app` olarak paketler.

Mac'te iki kip var:

- **Tüm trafik** (yeni kurulumda varsayılan): Mac'in bütün internet trafiği VPN'den geçer. DNS sorguları da tünelden gider (bağlantı süresince 1.1.1.1 ve 1.0.0.1; bağlantı kesilince eski ayar geri gelir), IPv6 kapatılır ki tünelin dışına sızmasın.
- **Yalnızca proxy**: Mac normal bağlantısını kullanır; VPN'i yalnızca proxy ayarı olan programlar kullanır (`socks5://127.0.0.1:1080`).

Programları tek tek tünele almak (Windows'taki gibi yalnızca Discord) Mac'te henüz yok. macOS'un güvenlik duvarıyla (`pf`) yapılan ilk deneme çalışmadı; bunun sağlam yolu Apple'ın Network Extension'ı, o da ücretli bir Apple geliştirici hesabı gerektiriyor.

## Linux'ta kullanım (komut satırı, servissiz)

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

## Windows'a kurulum

Kurulum dosyası [son sürümün sayfasında](https://github.com/aktundoruk/AloneVpn/releases/latest), "Assets" başlığının altındadır: `AloneVpn-Setup-<sürüm>.exe`. İndirip çalıştırmak yeterli. Kurulum:

- AloneVpn'i `C:\Program Files\AloneVpn` altına kurar, servisi başlatır, Başlat menüsüne kısayol ekler.
- Bilgisayarda eksik olan bileşenleri yayıncılarından indirip kurar: OpenVPN (yalnızca tünel motoru ve TAP sürücüsü), Windows Packet Filter sürücüsü, ProxiFyre ve gerekiyorsa Microsoft Visual C++ çalışma zamanı. Kurulu olanlara dokunmaz. İndirilen her dosya betikte sabitlenmiş SHA-256 özetiyle (Microsoft çalışma zamanı imzasıyla) doğrulanır.
- Yeniden çalıştırıldığında mevcut kurulumu günceller; profiller ve ayarlar korunur.

Dosya imzalı olmadığı için Windows ilk açılışta "Windows kişisel bilgisayarınızı korudu" uyarısı gösterir; "Ek bilgi → Yine de çalıştır" ile devam edilir. Kaldırma, Windows'un "Uygulamalar" listesinden yapılır; profiller ve ortak bileşenler (OpenVPN vb.) yerinde kalır.

Setup dosyasını üretmek için (Inno Setup 6 gerekir: `winget install JRSoftware.InnoSetup`):

```powershell
scripts\build-setup.ps1              # artifacts\setup\AloneVpn-Setup-<sürüm>.exe
```

### Güncellemeler

Uygulama açılırken (ve açık kaldıkça günde bir kez) GitHub'daki sürümlere bakar. Daha yenisi varsa soldaki menüde "Güncellemeler"in yanında bir işaret belirir ve pencerenin üstünde tek satırlık bir bildirim çıkar. Hiçbir şey kendiliğinden kurulmaz, seçim kullanıcınındır.

"Güncellemeler" sayfası yeni sürümü tanıtır:

- **Neler değişti**: sürümün GitHub'daki açıklaması. Birkaç sürüm geride kalındıysa aradaki sürümlerin hepsi listelenir.
- **Sunucu tarafı**: güncelleme VPN sunucusunda da bir değişiklik gerektiriyorsa ayrı, sarı bir kutuda anlatılır.
- **Güncelle**: setup dosyasını indirir, GitHub'ın o dosya için kaydettiği SHA-256 özetiyle doğrular ve çalıştırır. Kurulum bir kez yönetici onayı ister, servisi yeniler ve uygulamayı yeniden açar; bu sırada VPN bağlantısı kısa süre kesilir.
- **Bu sürümü atla**: o sürüm için işaret ve bildirim gösterilmez, sonraki sürümler yine bildirilir. Sürüm sayfada durmaya devam eder; aynı düğme ("Yeniden hatırlat") kararı geri alır.

Denetim "Ayarlar" sayfasındaki "Yeni sürüm çıktığında haber ver" anahtarıyla tümüyle kapatılabilir; "Güncellemeleri denetle" düğmesi elle bakar. Denetim sırasında GitHub'a yalnızca programın adı ve sürümü gider. Mac'te "Güncelle" sürümün `.pkg` dosyasını indirip aynı şekilde doğrular, macOS'un parola penceresini bir kez gösterir ve paketi pencere açmadan kurar. Linux'ta kurulum dosyası olmadığı için düğme indirme sayfasını açar.

Windows ve Mac ayrı ayrı yayınlanır ve her uygulama yalnızca kendi sisteminin sürümlerine bakar. Windows: etiket `v<sürüm>` (ör. `v0.3.0`), eki `AloneVpn-Setup-<sürüm>.exe`. Mac: etiket `mac-v<sürüm>` (ör. `mac-v0.5.0`), eki `AloneVpn-Setup-<sürüm>.pkg`. Taslak ya da ön sürüm sayılmaz. Açıklama Markdown olarak yazılır; sunucuda yapılması gerekenler `## Sunucu tarafı` başlığı altına konur, uygulama o başlığın altını ayrı gösterir. Böyle bir başlık yoksa sürüm sunucuda değişiklik gerektirmiyor sayılır.

## Masaüstü uygulaması (Windows)

İki program birlikte çalışır:

- **`alonevpn.exe`** arka plan servisi olarak tüneli, proxy'yi ve yönlendirmeyi yönetir. Yönetici onayı yalnızca kurulurken bir kez gerekir.
- **`AloneVpnApp.exe`** pencere uygulamasıdır; yetkisiz çalışır ve servise komut gönderir.

Uygulamada: `.ovpn` profili içe aktarma, kullanıcı adı/parola (Windows DPAPI ile şifreli saklanır, düz metin dosya yok), bağlan/kes, tünele alınacak programları çalışanlar arasından ya da dosyadan seçme ve günlük.

Pencereyi kapatmak uygulamayı kapatmaz: AloneVpn saatin yanındaki simgelerin arasına yerleşir ve bunu ilk kapatışta bir kez bildirir. Simgenin köşesindeki küçük nokta bağlantının durumunu gösterir (yeşil: bağlı, sarı: bağlanıyor ya da yeniden bağlanıyor, noktasız: bağlı değil). Simgeye tıklayınca saatin yanında küçük bir pencere açılır: bağlantının aç/kapa anahtarı, indirme ve yükleme hızı, gecikme, kip seçimi ve "AloneVpn'i aç". Sağ tık menüsünden bağlanıp bağlantıyı kesebilir, "Çıkış" ile uygulamayı tamamen kapatabilir ya da "Pencere kapatılınca arka planda çalış" seçeneğini kapatabilirsin. Pencere kapalıyken bağlantı koparsa, geri gelirse ya da kesilirse saatin yanında birkaç saniyeliğine kısa bir bildirim çıkar. Uygulamadan çıkmak VPN bağlantısını kesmez; tünel servise aittir. Uygulama gizliyken yeniden başlatılırsa ikinci bir kopya açılmaz, mevcut pencere öne gelir. Pencere gizliyken servise saniyede bir yerine beş saniyede bir sorulur. (Bu davranış şimdilik yalnızca Windows'tadır.)

Ana sayfada, durum kartındaki ikili düğme iki kip arasında geçiş yapar: **Seçili uygulamalar** (yalnızca listedeki programlar VPN'i kullanır) ve **Tüm trafik** (bilgisayarın bütün internet trafiği VPN'den geçer). Aynı seçenek saatin yanındaki simgenin menüsünde de vardır. Seçim servis tarafında saklanır, yani sonraki bağlantılarda da geçerlidir; uygulama listesi "Tüm trafik" kipinde yerinde durur ve geri dönünce kullanılır. Bağlıyken kip değiştirilirse bağlantı birkaç saniyeliğine yeniden kurulur.

Ana sayfadaki listede her programın bir anahtarı vardır: kapatılan program listede kalır ama VPN'den geçmez, çöp kutusu simgesi onu listeden siler. "Uygulama ekle" o an çalışan programları simgeleriyle gösterir; çalışmayan bir program adını yazarak ya da dosyasını seçerek eklenir.

"Ayarlar" sayfasında: **Windows açıldığında başlat** (uygulama penceresi açılmadan saatin yanındaki simgelerde başlar; kullanıcıya özeldir, yönetici onayı istemez, istenince kapatılır), **Uygulama açıldığında VPN'e bağlan** (en son bağlandığın sunucuya; ikisi birlikte açıksa bilgisayar açılınca VPN de bağlanır), **Alan adı sorgularını da VPN'den geçir** (Windows, "Seçili uygulamalar" kipi: VPN bağlıyken bilgisayarın bütün alan adı sorguları VPN'den geçer; internet sağlayıcısı bazı siteleri adından engelliyorsa gerekir), pencere kapatılınca arka planda çalışma ve yeni sürüm bildirimi. "Sunucular" sayfasındaki kalem simgesiyle (düzenle) bir sunucunun adı, kullanıcı adı ve parolası değiştirilebilir; adres değiştirilirse ya da "Sunucudan yeniden al" denirse bağlantı bilgileri sunucudan baştan alınır, `.ovpn` ile eklenen sunucu başka bir dosyayla değiştirilebilir. Kayıtlı profilin kendisi (özel anahtar içerebilir) pencereye hiç verilmez.

```powershell
scripts\publish-windows.ps1          # artifacts\app-win-x64 klasörünü üretir
artifacts\app-win-x64\AloneVpnApp.exe
```

İlk açılışta "Servisi kur ve başlat" düğmesi servisi `C:\Program Files\AloneVpn` altına kurar. Elle: yönetici terminalinde `alonevpn service install` / `alonevpn service uninstall`.

Servis, kullanıcının verdiği profili tam yetkiyle çalıştırdığı için profil her kullanımda bir izin listesinden geçirilir: betik çalıştıran (`up`, `down`, `plugin` …), dosya yazan (`log`, `status` …) ve tanınmayan tüm satırlar atılır. Bağlantı OpenVPN'in yönetim arayüzü üzerinden yürütülür; parola hiçbir dosyaya ya da komut satırına yazılmaz.

Komut satırından aynı servisle konuşmak için: `alonevpn ctl status | profiles | import <ad> <dosya> | connect <id> | disconnect | apps | mode all|apps | log`.| log`.

## Windows'ta kullanım (komut satırı)

Gerekenler:

- [OpenVPN topluluk sürümü](https://openvpn.net/community-downloads/): `openvpn.exe` ve TAP-Windows6 sürücüsü. (OpenVPN Connect yetmez; içinde `openvpn.exe` yok.)
- Program seçmek için [Windows Packet Filter](https://github.com/wiresock/ndisapi/releases) sürücüsü ve [ProxiFyre](https://github.com/wiresock/proxifyre/releases). Bunlar olmadan yalnızca SOCKS5 proxy çalışır.

`C:\ProgramData\AloneVpn\config.json`:

```jsonc
{
  "profile": "C:\\yol\\sunucu.ovpn",
  "authFile": null,                 // isteğe bağlı: 1. satır kullanıcı adı, 2. satır parola
  "windows": {
    "apps": ["Discord.exe"],        // trafiği tünelden geçecek programlar
    "socksPort": 1080,
    "dns": [],                      // boşsa 1.1.1.1, 1.0.0.1 (tünel üzerinden)
    "dnsThroughTunnel": false       // true: makinenin tüm DNS sorguları tünelden gider
  }
}
```

Yönetici olarak açılmış bir terminalde:

```powershell
alonevpn up
```

`alonevpn status` durumu gösterir; kapatmak için o pencerede Ctrl+C ya da başka bir yönetici terminalinde `alonevpn down`.

### Nasıl çalışır (Windows)

Windows'ta bir programı tek bir ağ arayüzüne bağlamanın yerleşik yolu yok, bu yüzden üç parça birlikte çalışır:

1. **OpenVPN** tüneli sistemin rotasına ve DNS'ine dokunmadan açar (`--route-nopull`). VPN bağdaştırıcısına yalnızca çok yüksek metrikli bir varsayılan rota eklenir: normal trafik onu hiç seçmez.
2. **AloneVpn'in SOCKS5 proxy'si** `127.0.0.1:1080`'de dinler ve giden her bağlantıyı tünelin adresine bağlar. Tünel düşerse o adres yok olur ve bağlantılar normal hatta dönmek yerine başarısız olur.
3. **ProxiFyre**, `windows.apps` içindeki programların TCP ve UDP paketlerini yakalayıp bu proxy'ye yönlendirir. AloneVpn ayar dosyasını kendisi yazar, `up` sırasında servisi başlatır, kapanırken durdurur.

Proxy ayarı olan programlar (tarayıcı, Telegram vb.) ProxiFyre olmadan da doğrudan `socks5://127.0.0.1:1080` adresini kullanabilir.

**"Tüm trafik" kipinde** bu parçalara gerek kalmaz; OpenVPN bütün makineyi tünele alacak şekilde başlatılır:

- Varsayılan rota tünele çevrilir (`redirect-gateway def1`); VPN sunucusunun kendisine giden yol normal hatta kalır. Yerel ağdaki cihazlara (yazıcı, NAS) erişim sürer.
- **DNS sızıntısı kapatılır:** tünel bağdaştırıcısına kendi DNS sunucuları verilir (`windows.dns`, boşsa 1.1.1.1 ve 1.0.0.1) ve diğer bağdaştırıcılar üzerinden DNS sorgusu engellenir (`block-outside-dns`).
- **IPv6 sızıntısı kapatılır:** tünel yalnızca IPv4 taşıdığı için IPv6 trafiği tünel bağdaştırıcısına yönlendirilip orada reddedilir; programlar IPv4'e döner.
- Hangi kipte olursa olsun rotaya ve DNS'e sunucu karar vermez (`--route-nopull` her iki kipte de açıktır); bunları AloneVpn kendisi verir.
- ProxiFyre bu kipte durdurulur; SOCKS5 proxy açık kalır.

### Bilinen sınırlar (Windows)

- Tünel yalnızca IPv4 taşır; seçili programların IPv6 trafiği engellenir (program IPv4'e döner).
- DNS programa göre ayrılamaz: ya normal hattan gider (varsayılan) ya da "Ayarlar"daki "Alan adı sorgularını da VPN'den geçir" ile (komut satırında `dnsThroughTunnel`) tüm makine için tünelden.
- Bağlantı, sen kesene kadar sürer. Hat koparsa OpenVPN kendisi yeniden bağlanır; OpenVPN'in kendisi kapanırsa servis onu yeniden başlatır (2, 5, 10, 20, sonra 30 saniye arayla). "Seçili uygulamalar" kipinde bu sırada listedeki programlar normal bağlantıya düşmez, VPN geri gelene kadar bağlantısız kalır (Windows). Yalnızca sunucu parolayı reddederse bağlantı kendiliğinden sona erer; o zaman listedeki programlar normal bağlantıyı kullanır.
- İlk bağlanma denemesi 60 saniye içinde sonuç vermezse bir hata ile sona erer.
- Windows Packet Filter kişisel kullanım için ücretsizdir; ticari dağıtım ayrı lisans ister.
- WinDivert bilinçli olarak kullanılmadı: Windows Defender paketi `Misleading:Win32/Malgent!AMTB` olarak silip engelliyor.
- "Tüm trafik" kipinde **kesinti koruması (kill switch) yoktur**: VPN bağlantısı koparsa (ya da OpenVPN yeniden başlatılırken) bağlantı geri gelene kadar trafik normal hattan gider. Kip değiştirirken bağlantının yeniden kurulduğu birkaç saniye için de aynısı geçerlidir.
- "Tüm trafik" kipi Windows ve macOS'tadır; Linux'ta anahtar görünmez.

### Güvenlik güncellemeleri

Programlar .NET çalışma ortamını kendi içlerinde taşır; bu yüzden Windows Update onu yamalamaz. Bir .NET güvenlik düzeltmesi kullanıcılara ancak o düzeltmeyle derlenmiş yeni bir AloneVpn sürümüyle ulaşır. Paketlenecek sürüm `Directory.Build.props` içinde yazılıdır ve `scripts\build-setup.ps1`, Microsoft daha yeni bir yama yayınlamışsa setup üretmeyi reddeder. Yeni bir .NET yaması çıktığında: sürümü o dosyada güncelle, testleri çalıştır, yeni AloneVpn sürümü yayınla.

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
2. **Windows'ta gerçek sunucu ve Discord testi**, sonra kurulum betiği (üç bileşeni tek adımda kuran).
3. **Arayüz.** Uygulama listesini düzenlemek ve bağlan/kes için küçük bir pencere.
