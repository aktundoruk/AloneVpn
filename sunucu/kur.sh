#!/usr/bin/env bash
# Sets up an OpenVPN Community server that AloneVpn can add with
# "address, username, password" (Ubuntu 26.04 / Debian 13).
#
#   sudo ./kur.sh <public address>     e.g. sudo ./kur.sh 203.0.113.10
#
# The address (IP or DNS name) is stored in /etc/default/vpn-kullanici; later
# runs may leave it out. Running the script again is safe: existing keys,
# certificates, users and passwords are kept, files of the kit are refreshed,
# and services are restarted only when something they read has changed.
# DIS_ARAYUZ=<interface> overrides the detected outgoing network interface.
set -euo pipefail
umask 022

KIT=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
ERSA=/etc/openvpn/easy-rsa
SRV=/etc/openvpn/server
LIB=/usr/local/lib/vpn
TLS=/etc/vpn-profil
AYAR=/etc/default/vpn-kullanici
UFW_KURALLAR=/etc/ufw/before.rules
UFW_KANCA=/etc/ufw/after.init
KANCA_IMI="# vpn-nat: AloneVpn sunucu kiti"
# Older versions put NAT in before.rules between these lines; this run removes that block.
NAT_BASLA="# BEGIN vpn-nat (AloneVpn sunucu kiti)"
NAT_BITIR="# END vpn-nat"
VPN_AGI=10.8.0.0/16   # udp.conf: 10.8.0.0/24, tcp.conf: 10.8.1.0/24

adim() { printf '\n== %s\n' "$*"; }
hata() { echo "hata: $*" >&2; exit 1; }

[[ $EUID -eq 0 ]] || hata "root olarak çalıştır: sudo $0 <sunucu adresi>"
for f in ortak.conf udp.conf tcp.conf vpnparola.py parola-dogrula profil-servisi.py vpn-profil.service vpn-kullanici; do
  [[ -r $KIT/$f ]] || hata "$KIT/$f yok; betiği sunucu/ klasörünün içinden çalıştır"
done

# --- settings --------------------------------------------------------------

ESKI_ADRES= ESKI_ARAYUZ=
if [[ -r $AYAR ]]; then
  ESKI_ADRES=$(sed -n 's/^SUNUCU_ADRESI=//p' "$AYAR" | tail -n 1)
  ESKI_ARAYUZ=$(sed -n 's/^DIS_ARAYUZ=//p' "$AYAR" | tail -n 1)
fi
ADRES=${1:-$ESKI_ADRES}
[[ -n $ADRES ]] || hata "sunucunun dış adresini ver: sudo $0 203.0.113.10 (ya da vpn.ornek.com)"
[[ $ADRES =~ ^[A-Za-z0-9][A-Za-z0-9.:-]*$ ]] || hata "geçersiz adres: $ADRES"

ARAYUZ=${DIS_ARAYUZ:-$ESKI_ARAYUZ}
if [[ -z $ARAYUZ ]]; then
  ARAYUZ=$(ip -o -4 route show to default | awk '{for (i = 1; i < NF; i++) if ($i == "dev") { print $(i + 1); exit }}')
fi
[[ -n $ARAYUZ ]] || hata "internete çıkan ağ arayüzü bulunamadı; DIS_ARAYUZ=<arayüz> ile ver"
[[ $ARAYUZ =~ ^[A-Za-z0-9_.@-]+$ ]] || hata "geçersiz arayüz adı: $ARAYUZ"
ip link show dev "$ARAYUZ" >/dev/null 2>&1 || hata "'$ARAYUZ' adında bir ağ arayüzü yok"

if [[ -r /etc/os-release ]]; then
  # shellcheck source=/dev/null
  . /etc/os-release
  case "${ID:-}:${VERSION_ID:-}" in
    ubuntu:26.04|debian:13) ;;
    *) echo "uyarı: bu betik Ubuntu 26.04 ve Debian 13 için yazıldı (bu sistem: ${PRETTY_NAME:-bilinmiyor})" >&2 ;;
  esac
fi

echo "Sunucu adresi: $ADRES"
echo "Dış arayüz:    $ARAYUZ"

# Copies a file only when its content differs; returns 0 if it changed.
kopyala() {
  local kaynak=$1 hedef=$2 kip=$3
  if [[ -e $hedef ]] && cmp -s "$kaynak" "$hedef"; then
    chmod "$kip" "$hedef"
    return 1
  fi
  # Called in && / || lists, where set -e does not apply: fail loudly by hand.
  install -m "$kip" "$kaynak" "$hedef.yeni" || hata "$hedef yazılamadı"
  mv "$hedef.yeni" "$hedef" || hata "$hedef yazılamadı"
  return 0
}
OVPN_DEGISTI=0 PROFIL_DEGISTI=0

