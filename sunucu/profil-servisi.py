#!/usr/bin/python3 -I
"""Profile service for AloneVpn.

Imitates OpenVPN Access Server's "GET /rest/GetUserlogin": when the username
and password sent with Basic auth are right, it returns that user's .ovpn
profile. It listens on 127.0.0.1:8443 only; OpenVPN's port-share hands it the
traffic arriving on TCP 443 that is not OpenVPN.
"""
import base64
import ssl
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

sys.path.insert(0, "/usr/local/lib/vpn")
import vpnparola  # noqa: E402

ADRES = ("127.0.0.1", 8443)
PROFILLER = "/etc/openvpn/server/profiller"
TLS_SERTIFIKA = "/etc/vpn-profil/tls.crt"
TLS_ANAHTAR = "/etc/vpn-profil/tls.key"

# Against guessing: 5 wrong passwords for a name within 15 minutes lock it for 15 minutes.
# Also one password check at a time for everyone, and a 1 second pause after each failure.
PENCERE, SINIR = 15 * 60, 5
_hatalar: dict[str, list[float]] = {}
_kilit = threading.Lock()
_denetim = threading.Semaphore(1)


def _kilitli(ad: str) -> bool:
    simdi = time.monotonic()
    with _kilit:
        liste = [t for t in _hatalar.get(ad, []) if simdi - t < PENCERE]
        _hatalar[ad] = liste
        if len(_hatalar) > 10000:  # keep memory bounded
            _hatalar.clear()
        return len(liste) >= SINIR


def _hata_kaydet(ad: str):
    with _kilit:
        _hatalar.setdefault(ad, []).append(time.monotonic())


def _hata_xml(tur: str, mesaj: str) -> bytes:
    return (f"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Error><Type>{tur}</Type>"
            f"<Synopsis>{mesaj}</Synopsis><Message>{mesaj}</Message></Error>\n").encode()


class Isleyici(BaseHTTPRequestHandler):
    server_version = "vpn-profil"
    sys_version = ""
    timeout = 20

    def log_message(self, bicim, *args):
        sys.stderr.write((bicim % args) + "\n")

    def _yanit(self, kod: int, govde: bytes, tur="text/xml; charset=utf-8", ek=None):
        self.send_response(kod)
        self.send_header("Content-Type", tur)
        self.send_header("Content-Length", str(len(govde)))
        self.send_header("Cache-Control", "no-store")
        for k, v in (ek or {}).items():
            self.send_header(k, v)
        self.end_headers()
        self.wfile.write(govde)

    def do_GET(self):
        if self.path.split("?", 1)[0] != "/rest/GetUserlogin":
            return self._yanit(404, _hata_xml("Not Found", "Not Found"))

        yetki = self.headers.get("Authorization", "")
        try:
            tur, deger = yetki.split(" ", 1)
            assert tur.lower() == "basic"
            ad, parola = base64.b64decode(deger.strip(), validate=True).decode("utf-8").split(":", 1)
        except Exception:
            return self._yanit(401, _hata_xml("Authorization Required", "AUTH_FAILED"),
                               ek={"WWW-Authenticate": 'Basic realm="vpn"'})

        if not vpnparola.gecerli_ad(ad) or _kilitli(ad):
            time.sleep(1)
            self.log_message("ret (kilitli ya da geçersiz ad): %r", ad[:40])
            return self._yanit(401, _hata_xml("Authorization Required", "AUTH_FAILED"))

        with _denetim:
            dogru = vpnparola.denetle(ad, parola)
        if not dogru:
            _hata_kaydet(ad)
            time.sleep(1)
            self.log_message("hatalı parola: %s", ad)
            return self._yanit(401, _hata_xml("Authorization Required", "AUTH_FAILED"))

        try:
            with open(f"{PROFILLER}/{ad}.ovpn", "rb") as f:
                profil = f.read()
        except OSError:
            self.log_message("profil yok: %s", ad)
            return self._yanit(500, _hata_xml("Internal Error", "Profil bulunamadı"))
        self.log_message("profil verildi: %s", ad)
        return self._yanit(200, profil, tur="text/plain; charset=utf-8")

    def do_POST(self):
        return self._yanit(405, _hata_xml("Method Not Allowed", "Method Not Allowed"))


def main():
    baglam = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    baglam.minimum_version = ssl.TLSVersion.TLSv1_2
    baglam.load_cert_chain(TLS_SERTIFIKA, TLS_ANAHTAR)
    sunucu = ThreadingHTTPServer(ADRES, Isleyici)
    sunucu.daemon_threads = True
    sunucu.socket = baglam.wrap_socket(sunucu.socket, server_side=True)
    sunucu.serve_forever()


if __name__ == "__main__":
    main()
