"""VPN passwords, shared by parola-dogrula, profil-servisi.py and vpn-kullanici.

The password file (/etc/openvpn/server/kullanicilar) holds one user per line:
    name:scrypt:N:r:p:salt_b64:hash_b64
"""
import base64
import hashlib
import hmac
import os
import re
import sys

DOSYA = "/etc/openvpn/server/kullanicilar"
AD_KALIBI = re.compile(r"[a-z0-9][a-z0-9._-]{0,31}")
N, R, P = 2**14, 8, 1
_SAHTE = "x:scrypt:16384:8:1:" + base64.b64encode(b"\0" * 16).decode() + ":" + base64.b64encode(b"\0" * 32).decode()


def gecerli_ad(ad: str) -> bool:
    return bool(AD_KALIBI.fullmatch(ad))


def ozet_uret(parola: str) -> str:
    tuz = os.urandom(16)
    ozet = hashlib.scrypt(parola.encode("utf-8"), salt=tuz, n=N, r=R, p=P, dklen=32)
    return f"scrypt:{N}:{R}:{P}:{base64.b64encode(tuz).decode()}:{base64.b64encode(ozet).decode()}"


def _satirlar():
    try:
        with open(DOSYA, encoding="utf-8") as f:
            return [s.rstrip("\n") for s in f if s.strip()]
    except FileNotFoundError:
        return []


def kayit(ad: str):
    for s in _satirlar():
        if s.split(":", 1)[0] == ad:
            return s
    return None


def denetle(ad: str, parola: str) -> bool:
    """True if the name and password are right. Takes as long when the user does not exist."""
    if not gecerli_ad(ad) or len(parola) > 1024:
        return False
    s = kayit(ad)
    bulundu = s is not None
    parcalar = (s if bulundu else _SAHTE).split(":")
    try:
        _, tur, n, r, p, tuz, ozet = parcalar
        hesap = hashlib.scrypt(parola.encode("utf-8"), salt=base64.b64decode(tuz),
                               n=int(n), r=int(r), p=int(p), dklen=32)
    except (ValueError, TypeError):
        return False
    return bulundu and tur == "scrypt" and hmac.compare_digest(hesap, base64.b64decode(ozet))


def _yaz(satirlar):
    gecici = DOSYA + ".yeni"
    fd = os.open(gecici, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o640)
    with os.fdopen(fd, "w", encoding="utf-8") as f:
        f.write("".join(s + "\n" for s in satirlar))
    try:
        st = os.stat(DOSYA)
        os.chown(gecici, st.st_uid, st.st_gid)
        os.chmod(gecici, st.st_mode & 0o777)
    except FileNotFoundError:
        pass
    os.replace(gecici, DOSYA)


def ayarla(ad: str, parola: str):
    satir = f"{ad}:{ozet_uret(parola)}"
    satirlar = [s for s in _satirlar() if s.split(":", 1)[0] != ad] + [satir]
    _yaz(satirlar)


def sil(ad: str):
    _yaz([s for s in _satirlar() if s.split(":", 1)[0] != ad])


if __name__ == "__main__":
    # For vpn-kullanici: vpnparola.py ayarla <name> (password on stdin) | sil <name> | var <name>
    komut, ad = sys.argv[1], sys.argv[2]
    if not gecerli_ad(ad):
        sys.exit("geçersiz ad")
    if komut == "ayarla":
        parola = sys.stdin.readline().rstrip("\n")
        if len(parola) < 8:
            sys.exit("parola en az 8 karakter olmalı")
        ayarla(ad, parola)
    elif komut == "sil":
        sil(ad)
    elif komut == "var":
        sys.exit(0 if kayit(ad) else 1)
    else:
        sys.exit("bilinmeyen komut")
