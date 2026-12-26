#!/bin/sh
# Instala a partir do .tar.gz (qualquer distribuição):  sudo ./install.sh
# Para desinstalar:                                     sudo ./install.sh --remove
set -e
APP=/opt/pine3-lightcontrol
RULE=/etc/udev/rules.d/60-pine3-lightcontrol.rules
[ "$(id -u)" = 0 ] || { echo "Run it with sudo." >&2; exit 1; }
if [ "$1" = --remove ]; then
    rm -rf "$APP"
    rm -f /usr/local/bin/pine3-lightcontrol "$RULE" \
        /usr/local/share/applications/pine3-lightcontrol.desktop \
        /usr/local/share/icons/hicolor/256x256/apps/pine3-lightcontrol.png
    udevadm control --reload || true
    echo "Removed. Your settings are still in ~/.config/Pine3LightControl."
    exit 0
fi
cd "$(dirname "$0")"
rm -rf "$APP"
mkdir -p "$APP" /usr/local/bin
cp -R app/. "$APP/"
install -m 755 enable-memory.sh "$APP/enable-memory.sh"
ln -sf "$APP/pine3-lightcontrol" /usr/local/bin/pine3-lightcontrol
install -Dm 644 pine3-lightcontrol.desktop /usr/local/share/applications/pine3-lightcontrol.desktop
install -Dm 644 pine3-lightcontrol.png /usr/local/share/icons/hicolor/256x256/apps/pine3-lightcontrol.png
install -Dm 644 60-pine3-lightcontrol.rules "$RULE"
if command -v udevadm >/dev/null; then
    udevadm control --reload || true
    udevadm trigger --subsystem-match=hidraw || true
fi
echo "Installed. Open Pine3 Light Control from the applications menu, or run: pine3-lightcontrol"
