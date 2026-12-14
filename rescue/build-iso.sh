#!/bin/bash
# build-iso.sh — builds the "FogBackup Rescue" ISO (minimal Debian 13 live)
# on a Debian 13 (amd64) machine, as root:
#   sudo ./build-iso.sh <fogx.sh> <fogx-rescue.sh> <output.iso> [keyboard]
# keyboard: console layout (us by default; fr, de...). The menus are driven
# with the arrow keys and Enter, the keyboard only matters in the fallback
# shell.
#
# Kernel and boot loader signed by Debian (signed shim + grub): boots with
# Secure Boot on, directly or from Ventoy. "toram": the system is copied to
# memory at boot, the USB stick can then be removed without harm.
# Nothing is installed on the build machine apart from live-build and its
# dependencies; the work folder (/var/tmp/fogbackup-rescue, ~3 GB) is
# deleted at the end.
set -euo pipefail

FOGX="${1:?fogx.sh}"
RESCUE="${2:?fogx-rescue.sh}"
OUT="${3:?output .iso}"
KEYBOARD="${4:-us}"
WORK=/var/tmp/fogbackup-rescue

[[ $EUID -eq 0 ]] || { echo "must be run as root" >&2; exit 1; }
[[ $KEYBOARD =~ ^[a-z]{2,8}$ ]] || { echo "invalid keyboard layout: $KEYBOARD" >&2; exit 1; }
command -v lb >/dev/null || DEBIAN_FRONTEND=noninteractive apt-get install -y -q live-build

rm -rf "$WORK"
mkdir -p "$WORK"
cd "$WORK"

lb config \
    --mode debian --distribution trixie --architectures amd64 \
    --archive-areas main \
    --binary-images iso-hybrid --bootloaders grub-efi --uefi-secure-boot enable \
    --debian-installer none --memtest none --apt-recommends false \
    --iso-application "FogBackup Rescue" --iso-volume FOGBACKUP_RESCUE --iso-publisher FogBackup \
    --bootappend-live "boot=live components toram quiet loglevel=3 noautologin hostname=fogbackup-rescue locales=en_US.UTF-8 keyboard-layouts=$KEYBOARD" \
    >/dev/null

# Packages: live system, the FOS tools needed to restore (partclone, zstd,
# sfdisk, sgdisk, ntfs-3g, mkfs.fat, efibootmgr), menus (dialog)
cat >config/package-lists/rescue.list.chroot <<'EOF'
live-boot
live-config
live-config-systemd
systemd-sysv
udev
kbd
console-setup
keyboard-configuration
locales
util-linux
fdisk
gdisk
parted
e2fsprogs
dosfstools
ntfs-3g
exfatprogs
partclone
zstd
efibootmgr
dialog
less
EOF

# Files added to the live system
install -D -m 644 "$FOGX" config/includes.chroot/usr/local/lib/fogx/fogx.sh
install -D -m 755 "$RESCUE" config/includes.chroot/usr/local/sbin/fogx-rescue

# Automatic root login on the first console, which starts the menu; when the
# menu is left, a shell stays open (fogx-rescue to start it again)
install -d config/includes.chroot/etc/systemd/system/getty@tty1.service.d
cat >config/includes.chroot/etc/systemd/system/getty@tty1.service.d/fogx-rescue.conf <<'EOF'
[Service]
ExecStart=
ExecStart=-/sbin/agetty --autologin root --noclear %I $TERM
EOF
install -d config/includes.chroot/root
cat >config/includes.chroot/root/.bash_profile <<'EOF'
if [ "$(tty)" = /dev/tty1 ] && [ -z "${FOGX_RESCUE_STARTED:-}" ]; then
    export FOGX_RESCUE_STARTED=1
    /usr/local/sbin/fogx-rescue
    echo
    echo "Shell. Type fogx-rescue to start the restore again, poweroff or reboot to leave."
fi
EOF

lb build
iso=$(ls "$WORK"/*.iso | head -1)
install -m 644 "$iso" "$OUT"
cd /
rm -rf "$WORK"
echo "ISO: $OUT ($(stat -c %s "$OUT") bytes)"