# --- packages --------------------------------------------------------------

adim "Paketler"
export DEBIAN_FRONTEND=noninteractive
apt-get update -q
apt-get install -y -q openvpn easy-rsa openssl python3 socat ufw iproute2
openvpn --version | head -n 1

# Something else on TCP 443 would keep the TCP server from starting.
if ss -Hltnp 'sport = :443' | grep -v '"openvpn"' | grep -q .; then
  ss -Hltnp 'sport = :443' >&2
  hata "TCP 443'ü başka bir program kullanıyor; OpenVPN'in TCP sunucusu ve profil servisi bu portu ister"
fi

# --- accounts --------------------------------------------------------------

adim "Grup ve kullanıcı"
# vpnauth may read the password file: OpenVPN (after dropping root) and the profile service.
getent group vpnauth >/dev/null || groupadd --system vpnauth
if ! id vpnprofil >/dev/null 2>&1; then
  useradd --system --user-group --no-create-home --home-dir /nonexistent \
    --shell /usr/sbin/nologin vpnprofil
fi
usermod -a -G vpnauth vpnprofil
id vpnprofil

# --- certificate authority ---------------------------------------------------

adim "Sertifika yetkilisi (easy-rsa, EC secp384r1)"
if [[ ! -e $ERSA ]]; then
  make-cadir "$ERSA"
fi
[[ -x $ERSA/easyrsa ]] || hata "$ERSA var ama içinde easyrsa yok; elle bak (bu betik onu silmez)"
chmod 700 "$ERSA"
cat > "$ERSA/vars" <<'V'
set_var EASYRSA_ALGO      ec
set_var EASYRSA_CURVE     secp384r1
set_var EASYRSA_DIGEST    "sha384"
set_var EASYRSA_CA_EXPIRE 3650
set_var EASYRSA_CERT_EXPIRE 1825
set_var EASYRSA_CRL_DAYS  3650
set_var EASYRSA_BATCH     1
V
(
  cd "$ERSA"
  [[ -d pki ]] || ./easyrsa init-pki
  [[ -s pki/ca.crt ]] || EASYRSA_REQ_CN="VPN CA" ./easyrsa build-ca nopass
  [[ -s pki/issued/sunucu.crt ]] || ./easyrsa build-server-full sunucu nopass
  [[ -s pki/crl.pem ]] || ./easyrsa gen-crl
) >/dev/null
install -d -m 700 "$ERSA/pki/tc2"

install -d -m 755 "$SRV"
kopyala "$ERSA/pki/ca.crt"              "$SRV/ca.crt"      644 && OVPN_DEGISTI=1
kopyala "$ERSA/pki/issued/sunucu.crt"   "$SRV/sunucu.crt"  644 && OVPN_DEGISTI=1
kopyala "$ERSA/pki/private/sunucu.key"  "$SRV/sunucu.key"  600 && OVPN_DEGISTI=1
kopyala "$ERSA/pki/crl.pem"             "$SRV/crl.pem"     644 || true   # read on every connection
if [[ ! -s $SRV/tc2-sunucu.key ]]; then
  (umask 077; openvpn --genkey tls-crypt-v2-server "$SRV/tc2-sunucu.key")
  OVPN_DEGISTI=1
fi
chmod 600 "$SRV/tc2-sunucu.key"
openssl x509 -in "$SRV/ca.crt" -noout -subject

# --- the kit's files ---------------------------------------------------------

adim "Ayar dosyaları ve betikler"
install -d -m 755 "$LIB"
kopyala "$KIT/ortak.conf"         "$SRV/ortak.conf"         644 && OVPN_DEGISTI=1
kopyala "$KIT/udp.conf"           "$SRV/udp.conf"           644 && OVPN_DEGISTI=1
kopyala "$KIT/tcp.conf"           "$SRV/tcp.conf"           644 && OVPN_DEGISTI=1
kopyala "$KIT/parola-dogrula"     "$LIB/parola-dogrula"     755 || true
kopyala "$KIT/vpnparola.py"       "$LIB/vpnparola.py"       644 && PROFIL_DEGISTI=1
kopyala "$KIT/profil-servisi.py"  "$LIB/profil-servisi.py"  644 && PROFIL_DEGISTI=1
kopyala "$KIT/vpn-kullanici"      /usr/local/sbin/vpn-kullanici 755 || true
if kopyala "$KIT/vpn-profil.service" /etc/systemd/system/vpn-profil.service 644; then
  PROFIL_DEGISTI=1
  systemctl daemon-reload
fi

# Password file: readable by OpenVPN's verify script and the profile service only.
[[ -e $SRV/kullanicilar ]] || install -m 640 /dev/null "$SRV/kullanicilar"
chown root:vpnauth "$SRV/kullanicilar"; chmod 640 "$SRV/kullanicilar"
install -d -m 750 -o root -g vpnprofil "$SRV/profiller"

