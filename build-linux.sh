#!/bin/sh
# Compila a versão Linux (x64) e cria em dist/ o .tar.gz e, se houver dpkg-deb, o .deb.
# Precisa do SDK do .NET 10. O resultado traz o .NET incluído.
set -e
cd "$(dirname "$0")"
export AVALONIA_TELEMETRY_OPTOUT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
VER=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' src/Pine3LightControl/Pine3LightControl.csproj | head -1)
P=packaging/linux
ICON=src/Pine3LightControl/Assets/icon.png
OUT=dist/linux
rm -rf "$OUT"
mkdir -p "$OUT"

dotnet publish src/Pine3LightControl.Linux -c Release -r linux-x64 --self-contained \
    -p:DebugType=none -o "$OUT/app" --nologo

# ── .tar.gz ──
NAME=pine3-lightcontrol-$VER-linux-x64
T=$OUT/$NAME
mkdir -p "$T"
cp -R "$OUT/app" "$T/app"
cp "$P/install.sh" "$P/enable-memory.sh" "$P/pine3-lightcontrol.desktop" "$P/60-pine3-lightcontrol.rules" "$T/"
cp "$ICON" "$T/pine3-lightcontrol.png"
chmod 755 "$T/install.sh" "$T/enable-memory.sh" "$T/app/pine3-lightcontrol"
tar -C "$OUT" --owner=0 --group=0 -czf "dist/$NAME.tar.gz" "$NAME"

# ── .deb ──
if command -v dpkg-deb >/dev/null; then
    D=$OUT/deb
    mkdir -p "$D/DEBIAN" "$D/usr/lib" "$D/usr/bin"
    cp -R "$OUT/app" "$D/usr/lib/pine3-lightcontrol"
    find "$D/usr/lib/pine3-lightcontrol" -type f -exec chmod 644 {} +
    chmod 755 "$D/usr/lib/pine3-lightcontrol/pine3-lightcontrol"
    install -m 755 "$P/enable-memory.sh" "$D/usr/lib/pine3-lightcontrol/"
    ln -s ../lib/pine3-lightcontrol/pine3-lightcontrol "$D/usr/bin/pine3-lightcontrol"
    install -Dm 644 "$P/pine3-lightcontrol.desktop" "$D/usr/share/applications/pine3-lightcontrol.desktop"
    install -Dm 644 "$ICON" "$D/usr/share/icons/hicolor/256x256/apps/pine3-lightcontrol.png"
    install -Dm 644 "$P/60-pine3-lightcontrol.rules" "$D/usr/lib/udev/rules.d/60-pine3-lightcontrol.rules"
    cat > "$D/DEBIAN/control" <<CTL
Package: pine3-lightcontrol
Version: $VER
Architecture: amd64
Maintainer: magnificent3 <noreply@github.com>
Installed-Size: $(du -sk "$D/usr" | cut -f1)
Depends: libc6, libstdc++6, libgcc-s1, libssl3t64 | libssl3, libfontconfig1, libfreetype6, libx11-6, libxext6, libxrandr2, libxi6, libxcursor1, libice6, libsm6, xdg-utils
Recommends: libnotify-bin
Section: utils
Priority: optional
Homepage: https://github.com/pinheirofilipem-ux/pine3-lightcontrol
Description: Control panel for Home Assistant lights and PC RGB
 Tray app that controls the lights you choose from Home Assistant and the
 RGB of this PC, and combines them into scenes.
CTL
    cat > "$D/DEBIAN/postinst" <<'SH'
#!/bin/sh
set -e
if [ "$1" = configure ] && command -v udevadm >/dev/null; then
    udevadm control --reload || true
    udevadm trigger --subsystem-match=hidraw || true
fi
SH
    chmod 755 "$D/DEBIAN/postinst"
    chmod -R u+rwX,go+rX,go-w "$D"
    dpkg-deb --root-owner-group --build "$D" "dist/pine3-lightcontrol_${VER}_amd64.deb" >/dev/null
fi
rm -rf "$OUT/$NAME" "$OUT/deb"
ls -lh dist/*.tar.gz dist/*.deb 2>/dev/null
