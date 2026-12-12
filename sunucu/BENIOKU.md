# Sunucu kiti: OpenVPN Community + AloneVpn

Ücretsiz, açık kaynak OpenVPN (topluluk sürümü) ile bir VPN sunucusu kurar ve AloneVpn'in "sunucu adresi, kullanıcı adı, parola" ile sunucu eklemesini bu sunucuda da çalıştırır. Access Server gerekmez; bağlantı sayısında lisans sınırı yoktur.

AloneVpn bu yolla sunucu eklerken Access Server'a özgü bir istek gönderir: `https://ADRES/rest/GetUserlogin`, Basic auth ile kullanıcı adı ve parola. Kitteki küçük profil servisi bu isteği taklit eder; parola doğruysa kullanıcının `.ovpn` profilini verir.

## Kurulum

Gerekenler: dış IP adresi olan bir sanal sunucu, **Ubuntu 26.04** ya da **Debian 13**, root yetkisi. TCP 443'ü başka bir program (web sunucusu gibi) kullanmamalı.

```sh
git clone https://github.com/aktundoruk/AloneVpn
cd AloneVpn/sunucu
sudo ./kur.sh 203.0.113.10          # sunucunun dış IP adresi ya da alan adı
sudo vpn-kullanici ekle ayse        # parolayı sorar
```

Sonra AloneVpn'de: Sunucular → "Sunucu ekle…" → adres `203.0.113.10`, kullanıcı adı `ayse` ve parola. Profil servisinin sertifikası kendinden imzalı olduğu için uygulama ilk seferde parmak izini gösterip onay ister; `kur.sh` aynı parmak izini kurulumun sonunda yazar, karşılaştırabilirsin.

`kur.sh` şunları yapar:

- `openvpn`, `easy-rsa`, `openssl`, `python3`, `socat`, `ufw` paketlerini kurar;
- `/etc/openvpn/easy-rsa` altında bir sertifika yetkilisi (EC secp384r1), sunucu sertifikası ve tls-crypt-v2 sunucu anahtarı oluşturur;
- `vpnauth` grubunu ve `vpnprofil` sistem kullanıcısını açar;
- aşağıdaki dosyaları yerlerine koyar, adresi ve dış ağ arayüzünü `/etc/default/vpn-kullanici` içine yazar;
- profil servisi için o adrese kendinden imzalı bir TLS sertifikası üretir;
- IP yönlendirmeyi açar, ufw'de SSH, UDP 1194 ve TCP 443'e izin verir. VPN ağından internete NAT kuralını ufw'nin `/etc/ufw/after.init` kancasına yazar: ufw bu kancayı açılışta ve her `ufw reload`'da çalıştırır, kanca da kuralı yalnızca yoksa ekler. Kancanın ufw ile gelen boş hâli ilk çalıştırmada `after.init.vpn-yedek` olarak saklanır. Kancayı zaten başka bir iş için kullanıyorsan betik ona dokunmaz, ne ekleyeceğini yazıp durur;
- `openvpn-server@udp`, `openvpn-server@tcp` ve `vpn-profil` servislerini açar.

Betiği yeniden çalıştırmak güvenlidir: anahtarlar, sertifikalar, kullanıcılar ve parolalar korunur; kitin dosyaları güncellenir; servisler yalnızca okudukları bir şey değiştiyse yeniden başlar. Kitin eski bir sürümüyle kurulmuş bir sunucuda betik, eski sürümün `/etc/ufw/before.rules` başına eklediği NAT bloğunu kaldırır ve `ufw reload`'larla çoğalmış NAT kurallarını teke indirir. Adres değiştiyse (`sudo ./kur.sh yeni.adres`) TLS sertifikası yeniden üretilir ve bütün profiller yeni adresle yazılır; kullanıcılar sunucuyu AloneVpn'de yeniden eklemelidir. Dış arayüz otomatik bulunur; gerekirse `sudo DIS_ARAYUZ=eth0 ./kur.sh ...` ile verilir.

