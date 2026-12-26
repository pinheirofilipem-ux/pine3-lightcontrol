#!/bin/sh
# Opcional: dá à sessão aberta acesso ao SMBus Intel, para o RGB das memórias Corsair.
# O SMBus é um barramento de baixo nível (memórias, sensores): qualquer programa do
# utilizador passa a poder usá-lo. Por isso não faz parte da instalação normal.
#   sudo ./enable-memory.sh            ativa
#   sudo ./enable-memory.sh --remove   desfaz
set -e
RULE=/etc/udev/rules.d/60-pine3-lightcontrol-smbus.rules
MOD=/etc/modules-load.d/pine3-lightcontrol.conf
[ "$(id -u)" = 0 ] || { echo "Run it with sudo." >&2; exit 1; }
if [ "$1" = --remove ]; then
    rm -f "$RULE" "$MOD"
    udevadm control --reload
    echo "Removed. It takes effect after a restart."
    exit 0
fi
echo i2c-dev > "$MOD"
echo 'SUBSYSTEM=="i2c-dev", ATTR{name}=="SMBus I801 adapter*", TAG+="uaccess"' > "$RULE"
udevadm control --reload
modprobe i2c-dev
udevadm trigger --subsystem-match=i2c-dev
echo "Done. In Pine3 Light Control: PC RGB > tick the memory > Save and detect."
