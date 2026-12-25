#!/bin/sh
# Builds what is published for macOS or Linux into desktop/out/:
#   sh desktop/package.sh osx-arm64 | osx-x64     (on a Mac)     CAMRA-<version>-mac-*.dmg, and the .tar.gz of the updates
#   sh desktop/package.sh linux-x64               (Debian/Ubuntu) CAMRA-<version>-linux-x64.deb and .tar.gz (other systems, and updates)
# VERSION=… OUT=… : another version, elsewhere (tests/update-e2e.py).
# No paid certificate: the Mac app has an "ad hoc" signature (Apple Silicon refuses to run anything without one).
set -e
cd "$(dirname "$0")"
rid=$1
ver=${VERSION:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' ../src/CamraClient.csproj | head -1)}
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
out=${OUT:-out}
mkdir -p "$out"
dotnet publish CamraClient.Desktop.csproj -c Release -r "$rid" -p:Version="$ver" -o "$work/bin"
# the package of Whisper brings its libraries for every system
keep=$(echo "$rid" | sed 's/^osx-/macos-/')
for d in "$work"/bin/runtimes/*; do [ "$(basename "$d")" = "$keep" ] || rm -rf "$d"; done
case $rid in linux-*) rm -f "$work/bin/ggml-metal.metal" ;; esac

case $rid in
osx-*)
  name=CAMRA-$ver-mac-$([ "$rid" = osx-arm64 ] && echo apple-silicon || echo intel)
  app=$work/dmg/CAMRA.app
  mkdir -p "$app/Contents/Resources" "$work/i.iconset"
  mv "$work/bin" "$app/Contents/MacOS"
  for s in 16 32 128; do # icon.png is 256 x 256
    sips -z $s $s ../src/wwwroot/icon.png --out "$work/i.iconset/icon_${s}x$s.png" >/dev/null
    sips -z $((s * 2)) $((s * 2)) ../src/wwwroot/icon.png --out "$work/i.iconset/icon_${s}x$s@2x.png" >/dev/null
  done
  iconutil -c icns "$work/i.iconset" -o "$app/Contents/Resources/camra.icns"
  cat > "$app/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleName</key><string>CAMRA</string>
  <key>CFBundleDisplayName</key><string>CAMRA</string>
  <key>CFBundleIdentifier</key><string>fr.camra.client</string>
  <key>CFBundleExecutable</key><string>CamraClient</string>
  <key>CFBundleIconFile</key><string>camra</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$ver</string>
  <key>CFBundleVersion</key><string>$ver</string>
  <key>CFBundleAllowMixedLocalizations</key><true/>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.developer-tools</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSMicrophoneUsageDescription</key><string>CAMRA écoute le micro pendant la dictée vocale. Le son est transcrit sur ce Mac.</string>
  <key>NSAppTransportSecurity</key><dict><key>NSAllowsLocalNetworking</key><true/></dict>
</dict></plist>
EOF
  codesign --force --deep --sign - "$app"
  codesign --verify --deep --strict "$app"
  tar -czf "$out/$name.tar.gz" -C "$work/dmg" CAMRA.app
  ln -s /Applications "$work/dmg/Applications"
  hdiutil create -quiet -ov -volname CAMRA -srcfolder "$work/dmg" -format UDZO "$out/$name.dmg"
  ;;
linux-x64)
  name=CAMRA-$ver-linux-x64
  mv "$work/bin" "$work/camra"
  chmod -R u=rwX,go=rX "$work/camra"
  tar -czf "$out/$name.tar.gz" --owner=0 --group=0 -C "$work" camra
  d=$work/deb
  mkdir -p "$d/DEBIAN" "$d/opt" "$d/usr/bin" "$d/usr/share/applications" "$d/usr/share/icons/hicolor/256x256/apps"
  mv "$work/camra" "$d/opt/camra"
  ln -s /opt/camra/CamraClient "$d/usr/bin/camra"
  cp ../src/wwwroot/icon.png "$d/usr/share/icons/hicolor/256x256/apps/camra.png"
  cat > "$d/usr/share/applications/camra.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=CAMRA
Comment=Les modèles d'IA Camra
Exec=/usr/bin/camra
Icon=camra
Terminal=false
Categories=Development;Utility;
StartupWMClass=CamraClient
EOF
  cat > "$d/DEBIAN/control" <<EOF
Package: camra
Version: $ver
Architecture: amd64
Maintainer: CAMRA <https://camra.fr>
Installed-Size: $(du -sk "$d" | cut -f1)
Depends: libwebkit2gtk-4.1-0, libnotify4, xdg-utils
Recommends: git
Section: devel
Priority: optional
Homepage: https://camra.fr
Description: CAMRA, l'application des modèles d'IA Camra
 Conversations, agent dans les fichiers du projet, artifacts et dictée hors ligne.
EOF
  dpkg-deb --root-owner-group --build "$d" "$out/$name.deb" >/dev/null
  ;;
*) echo "système inconnu : $rid" >&2; exit 1 ;;
esac
ls -l "$out"
