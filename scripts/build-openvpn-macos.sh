#!/bin/bash
# Builds the openvpn program that AloneVpn carries on macOS, from source, with
# OpenSSL linked in statically: the result depends on nothing but the system.
# Needs only Apple's command line tools (clang, make, perl); no Homebrew, no
# administrator rights. Everything happens under artifacts/.
#
#   scripts/build-openvpn-macos.sh            # -> artifacts/openvpn-macos-arm64/openvpn
#
# The source archives are checked against the SHA-256 values below (as GitHub
# records them for each release asset). When moving to a new version, take the
# new values from the release page or `gh api repos/<owner>/<repo>/releases/tags/<tag>`.
set -euo pipefail

OPENSSL_VERSION=3.5.10   # LTS line
OPENSSL_SHA256=809c73022dfbda5dc7c6c6908cb838d59cbbace61c02f4e6b5cbf0b3c456ca03
OPENVPN_VERSION=2.7.10
OPENVPN_SHA256=0584613ade97a5ab67bf3e7b99feaaf6a70d50f8a2600a66cc32ed2458d64d63

ARCH=arm64
export MACOSX_DEPLOYMENT_TARGET=12.0

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
WORK="$ROOT/artifacts/openvpn-build-$ARCH"
DOWNLOADS="$ROOT/artifacts/openvpn-downloads"
PREFIX="$WORK/prefix"
OUT="$ROOT/artifacts/openvpn-macos-$ARCH"
JOBS="$(sysctl -n hw.ncpu)"

fetch() { # url file sha256
    local url=$1 file=$2 sum=$3
    if [ ! -f "$DOWNLOADS/$file" ]; then
        echo "== downloading $file"
        curl -fL --proto '=https' --tlsv1.2 -o "$DOWNLOADS/$file.part" "$url"
        mv "$DOWNLOADS/$file.part" "$DOWNLOADS/$file"
    fi
    echo "$sum  $DOWNLOADS/$file" | shasum -a 256 -c -
}

mkdir -p "$DOWNLOADS"
rm -rf "$WORK"
mkdir -p "$WORK" "$OUT"

fetch "https://github.com/openssl/openssl/releases/download/openssl-$OPENSSL_VERSION/openssl-$OPENSSL_VERSION.tar.gz" \
    "openssl-$OPENSSL_VERSION.tar.gz" "$OPENSSL_SHA256"
fetch "https://github.com/OpenVPN/openvpn/releases/download/v$OPENVPN_VERSION/openvpn-$OPENVPN_VERSION.tar.gz" \
    "openvpn-$OPENVPN_VERSION.tar.gz" "$OPENVPN_SHA256"

tar -xzf "$DOWNLOADS/openssl-$OPENSSL_VERSION.tar.gz" -C "$WORK"
tar -xzf "$DOWNLOADS/openvpn-$OPENVPN_VERSION.tar.gz" -C "$WORK"

echo "== OpenSSL $OPENSSL_VERSION"
(
    cd "$WORK/openssl-$OPENSSL_VERSION"
    ./Configure "darwin64-$ARCH-cc" no-shared no-tests no-docs no-apps \
        --prefix="$PREFIX" --libdir=lib --openssldir=/private/etc/ssl \
        "-mmacosx-version-min=$MACOSX_DEPLOYMENT_TARGET"
    make -j"$JOBS" >/dev/null
    make install_sw >/dev/null
)

echo "== OpenVPN $OPENVPN_VERSION"
(
    cd "$WORK/openvpn-$OPENVPN_VERSION"
    # The sources sit inside this repository's work tree; without this the
    # version line would name our branch and commit instead of OpenVPN's.
    export GIT_CEILING_DIRECTORIES="$WORK"
    # No compression (a known source of attacks, VORACLE), but the stub stays so
    # a profile with "comp-lzo no" or "compress" still talks to its server, as the
    # Windows build does. No plugins: nothing here loads one.
    ./configure \
        --disable-lzo --disable-lz4 --enable-comp-stub --disable-plugins --disable-debug \
        OPENSSL_CFLAGS="-I$PREFIX/include" \
        OPENSSL_LIBS="$PREFIX/lib/libssl.a $PREFIX/lib/libcrypto.a" \
        CFLAGS="-O2 -arch $ARCH -mmacosx-version-min=$MACOSX_DEPLOYMENT_TARGET" \
        >/dev/null
    make -j"$JOBS" >/dev/null
)

cp "$WORK/openvpn-$OPENVPN_VERSION/src/openvpn/openvpn" "$OUT/openvpn"
strip -x "$OUT/openvpn"
# OpenVPN's own macOS DNS script (BSD-2-Clause): the "all traffic" mode points
# the system's resolver at the tunnel with it, and it restores the old servers.
install -m 755 "$WORK/openvpn-$OPENVPN_VERSION/distro/dns-scripts/macos-dns-updown.sh" "$OUT/dns-updown"
# Apple Silicon refuses to start unsigned code; an ad-hoc signature is enough on this Mac.
codesign -s - -f "$OUT/openvpn"

echo "== done: $OUT/openvpn"
"$OUT/openvpn" --version | head -1 || true
otool -L "$OUT/openvpn"
