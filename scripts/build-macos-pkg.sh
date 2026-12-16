#!/bin/bash
# Builds the macOS installer, the counterpart of scripts/build-setup.ps1:
#
#   scripts/build-macos-pkg.sh    # -> artifacts/setup/AloneVpn-Setup-<version>.pkg
#
# The package puts AloneVpn.app into /Applications; the app carries the app
# itself, the service (alonevpn), openvpn and OpenVPN's DNS script. Its
# postinstall script installs the service from there (launchd) and opens the
# app. The same package is what the app downloads and installs as an update,
# so the release asset must keep this name (UpdateCheck.InstallerName) and the
# release must be tagged mac-v<version> (UpdateCheck.TagPrefix).
#
# Needs the .NET SDK and Apple's command line tools. Apple Silicon only for now.
# The result is ad-hoc signed, not with a Developer ID: macOS asks the user to
# allow it once (System Settings > Privacy & Security > "Open Anyway").
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"

RID=osx-arm64
ARCH=arm64
BUNDLE_ID=com.alonevpn.app
PKG_ID=com.alonevpn.pkg
DOTNET="${DOTNET:-$(command -v dotnet || echo "$HOME/.dotnet/dotnet")}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

# macOS has a version of its own (MacVersion in Directory.Build.targets); its
# releases are tagged mac-v<version>. Both programs are asked, as built for macOS.
version_of() { "$DOTNET" msbuild "$1" -getProperty:Version -p:RuntimeIdentifier="$RID" 2>/dev/null | tr -d '[:space:]'; }
VERSION="$(version_of src/AloneVpn.App/AloneVpn.App.csproj)"
SERVICE_VERSION="$(version_of src/AloneVpn/AloneVpn.csproj)"
if [ -z "$VERSION" ] || [ "$VERSION" != "$SERVICE_VERSION" ]; then
    echo "app ($VERSION) and service ($SERVICE_VERSION) must carry the same version" >&2
    exit 1
fi

OPENVPN_DIR="$ROOT/artifacts/openvpn-macos-$ARCH"
if [ ! -x "$OPENVPN_DIR/openvpn" ] || [ ! -f "$OPENVPN_DIR/dns-updown" ]; then
    scripts/build-openvpn-macos.sh
fi

WORK="$ROOT/artifacts/macos-pkg"
PUBLISH="$WORK/publish"
PKGROOT="$WORK/root"
APP="$PKGROOT/Applications/AloneVpn.app"
OUT="$ROOT/artifacts/setup"
rm -rf "$WORK"
mkdir -p "$PUBLISH" "$APP/Contents/MacOS" "$APP/Contents/Resources" "$OUT"

echo "== publishing $VERSION for $RID"
for project in src/AloneVpn src/AloneVpn.App; do
    "$DOTNET" publish "$project" -c Release -r "$RID" --self-contained \
        -p:PublishSingleFile=true -p:DebugType=none -o "$PUBLISH" >/dev/null
done