printf '# Written by kur.sh (AloneVpn sunucu kiti); read by vpn-kullanici.\nSUNUCU_ADRESI=%s\nDIS_ARAYUZ=%s\n' \
  "$ADRES" "$ARAYUZ" > "$AYAR.yeni"
chmod 644 "$AYAR.yeni"; mv "$AYAR.yeni" "$AYAR"

# --- TLS certificate of the profile service ----------------------------------

adim "Profil servisinin TLS sertifikası"
# Self-signed for the server's address; AloneVpn shows its fingerprint once and asks.
if [[ $ADRES =~ ^[0-9.]+$ || $ADRES == *:* ]]; then SAN="IP:$ADRES"; DENETIM=(-checkip "$ADRES")
else SAN="DNS:$ADRES"; DENETIM=(-checkhost "$ADRES"); fi
install -d -m 750 -o root -g vpnprofil "$TLS"
if [[ ! -s $TLS/tls.crt || ! -s $TLS/tls.key ]] \
   || ! openssl x509 -in "$TLS/tls.crt" -noout "${DENETIM[@]}" 2>/dev/null | grep -q ' does match'; then
  (umask 077
   openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes -days 3650 \
     -subj "/CN=$ADRES" -addext "subjectAltName=$SAN" \
     -keyout "$TLS/tls.key.yeni" -out "$TLS/tls.crt.yeni" 2>/dev/null)
  chown root:vpnprofil "$TLS/tls.key.yeni"; chmod 640 "$TLS/tls.key.yeni"; chmod 644 "$TLS/tls.crt.yeni"
  mv "$TLS/tls.key.yeni" "$TLS/tls.key"; mv "$TLS/tls.crt.yeni" "$TLS/tls.crt"
  PROFIL_DEGISTI=1
  echo "yeni sertifika üretildi ($SAN)"
fi
openssl x509 -in "$TLS/tls.crt" -noout -fingerprint -sha256

# Profiles carry the address: rewrite them when it changed.
if [[ -n $ESKI_ADRES && $ESKI_ADRES != "$ADRES" ]]; then
  /usr/local/sbin/vpn-kullanici yenile
fi

# --- forwarding, firewall, NAT -----------------------------------------------

adim "IP yönlendirme"
echo 'net.ipv4.ip_forward=1' > /etc/sysctl.d/90-vpn.conf
sysctl -q -p /etc/sysctl.d/90-vpn.conf
sysctl net.ipv4.ip_forward

adim "Güvenlik duvarı (ufw) ve NAT"
# NAT lives in ufw's after.init hook. ufw runs it at boot, on "ufw enable" and on
# every "ufw reload", and it adds the rule only when it is missing. A *nat section
# in before.rules (what older versions wrote) is loaded with --noflush, so every
# reload added the rule once more.
YENI_KURAL="POSTROUTING -s $VPN_AGI -o $ARAYUZ -j MASQUERADE"

# Deletes copies of a nat rule until <keep> are left.
nat_azalt() {
  local kural=$1 birak=$2
  while (( $(iptables -t nat -S POSTROUTING | grep -cxF -- "-A $kural" || true) > birak )); do
    # shellcheck disable=SC2086  # the rule is split into iptables arguments on purpose
    iptables -t nat -D $kural
  done
}

# The hook must be ours or ufw's unused stock file; an executable one is someone's own.
if [[ -e $UFW_KANCA ]] && ! grep -qxF "$KANCA_IMI" "$UFW_KANCA"; then
  [[ ! -x $UFW_KANCA ]] || \
    hata "$UFW_KANCA başka bir iş için kullanılıyor; NAT için içine şunu ekle: iptables -t nat -C $YENI_KURAL || iptables -t nat -A $YENI_KURAL"
  [[ -e $UFW_KANCA.vpn-yedek ]] || cp -p "$UFW_KANCA" "$UFW_KANCA.vpn-yedek"
fi

# Rules an earlier run installed, to be removed once the new hook is in place.
eski_kurallar=()
if [[ -e $UFW_KANCA ]] && grep -qxF "$KANCA_IMI" "$UFW_KANCA"; then
  eski_kurallar+=("$(sed -n 's/^KURAL="\(.*\)"$/\1/p' "$UFW_KANCA")")