`ortak.conf`, `udp.conf` ve `tcp.conf` kitin dosyalarıdır: sunucuda elle değiştirirsen `kur.sh` bir sonraki çalıştırmada üzerine yazar. Kalıcı bir değişikliği buradaki dosyada yap.

## Kullanıcılar

```sh
sudo vpn-kullanici ekle <ad>         # sertifika + parola + profil
sudo vpn-kullanici parola <ad>       # parolayı değiştirir
sudo vpn-kullanici sil <ad>          # sertifikayı iptal eder, bağlıysa bağlantıyı keser
sudo vpn-kullanici liste             # kullanıcılar ve şu an bağlı olanlar
sudo vpn-kullanici profil <ad> > <ad>.ovpn   # başka uygulamalar için profil
sudo vpn-kullanici yenile            # bütün profilleri yeniden yazar
```

## Nasıl çalışır

- **UDP 1194** ana bağlantı (`10.8.0.0/24`), **TCP 443** UDP'nin engellendiği ağlar için yedek (`10.8.1.0/24`). Profil önce UDP'yi, 10 saniyede bağlanamazsa TCP'yi dener.
- Giriş için üçü birden gerekir: kullanıcıya özel sertifika, kullanıcıya özel tls-crypt-v2 anahtarı ve parola. Parolalar scrypt ile özetlenip `/etc/openvpn/server/kullanicilar` dosyasında tutulur; kullanıcı adı sertifikanın adıyla aynı olmalıdır.
- TCP 443'e gelen ve OpenVPN olmayan trafiği OpenVPN'in `port-share` özelliği `127.0.0.1:8443`'teki profil servisine aktarır. Servis yalnızca `GET /rest/GetUserlogin` isteğine yanıt verir. Bir ad için 15 dakikada 5 yanlış paroladan sonra o ad 15 dakika kilitlenir.
- Sunucu istemcilere bütün trafiği tünelden geçirmelerini söyler (`redirect-gateway`). AloneVpn bunu yok sayar, hangi programların tünele gireceğine kendisi karar verir; diğer OpenVPN uygulamaları bu ayara uyar.
- OpenVPN 2.6 ve sonrası, çekirdekte destek varsa veri kanalını çekirdekte işler (DCO). Ubuntu 26.04'ün çekirdeğinde bu destek hazır gelir. Debian 13'te isteğe bağlı olarak `openvpn-dco-dkms` paketi kurulabilir; kurulmazsa OpenVPN olağan yoldan çalışır.

## Dosyalar

| Dosya | Sunucudaki yeri |
|---|---|
| `ortak.conf`, `udp.conf`, `tcp.conf` | `/etc/openvpn/server/` |
| `vpnparola.py`, `parola-dogrula`, `profil-servisi.py` | `/usr/local/lib/vpn/` |
| `vpn-kullanici` | `/usr/local/sbin/vpn-kullanici` |
| `vpn-profil.service` | `/etc/systemd/system/` |
| (kur.sh yazar) adres ve dış arayüz | `/etc/default/vpn-kullanici` |
| (kur.sh üretir) profil servisinin TLS sertifikası | `/etc/vpn-profil/` |
| (vpn-kullanici yazar) kullanıcı profilleri | `/etc/openvpn/server/profiller/` |

## Ne kadar denendi

Bu dosyalar elle kurulmuş gerçek bir Ubuntu 26.04 sunucusundan (OpenVPN 2.7, DCO açık) alındı. O sunucuda curl ile profil isteği, OpenVPN 2.7 Linux istemcisiyle bağlantı ve Windows'ta AloneVpn ile "Sunucu ekle" yoluyla ekleme ve bağlantı denendi; hepsi çalıştı. `kur.sh` ise o kurulumun adımlarından yazıldı ve **henüz sıfırdan bir sunucuda çalıştırılmadı**; ilk kurulumda çıktısını dikkatle izle. Debian 13 de denenmedi.
