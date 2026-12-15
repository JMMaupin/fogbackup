#!/bin/bash
# publish-iso.sh — uploads a FogBackup ISO to a FOG server, next to
# FogBackup.exe, which serves it on the local network:
#   FogBackup_Rescue.iso  + rescue.json   (restore without a server)
#   FogBackup_NetBoot.iso + netboot.json  (network start from a USB key, for
#                                          an adapter the firmware cannot start)
# served from http(s)://<FOG_SERVER_IP>/fogbackup/; the .json gives version,
# hash, size and date. It is separate: publish-vm.sh rewrites version.json
# every time the exe is delivered. Publish the same ISOs on every server.
# The file name chooses the ISO (FogBackup_Rescue.iso or FogBackup_NetBoot.iso).
# Run from Git Bash on the development PC:
#   rescue/publish-iso.sh <file.iso>                      site.conf at the repository root
#   rescue/publish-iso.sh <file.iso> site-travel.conf     another FOG server: one
#                                                         site*.conf per server
# The installation's values come from that file (copy of site.conf.example):
# FOG_SERVER_IP, FOG_SSH, FOG_SSH_KEY, FOG_SSH_HOSTKEY_ALIAS.
set -euo pipefail

ISO="${1:?usage: publish-iso.sh <file.iso> [site.conf]}"
RESCUE_ROOT="$(cd "$(dirname "$0")" && pwd)"     # rescue/
REPO_ROOT="$(cd "$RESCUE_ROOT/.." && pwd)"       # root of the fogx repository
SITE_CONF="${2:-$REPO_ROOT/site.conf}"

die() { echo "publish-iso.sh: $*" >&2; exit 1; }

[[ -f $ISO ]] || die "$ISO not found"
[[ -f $SITE_CONF ]] || die "$SITE_CONF not found: copy site.conf.example to site.conf at the repository root and fill it in"
# shellcheck source=/dev/null
. "$SITE_CONF"

[[ -n ${FOG_SERVER_IP:-} ]] || die "FOG_SERVER_IP is empty in $SITE_CONF"
[[ -n ${FOG_SSH:-} ]] || die "FOG_SSH is empty in $SITE_CONF"
[[ -n ${FOG_SSH_KEY:-} ]] || die "FOG_SSH_KEY is empty in $SITE_CONF"
[[ $FOG_SERVER_IP =~ ^[A-Za-z0-9.-]+$ ]] || die "FOG_SERVER_IP is not a valid address: $FOG_SERVER_IP"

# "~/..." written in quotes in site.conf is not expanded by the shell
key="${FOG_SSH_KEY/#\~/$HOME}"
[[ -f $key ]] || die "SSH key not found: $key (FOG_SSH_KEY)"

SSH=(ssh -o BatchMode=yes -o IdentitiesOnly=yes)
# Optional: name under which the server's host key is stored in known_hosts
if [[ -n ${FOG_SSH_HOSTKEY_ALIAS:-} ]]; then
    SSH+=(-o "HostKeyAlias=$FOG_SSH_HOSTKEY_ALIAS")
fi
SSH+=(-i "$key" "$FOG_SSH")

case "$(basename "$ISO")" in
    FogBackup_Rescue.iso)
        NAME=FogBackup_Rescue.iso; JSON=rescue.json; LABEL="FogBackup Rescue"
        version=$(sed -n 's/^RESCUE_VERSION=\([0-9.]*\).*/\1/p' "$RESCUE_ROOT/fogx-rescue.sh") ;;
    FogBackup_NetBoot.iso)
        NAME=FogBackup_NetBoot.iso; JSON=netboot.json; LABEL="FogBackup NetBoot"
        version=$(sed -n 's/^NETBOOT_VERSION=\([0-9.]*\).*/\1/p' "$RESCUE_ROOT/netboot/build-netboot.sh") ;;
    *) die "expected file name: FogBackup_Rescue.iso or FogBackup_NetBoot.iso" ;;
esac
[[ -n $version ]] || die "version not found"
sha=$(sha256sum "$ISO" | cut -d' ' -f1)
size=$(stat -c %s "$ISO")
when=$(date +%Y-%m-%dT%H:%M:%S)
echo "$LABEL $version: uploading to $FOG_SERVER_IP ($size bytes, SHA-256 $sha)"
# Temporary file then rename: a download in progress never sees a
# half-written ISO
"${SSH[@]}" "sudo install -d -m 755 /var/www/html/fogbackup && sudo tee /var/www/html/fogbackup/.$NAME.new >/dev/null" <"$ISO"
"${SSH[@]}" "set -e
cd /var/www/html/fogbackup
got=\$(sudo sha256sum .$NAME.new | cut -d' ' -f1)
[ \"\$got\" = '$sha' ] || { echo 'different hash on the FOG server, nothing replaced' >&2; sudo rm -f .$NAME.new; exit 1; }
sudo chmod 644 .$NAME.new
sudo mv .$NAME.new $NAME
printf '{\"version\": \"%s\", \"sha256\": \"%s\", \"bytes\": %s, \"published\": \"%s\"}\n' '$version' '$sha' '$size' '$when' | sudo tee $JSON >/dev/null
sudo chmod 644 $JSON
cat $JSON"
echo "online: http://$FOG_SERVER_IP/fogbackup/$NAME"