echo "== AloneVpn.app"
cp "$PUBLISH/AloneVpnApp" "$PUBLISH/alonevpn" "$PUBLISH"/*.dylib "$APP/Contents/MacOS/"
cp "$OPENVPN_DIR/openvpn" "$APP/Contents/MacOS/"
# A script is not code a bundle can sign in MacOS (its signature would live in
# extended attributes, which a package does not carry); as a resource it is sealed.
install -m 755 "$OPENVPN_DIR/dns-updown" "$APP/Contents/Resources/dns-updown"
# The licences of everything the bundle carries (THIRD-PARTY-NOTICES.md lists them).
mkdir -p "$APP/Contents/Resources/Licenses"
cp licenses/* THIRD-PARTY-NOTICES.md "$APP/Contents/Resources/Licenses/"

# The icon: the Windows .ico (scripts/make-icon.ps1) at its largest size.
ICONSET="$WORK/AloneVpn.iconset"
mkdir -p "$ICONSET"
sips -s format png src/AloneVpn.App/Assets/alonevpn.ico --out "$WORK/icon.png" >/dev/null
for size in 16 32 128 256 512; do
    sips -z "$size" "$size" "$WORK/icon.png" --out "$ICONSET/icon_${size}x${size}.png" >/dev/null
    double=$((size * 2))
    if [ "$double" -le 512 ]; then
        sips -z "$double" "$double" "$WORK/icon.png" --out "$ICONSET/icon_${size}x${size}@2x.png" >/dev/null
    fi
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/AloneVpn.icns"

cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key><string>AloneVpn</string>
    <key>CFBundleDisplayName</key><string>AloneVpn</string>
    <key>CFBundleIdentifier</key><string>$BUNDLE_ID</string>
    <key>CFBundleExecutable</key><string>AloneVpnApp</string>
    <key>CFBundleIconFile</key><string>AloneVpn</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleShortVersionString</key><string>$VERSION</string>
    <key>CFBundleVersion</key><string>$VERSION</string>
    <key>CFBundleDevelopmentRegion</key><string>tr</string>
    <key>LSMinimumSystemVersion</key><string>12.0</string>
    <key>LSApplicationCategoryType</key><string>public.app-category.utilities</string>
    <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST

# Ad-hoc signatures: every other program in MacOS first, then the bundle,
# which signs its main program (AloneVpnApp) and seals the rest.
xattr -cr "$APP"
for file in "$APP/Contents/MacOS"/*; do
    [ "$(basename "$file")" = "AloneVpnApp" ] && continue
    codesign --force --sign - --timestamp=none "$file" 2>/dev/null
done
codesign --force --sign - --timestamp=none "$APP"

echo "== package"
# Installer would otherwise "relocate" an update into any other copy of the app
# it finds by bundle id (a build folder, a copy on the desktop).
pkgbuild --analyze --root "$PKGROOT" "$WORK/components.plist" >/dev/null
plutil -replace 0.BundleIsRelocatable -bool NO "$WORK/components.plist"

chmod 755 installer/macos/scripts/preinstall installer/macos/scripts/postinstall
# No AppleDouble (._) files for extended attributes in the payload.
export COPYFILE_DISABLE=1
pkgbuild --root "$PKGROOT" --component-plist "$WORK/components.plist" \
    --scripts installer/macos/scripts --identifier "$PKG_ID" --version "$VERSION" \
    --install-location / "$WORK/AloneVpn.pkg" >/dev/null

mkdir -p "$WORK/resources"
cp installer/macos/welcome.html "$WORK/resources/"
cat > "$WORK/distribution.xml" <<XML
<?xml version="1.0" encoding="utf-8"?>
<installer-gui-script minSpecVersion="2">
    <title>AloneVpn $VERSION</title>
    <welcome file="welcome.html" mime-type="text/html"/>
    <options customize="never" require-scripts="true" hostArchitectures="$ARCH"/>
    <domains enable_anywhere="false" enable_currentUserHome="false" enable_localSystem="true"/>
    <volume-check>
        <allowed-os-versions><os-version min="12.0"/></allowed-os-versions>
    </volume-check>
    <choices-outline>
        <line choice="default"><line choice="$PKG_ID"/></line>
    </choices-outline>
    <choice id="default"/>
    <choice id="$PKG_ID" visible="false"><pkg-ref id="$PKG_ID"/></choice>
    <pkg-ref id="$PKG_ID" version="$VERSION" onConclusion="none">AloneVpn.pkg</pkg-ref>
</installer-gui-script>
XML

TARGET="$OUT/AloneVpn-Setup-$VERSION.pkg"
productbuild --distribution "$WORK/distribution.xml" --package-path "$WORK" \
    --resources "$WORK/resources" "$TARGET" >/dev/null

# Nothing else may hold a copy of the bundle (see BundleIsRelocatable above).
rm -rf "$PKGROOT" "$PUBLISH"

# GPL 2.0 section 3: the source of the openvpn inside goes out from the same
# place as the package. Attach these to the mac-v<version> release with it.
pinned() { sed -n "s/^$1=\([^ ]*\).*/\1/p" scripts/build-openvpn-macos.sh; }
SOURCES=("openvpn-$(pinned OPENVPN_VERSION).tar.gz" "openssl-$(pinned OPENSSL_VERSION).tar.gz")
for archive in "${SOURCES[@]}"; do
    cp "$ROOT/artifacts/openvpn-downloads/$archive" "$OUT/"
done

echo "== done: $TARGET ($(du -h "$TARGET" | cut -f1))"
shasum -a 256 "$TARGET"
echo "   attach to the release as well: ${SOURCES[*]}"
