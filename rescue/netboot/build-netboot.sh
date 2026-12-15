#!/bin/bash
# build-netboot.sh — builds the "FogBackup NetBoot" ISO on the development PC
# (Git Bash, Windows):
#   rescue/netboot/build-netboot.sh <output.iso>                  site.conf at the repository root
#   rescue/netboot/build-netboot.sh <output.iso> site-travel.conf another FOG server
#
# For PCs whose firmware cannot start on the network through their adapter
# (seen: a Surface Pro 7 with a USB ASIX AX88179 adapter): the key starts
# FOG's iPXE loader (ipxe.efi, taken from /tftpboot on the FOG server), which
# drives the adapter itself (axge, ecm, ncm... drivers) and carries on like
# an ordinary network start: FOG's proxy DHCP answers if the PC has a task.
# The same ISO works with every server (iPXE follows the proxy DHCP).
# UEFI only; ipxe.efi is not signed: Secure Boot off.
# FAT image written in Python (make-fat.py), ISO made with Windows' IMAPI2
# (make-iso.ps1): nothing to install.
set -euo pipefail

NETBOOT_VERSION=1
OUT="${1:?usage: build-netboot.sh <output.iso> [site.conf]}"
HERE="$(cd "$(dirname "$0")" && pwd)"            # rescue/netboot/
REPO_ROOT="$(cd "$HERE/../.." && pwd)"
SITE_CONF="${2:-$REPO_ROOT/site.conf}"

die() { echo "build-netboot.sh: $*" >&2; exit 1; }
[[ -f $SITE_CONF ]] || die "$SITE_CONF not found: copy site.conf.example to site.conf at the repository root and fill it in"
# shellcheck source=/dev/null
. "$SITE_CONF"
[[ -n ${FOG_SSH:-} ]] || die "FOG_SSH is empty in $SITE_CONF"
[[ -n ${FOG_SSH_KEY:-} ]] || die "FOG_SSH_KEY is empty in $SITE_CONF"
key="${FOG_SSH_KEY/#\~/$HOME}"
[[ -f $key ]] || die "SSH key not found: $key (FOG_SSH_KEY)"
SSH=(ssh -o BatchMode=yes -o IdentitiesOnly=yes)
[[ -n ${FOG_SSH_HOSTKEY_ALIAS:-} ]] && SSH+=(-o "HostKeyAlias=$FOG_SSH_HOSTKEY_ALIAS")
SSH+=(-i "$key" "$FOG_SSH")

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
mkdir -p "$WORK/tree/EFI/BOOT"
"${SSH[@]}" 'cat /tftpboot/ipxe.efi' >"$WORK/tree/EFI/BOOT/BOOTX64.EFI"
[[ $(stat -c %s "$WORK/tree/EFI/BOOT/BOOTX64.EFI") -gt 100000 ]] || die "ipxe.efi not found on the FOG server"
python -I "$HERE/make-fat.py" "$WORK/tree/EFI/BOOT/BOOTX64.EFI" "$WORK/efiboot.img"
win() { cygpath -w "$1"; }
touch "$OUT"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$(win "$HERE/make-iso.ps1")" \
    -Tree "$(win "$WORK/tree")" -BootImg "$(win "$WORK/efiboot.img")" -Out "$(win "$OUT")"
echo "FogBackup NetBoot $NETBOOT_VERSION: $OUT, SHA-256 $(sha256sum "$OUT" | cut -d' ' -f1)"