fi
if grep -qxF "$NAT_BASLA" "$UFW_KURALLAR"; then
  while IFS= read -r k; do eski_kurallar+=("$k"); done < <(
    awk -v b="$NAT_BASLA" -v e="$NAT_BITIR" '$0 == b {ic = 1; next} $0 == e {ic = 0} ic && /^-A POSTROUTING / {sub(/^-A /, ""); print}' "$UFW_KURALLAR")
  [[ -e $UFW_KURALLAR.vpn-yedek ]] || cp -p "$UFW_KURALLAR" "$UFW_KURALLAR.vpn-yedek"
  gecici=$(mktemp)
  awk -v b="$NAT_BASLA" -v e="$NAT_BITIR" '$0 == b {skip = 1} !skip {print} $0 == e {skip = 0}' "$UFW_KURALLAR" > "$gecici"
  install -m 640 "$gecici" "$UFW_KURALLAR"
  rm -f "$gecici"
  echo "eski NAT bloğu $UFW_KURALLAR içinden kaldırıldı"
fi

gecici=$(mktemp)
cat > "$gecici" <<KANCA
#!/bin/sh
$KANCA_IMI
# ufw runs this after loading its rules: at boot, on "ufw enable" and on every
# "ufw reload". Written by kur.sh, which overwrites changes made here.
PATH=/usr/sbin:/usr/bin:/sbin:/bin
KURAL="$YENI_KURAL"

case "\$1" in
start)
    # VPN clients reach the internet with the server's address. Added only when missing.
    iptables -t nat -C \$KURAL 2>/dev/null || iptables -t nat -A \$KURAL
    ;;
stop|flush-all)
    # Left in place: harmless without traffic, and VPN clients keep working while ufw is off.
    ;;
status)
    if iptables -t nat -C \$KURAL 2>/dev/null; then echo "vpn-nat: \$KURAL"; else echo "vpn-nat: kural yok"; fi
    ;;
*)
    echo "Usage: after.init {start|stop|flush-all|status}"
    ;;
esac
KANCA
if ! cmp -s "$gecici" "$UFW_KANCA" 2>/dev/null; then
  install -m 750 "$gecici" "$UFW_KANCA"
fi
rm -f "$gecici"
chmod 750 "$UFW_KANCA"

# Put the new rule in first, then take away the old ones and any duplicates.
"$UFW_KANCA" start
for k in "${eski_kurallar[@]}"; do
  if [[ -n $k && $k != "$YENI_KURAL" ]]; then nat_azalt "$k" 0; fi
done
nat_azalt "$YENI_KURAL" 1

# SSH first, so that enabling ufw never locks out the session running this.
ssh_portlari=$(sshd -T 2>/dev/null | awk '$1 == "port" {print $2}' | sort -u)
for p in ${ssh_portlari:-22}; do
  ufw allow "$p/tcp" comment 'SSH' >/dev/null
done
ufw allow 1194/udp comment 'OpenVPN UDP' >/dev/null
ufw allow 443/tcp comment 'OpenVPN TCP + profil servisi' >/dev/null
ufw route allow in on tun0 out on "$ARAYUZ" comment 'VPN UDP -> internet' >/dev/null
ufw route allow in on tun1 out on "$ARAYUZ" comment 'VPN TCP -> internet' >/dev/null
if ufw status | grep -q '^Status: active'; then
  ufw reload >/dev/null
else
  ufw --force enable >/dev/null
fi
ufw status verbose
iptables -t nat -S POSTROUTING
(( $(iptables -t nat -S POSTROUTING | grep -cxF -- "-A $YENI_KURAL" || true) == 1 )) || hata "NAT kuralı bir kez bulunmalıydı"

# --- services ----------------------------------------------------------------

adim "Servisler"
servis() {   # servis <unit> <changed?>
  if ! systemctl is-active -q "$1"; then
    systemctl enable --now "$1"
  else
    systemctl enable -q "$1"
    [[ $2 == 1 ]] && systemctl restart "$1"
  fi
  return 0
}
servis openvpn-server@udp "$OVPN_DEGISTI"
servis openvpn-server@tcp "$OVPN_DEGISTI"
servis vpn-profil "$PROFIL_DEGISTI"
sleep 2
hepsi=0
for u in openvpn-server@udp openvpn-server@tcp vpn-profil; do
  if systemctl is-active -q "$u"; then
    echo "  $u: çalışıyor"
  else
    echo "  $u: ÇALIŞMIYOR (journalctl -u $u)"; hepsi=1
  fi
done
journalctl -u openvpn-server@udp -b --no-pager 2>/dev/null | grep -m 1 -i 'dco' || true
[[ $hepsi -eq 0 ]] || hata "bir servis başlamadı"

cat <<SON

Kurulum tamam. Bir kullanıcı ekle:

    sudo vpn-kullanici ekle <ad>

Sonra AloneVpn'de: Sunucular > Sunucu ekle > adres: $ADRES, kullanıcı adı ve parola.
İlk seferde uygulama yukarıdaki SHA-256 parmak izini gösterip onay ister.
SON
