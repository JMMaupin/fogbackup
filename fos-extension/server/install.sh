#!/bin/bash
# install.sh — installs the fogx server components on a FOG 1.6.1 server.
#
#   sudo ./fos-extension/server/install.sh ./site.conf
#
# Run as root on the FOG server itself, from a copy of the repository, once
# FOG 1.6.1 is installed. It reads site.conf (copy of site.conf.example, at the
# root of the repository) and installs:
#
#   /etc/fogx/fogx.conf                   settings read by the server scripts
#   /usr/local/sbin/fogx-shrink           fogx-shrink.sh
#   /usr/local/sbin/fogx-pxe-sync         fogx-pxe-sync.sh, fogx-pxe-sync.timer (10 s)
#   /usr/local/sbin/fogx-events           fogx-events.py, fogx-events.timer (15 s)
#   /usr/local/sbin/fogx-clear-wipe       fogx-clear-wipe.sh, fogx-clear-wipe.timer (1 min)
#   /usr/local/sbin/fogx-proxy-check      fogx-proxy-check.py, fogx-proxy-check.timer (1 h)
#   /usr/local/sbin/fogx-copy             fogx-copy.py, fogx-copy.timer (15 s)
#   /usr/local/sbin/fogx-trash            fogx-trash.py, fogx-trash.timer (15 s)
#   /usr/local/bin/fogx-fingerprint       fogx-fingerprint.sh (any user)
#   /etc/systemd/system/                  the fogx-*.service and fogx-*.timer units
#   /etc/apache2/conf-available/fogx-access-log.conf  access log without the /fogx-status/ reads
#   /var/www/html/fogx-export/index.php  fogx-export.php: backup files for FogBackup's
#                                         "Copy to drive…" (HTTPS, FOG access key)
#   /etc/apache2/conf-available/fogx-export.conf  files sent by Apache (mod_xsendfile)
#   /etc/systemd/system/run-fogx-export.{mount,automount}  storage mounted read only on
#                                         /run/fogx/export on first read, unmounted when idle
#   FOG services FogBackup does not use   stopped and disabled (see UNUSED_FOG_SERVICES)
#   timesyncd, phpsessionclean, cron.d/php  quiet when idle (drop-ins, diversion)
#   /etc/dnsmasq.d/fog-proxy.conf         rendered from fog-proxy.conf.in
#   /etc/fogx/pxe-hosts                   created empty, then kept by fogx-pxe-sync
#   /var/www/html/fogx-status/            state files read by FogBackup (proxies.json:
#                                         symlink to /run/fogx-status/, in RAM)
#   $IMAGES_DIR/dev/postinitscripts/      fog.postinit and fogx.sh, loaded by FOS
#
# With STORAGE=nfs, the NAS share (NFS_EXPORT) is mounted on IMAGES_DIR for the
# copy of the postinit scripts, then unmounted if this script mounted it.
#
# Idempotent: run it again after any change to the repository or to site.conf;
# files whose content did not change are left alone. One file is downloaded:
# the iPXE of FOG 1.5.9 for the ipxe-1.5.9 profile (FOG's GitHub repository,
# fixed SHA-256; a warning if offline). Missing packages are reported, to be
# installed with apt first.

set -euo pipefail

HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)   # fos-extension/server
EXT_DIR=$(dirname "$HERE")                             # fos-extension
FOG_WEB=/var/www/html/fog
STATUS_DIR=/var/www/html/fogx-status
CONF_DIR=/etc/fogx
SBIN=/usr/local/sbin
UNIT_DIR=/etc/systemd/system
DNSMASQ_CONF=/etc/dnsmasq.d/fog-proxy.conf
OLD_CRON_FILE=/etc/cron.d/fogx-clear-wipe   # before 2026-12-12: replaced by fogx-clear-wipe.timer
# FOG services that FogBackup never uses (multicast, scheduled tasks, plugins,
# host pings, replication to other storage nodes, snapins, FOG client releases,
# image retention). Each one loops all day and writes its log at every loop:
# an idle server would keep its disks busy. FOGImageSize and FOGFileDeleter
# stay. FOG's installer enables them again: run install.sh after updating FOG.
UNUSED_FOG_SERVICES=(FOGMulticastManager FOGScheduler FOGPluginRunner FOGPingHosts FOGSnapinReplicator
                     FOGSnapinHash FOGImageReplicator FOGAgentReleaseSync FOGRetentionRunner)

say()  { echo "==> $*"; }
info() { echo "    $*"; }
warn() { echo "    WARNING: $*" >&2; }
die()  { echo "install.sh: $*" >&2; exit 1; }

# ---------------------------------------------------------------- cleanup
TMP_DIR=""
MOUNTED_HERE=""
cleanup() {
    [[ -n $TMP_DIR ]] && rm -rf "$TMP_DIR"
    if [[ -n $MOUNTED_HERE ]]; then
        umount "$MOUNTED_HERE" && echo "==> Unmounted $MOUNTED_HERE"
    fi
    return 0
}
trap cleanup EXIT

# install_file <source> <destination> <mode>: copies the file only when its
# content or its mode differ, and says what it did. FILE_CHANGED is set to 1
# when the file was copied, 0 otherwise.
FILE_CHANGED=0
install_file() {
    local src=$1 dst=$2 mode=$3
    if [[ -f $dst ]] && cmp -s "$src" "$dst" && [[ $(stat -c %a "$dst") == "$mode" ]]; then
        info "unchanged  $dst"
        FILE_CHANGED=0
        return 0
    fi
    mkdir -p "$(dirname "$dst")"
    install -m "$mode" "$src" "$dst"
    info "installed  $dst"
    FILE_CHANGED=1
}

# ---------------------------------------------------------------- checks
[[ $# -eq 1 ]] || die "usage: sudo $0 <path to site.conf>"
[[ $EUID -eq 0 ]] || die "must be run as root (sudo)"
SITE_CONF=$1
[[ -r $SITE_CONF ]] || die "$SITE_CONF not found (copy site.conf.example to site.conf and edit it)"
[[ -d $FOG_WEB ]] || die "FOG is not installed on this server ($FOG_WEB not found): install FOG 1.6.1 first"
for f in fogx.sh fog.postinit; do
    [[ -r $EXT_DIR/$f ]] || die "$EXT_DIR/$f not found: run this script from a complete copy of the repository"
done

say "Reading $SITE_CONF"
# Only the values used on the FOG server are kept; values already in the
# environment must not stand in for missing lines of site.conf.
unset FOG_SERVER_IP LAN_NETMASK STORAGE IMAGES_DIR NFS_EXPORT NFS_EXPORT_READ PXE_FILTER PXE_TASK_TTL
set +u
# shellcheck source=/dev/null
. "$SITE_CONF"
set -u
FOG_SERVER_IP=${FOG_SERVER_IP:-}
LAN_NETMASK=${LAN_NETMASK:-}
STORAGE=${STORAGE:-}
IMAGES_DIR=${IMAGES_DIR:-}
NFS_EXPORT=${NFS_EXPORT:-}
# Optional: the same share through another address of the NAS, for fogx-export
NFS_EXPORT_READ=${NFS_EXPORT_READ:-$NFS_EXPORT}
# Optional: the filter is on unless site.conf says otherwise
PXE_FILTER=${PXE_FILTER:-tasks}
PXE_TASK_TTL=${PXE_TASK_TTL:-24}

missing=()
[[ -n $FOG_SERVER_IP ]] || missing+=(FOG_SERVER_IP)
[[ -n $LAN_NETMASK ]] || missing+=(LAN_NETMASK)
[[ -n $STORAGE ]] || missing+=(STORAGE)
[[ -n $IMAGES_DIR ]] || missing+=(IMAGES_DIR)
[[ $STORAGE == nfs && -z $NFS_EXPORT ]] && missing+=(NFS_EXPORT)
(( ${#missing[@]} == 0 )) || die "site.conf is incomplete, missing: ${missing[*]}"

ipv4_re='^([0-9]{1,3}\.){3}[0-9]{1,3}$'
[[ $FOG_SERVER_IP =~ $ipv4_re ]] || die "FOG_SERVER_IP=$FOG_SERVER_IP is not an IPv4 address"
[[ $LAN_NETMASK =~ $ipv4_re ]] || die "LAN_NETMASK=$LAN_NETMASK is not a netmask such as 255.255.255.0"
case $STORAGE in
    local|nfs) ;;
    *) die "STORAGE=$STORAGE: expected local or nfs" ;;
esac
[[ $IMAGES_DIR == /* && $IMAGES_DIR != *[[:space:]]* ]] || die "IMAGES_DIR=$IMAGES_DIR must be an absolute path without spaces"
IMAGES_DIR=${IMAGES_DIR%/}
[[ -n $IMAGES_DIR ]] || die "IMAGES_DIR cannot be /"
if [[ $STORAGE == nfs ]]; then
    [[ $NFS_EXPORT =~ ^[^:[:space:]]+:/[^[:space:]]*$ ]] || die "NFS_EXPORT=$NFS_EXPORT: expected address:/path"
    [[ $NFS_EXPORT_READ =~ ^[^:[:space:]]+:/[^[:space:]]*$ ]] || die "NFS_EXPORT_READ=$NFS_EXPORT_READ: expected address:/path"
fi
case $PXE_FILTER in
    tasks) PXE_FILTER_LINE='dhcp-ignore=tag:!known' ;;
    all) PXE_FILTER_LINE='# PXE_FILTER=all: no filter, every PC is answered' ;;
    *) die "PXE_FILTER=$PXE_FILTER: expected tasks or all" ;;
esac
[[ $PXE_TASK_TTL =~ ^[0-9]+$ ]] && (( PXE_TASK_TTL >= 1 && PXE_TASK_TTL <= 720 )) \
    || die "PXE_TASK_TTL=$PXE_TASK_TTL: expected a number of hours from 1 to 720"

# The proxy DHCP listens on the interface that carries FOG_SERVER_IP.
LAN_INTERFACE=$(ip -o -4 addr show | awk -v ip="$FOG_SERVER_IP" '{ split($4, a, "/"); if (a[1] == ip) { print $2; exit } }')
[[ -n $LAN_INTERFACE ]] || die "FOG_SERVER_IP=$FOG_SERVER_IP is not an address of this server (site.conf still holds the example address?)"

# FOG keeps the address it was installed with in /opt/fog/.fogsettings.
if [[ -r /opt/fog/.fogsettings ]]; then
    fog_ip=$(awk -F"'" '/^ipaddress=/ { print $2; exit }' /opt/fog/.fogsettings)
    if [[ -n $fog_ip && $fog_ip != "$FOG_SERVER_IP" ]]; then
        warn "FOG was installed with the address $fog_ip, site.conf says $FOG_SERVER_IP"
    fi
fi

# Commands the fogx components need (packages to install with apt otherwise).
need=()
for c in dnsmasq mysql python3 systemctl xz cpio losetup chroot sha256sum; do
    command -v "$c" >/dev/null 2>&1 || need+=("$c")
done
[[ $STORAGE == nfs ]] && ! command -v mount.nfs >/dev/null 2>&1 && need+=(mount.nfs)
if (( ${#need[@]} > 0 )); then
    pkgs=()
    for c in "${need[@]}"; do
        case $c in
            dnsmasq) pkgs+=(dnsmasq) ;;
            mysql) pkgs+=(mariadb-client) ;;
            python3) pkgs+=(python3) ;;
            xz) pkgs+=(xz-utils) ;;
            cpio) pkgs+=(cpio) ;;
            mount.nfs) pkgs+=(nfs-common) ;;
            *) pkgs+=("($c)") ;;
        esac
    done
    die "missing commands: ${need[*]}. Install them first, for example: apt install ${pkgs[*]}"
fi
# fogx-copy pulls backups from the storage of another FOG server over NFS
if ! command -v mount.nfs >/dev/null 2>&1; then
    warn "mount.nfs not found: this server cannot receive copies of backups from another FOG server (apt install nfs-common)"
fi

info "FOG server     $FOG_SERVER_IP on $LAN_INTERFACE, netmask $LAN_NETMASK"
info "image storage  $STORAGE, $IMAGES_DIR${NFS_EXPORT:+ (NFS export $NFS_EXPORT)}"
if [[ $PXE_FILTER == tasks ]]; then
    info "network boot   PCs with a task on this server only (tasks waiting more than ${PXE_TASK_TTL} h left out)"
else
    info "network boot   every PC (PXE_FILTER=all: no other FOG server on this LAN)"
fi

TMP_DIR=$(mktemp -d)

# ---------------------------------------------------------------- /etc/fogx/fogx.conf
say "Settings: $CONF_DIR/fogx.conf"
mkdir -p "$CONF_DIR"
chmod 755 "$CONF_DIR"
{
    echo "# fogx settings of this FOG server, written by fos-extension/server/install.sh"
    echo "# from site.conf. Change site.conf and run install.sh again rather than"
    echo "# editing this file. Shell syntax."
    printf 'FOG_SERVER_IP=%q\n' "$FOG_SERVER_IP"
    printf 'LAN_NETMASK=%q\n' "$LAN_NETMASK"
    printf 'STORAGE=%q\n' "$STORAGE"
    printf 'IMAGES_DIR=%q\n' "$IMAGES_DIR"
    printf 'NFS_EXPORT=%q\n' "$NFS_EXPORT"
    printf 'PXE_FILTER=%q\n' "$PXE_FILTER"
    printf 'PXE_TASK_TTL=%q\n' "$PXE_TASK_TTL"
} >"$TMP_DIR/fogx.conf"
install_file "$TMP_DIR/fogx.conf" "$CONF_DIR/fogx.conf" 644

# ---------------------------------------------------------------- scripts
say "Scripts: $SBIN"
install_file "$HERE/fogx-shrink.sh" "$SBIN/fogx-shrink" 755
install_file "$HERE/fogx-pxe-sync.sh" "$SBIN/fogx-pxe-sync" 755
install_file "$HERE/fogx-events.py" "$SBIN/fogx-events" 755
install_file "$HERE/fogx-clear-wipe.sh" "$SBIN/fogx-clear-wipe" 755
install_file "$HERE/fogx-proxy-check.py" "$SBIN/fogx-proxy-check" 755
install_file "$HERE/fogx-copy.py" "$SBIN/fogx-copy" 755
install_file "$HERE/fogx-trash.py" "$SBIN/fogx-trash" 755
install_file "$HERE/fogx-fingerprint.sh" /usr/local/bin/fogx-fingerprint 755

# ---------------------------------------------------------------- web status
say "State files for FogBackup: $STATUS_DIR"
mkdir -p "$STATUS_DIR"
chmod 755 "$STATUS_DIR"
info "ready      $STATUS_DIR"

# ---------------------------------------------------------------- older iPXE
# Profile fogx_pxe=ipxe-1.5.9 (fog-proxy.conf): iPXE of FOG 1.5.9, for firmware
# that hangs with FOG 1.6's iPXE (ASUS X201EP). Taken from FOG's repository,
# tag 1.5.9, and checked against its known SHA-256. Not fatal: without it,
# only the PCs with that profile cannot start on the network.
OLD_IPXE_DIR=/tftpboot/old-1.5.9
OLD_IPXE_SHA=16b6d643cdc23f446b6ed995edf7ae5a7599a0ac9a7208d9ae0bfd17d33e1c27
OLD_IPXE_URL=https://raw.githubusercontent.com/FOGProject/fogproject/1.5.9/packages/tftp/snponly.efi
say "Older iPXE for the ipxe-1.5.9 profile: $OLD_IPXE_DIR"
if [[ -f $OLD_IPXE_DIR/snponly.efi ]] && [[ $(sha256sum "$OLD_IPXE_DIR/snponly.efi" | cut -d' ' -f1) == "$OLD_IPXE_SHA" ]]; then
    info "present    $OLD_IPXE_DIR/snponly.efi"
elif curl -fsSL --max-time 60 -o "$TMP_DIR/snponly.efi" "$OLD_IPXE_URL" \
        && [[ $(sha256sum "$TMP_DIR/snponly.efi" | cut -d' ' -f1) == "$OLD_IPXE_SHA" ]]; then
    install -d -m 755 "$OLD_IPXE_DIR"
    install -m 644 "$TMP_DIR/snponly.efi" "$OLD_IPXE_DIR/snponly.efi"
    info "installed  $OLD_IPXE_DIR/snponly.efi (FOG 1.5.9)"
else
    warn "could not get $OLD_IPXE_URL with the expected SHA-256: PCs with fogx_pxe=ipxe-1.5.9 will not start on the network"
fi

# ---------------------------------------------------------------- proxy DHCP
say "Proxy DHCP: $DNSMASQ_CONF"
sed -e "s|@FOG_SERVER_IP@|$FOG_SERVER_IP|g" \
    -e "s|@LAN_NETMASK@|$LAN_NETMASK|g" \
    -e "s|@LAN_INTERFACE@|$LAN_INTERFACE|g" \
    -e "s|@PXE_FILTER_LINE@|$PXE_FILTER_LINE|g" \
    "$HERE/fog-proxy.conf.in" >"$TMP_DIR/fog-proxy.conf"
if grep -q '@[A-Z_]*@' "$TMP_DIR/fog-proxy.conf"; then
    die "fog-proxy.conf.in holds a marker that install.sh does not know: $(grep -o '@[A-Z_]*@' "$TMP_DIR/fog-proxy.conf" | sort -u | xargs)"
fi
# The list of boot profiles must exist before dnsmasq starts; fogx-pxe-sync
# fills it within 10 s.
if [[ ! -e $CONF_DIR/pxe-hosts ]]; then
    : >"$CONF_DIR/pxe-hosts"
    chmod 644 "$CONF_DIR/pxe-hosts"
    info "created    $CONF_DIR/pxe-hosts (empty)"
fi
dnsmasq --test --conf-file="$TMP_DIR/fog-proxy.conf" >/dev/null 2>&1 \
    || die "dnsmasq rejects the rendered configuration: $(dnsmasq --test --conf-file="$TMP_DIR/fog-proxy.conf" 2>&1 | tail -1)"
# FOG's installer can set up its own proxy DHCP: two of them would conflict.
if [[ -e /etc/dnsmasq.d/ltsp.conf ]]; then
    warn "/etc/dnsmasq.d/ltsp.conf (proxy DHCP of the FOG installer) also exists: remove it, it conflicts with $DNSMASQ_CONF"
fi
install_file "$TMP_DIR/fog-proxy.conf" "$DNSMASQ_CONF" 644
dnsmasq_changed=$FILE_CHANGED
systemctl enable -q dnsmasq
if [[ $dnsmasq_changed -eq 1 ]] || ! systemctl is-active -q dnsmasq; then
    systemctl restart dnsmasq
    info "restarted  dnsmasq"
else
    info "running    dnsmasq"
fi

# ---------------------------------------------------------------- systemd units
say "Timers: $UNIT_DIR"
units_changed=0
for u in fogx-pxe-sync.service fogx-pxe-sync.timer fogx-events.service fogx-events.timer \
         fogx-proxy-check.service fogx-proxy-check.timer fogx-copy.service fogx-copy.timer \
         fogx-trash.service fogx-trash.timer fogx-clear-wipe.service fogx-clear-wipe.timer; do
    install_file "$HERE/$u" "$UNIT_DIR/$u" 644
    [[ $FILE_CHANGED -eq 1 ]] && units_changed=1
done
[[ $units_changed -eq 1 ]] && systemctl daemon-reload
systemctl enable -q --now fogx-pxe-sync.timer fogx-events.timer fogx-proxy-check.timer fogx-copy.timer \
    fogx-trash.timer fogx-clear-wipe.timer
info "enabled    fogx-pxe-sync.timer, fogx-events.timer, fogx-proxy-check.timer, fogx-copy.timer, fogx-trash.timer, fogx-clear-wipe.timer"
# Earlier installations ran fogx-clear-wipe from cron, which logged every run
if [[ -f $OLD_CRON_FILE ]]; then
    rm -f "$OLD_CRON_FILE"
    info "removed    $OLD_CRON_FILE (replaced by fogx-clear-wipe.timer)"
fi
# List of answered PCs written at once (the filter may have just changed)
if "$SBIN/fogx-pxe-sync"; then
    info "synced     $CONF_DIR/pxe-hosts"
else
    warn "fogx-pxe-sync failed; its timer tries again every 10 s"
fi

# ---------------------------------------------------------------- idle server: no disk writes
say "Quiet when idle: unused FOG services, access log of /fogx-status/"
for s in "${UNUSED_FOG_SERVICES[@]}"; do
    if systemctl is-enabled -q "$s.service" 2>/dev/null || systemctl is-active -q "$s.service" 2>/dev/null; then
        systemctl disable -q --now "$s.service"
        info "disabled   $s (not used by FogBackup)"
    fi
done
if [[ -d /etc/apache2/conf-available ]]; then
    install_file "$HERE/fogx-access-log.conf" /etc/apache2/conf-available/fogx-access-log.conf 644
    apache_changed=$FILE_CHANGED
    if [[ -e /etc/apache2/conf-enabled/other-vhosts-access-log.conf ]]; then
        a2disconf -q other-vhosts-access-log
        apache_changed=1
    fi
    if [[ ! -e /etc/apache2/conf-enabled/fogx-access-log.conf ]]; then
        a2enconf -q fogx-access-log
        apache_changed=1
    fi
    if [[ $apache_changed -eq 1 ]]; then
        apache2ctl configtest >/dev/null 2>&1 || die "Apache configuration test failed after enabling fogx-access-log.conf (apache2ctl configtest)"
        systemctl reload apache2
        info "reloaded   apache2 (fogx-access-log.conf)"
    fi
else
    warn "/etc/apache2/conf-available not found: access log of /fogx-status/ left as it is"
fi
# systemd-timesyncd saves the clock to disk every 60 s by default. The server
# has a hardware clock: saving it at each NTP sync and at shutdown is enough.
systemctl_reload=0
if [[ -d /etc/systemd/timesyncd.conf.d || -e /lib/systemd/systemd-timesyncd || -e /usr/lib/systemd/systemd-timesyncd ]]; then
    install -d -m 755 /etc/systemd/timesyncd.conf.d
    printf '# fogx: no clock save every minute (default 60 s), the server has a hardware clock\n[Time]\nSaveIntervalSec=infinity\n' >"$TMP_DIR/timesyncd.conf"
    install_file "$TMP_DIR/timesyncd.conf" /etc/systemd/timesyncd.conf.d/fogx.conf 644
    if [[ $FILE_CHANGED -eq 1 ]] && systemctl is-active -q systemd-timesyncd; then
        systemctl restart systemd-timesyncd
        info "restarted  systemd-timesyncd"
    fi
fi
# PHP session cleanup (Debian, every 30 min) stays: it expires the sessions of
# FOG's web UI. Without its journal lines and its stamp file, which only serves
# runs missed while the server was off.
if [[ -e /lib/systemd/system/phpsessionclean.timer || -e /usr/lib/systemd/system/phpsessionclean.timer ]]; then
    install -d -m 755 /etc/systemd/system/phpsessionclean.timer.d /etc/systemd/system/phpsessionclean.service.d
    printf '# fogx: no stamp file rewritten every 30 min\n[Timer]\nPersistent=false\n' >"$TMP_DIR/psc-timer.conf"
    install_file "$TMP_DIR/psc-timer.conf" /etc/systemd/system/phpsessionclean.timer.d/fogx.conf 644
    [[ $FILE_CHANGED -eq 1 ]] && systemctl_reload=1
    printf '# fogx: runs every 30 min, log failures only\n[Service]\nLogLevelMax=notice\n' >"$TMP_DIR/psc-service.conf"
    install_file "$TMP_DIR/psc-service.conf" /etc/systemd/system/phpsessionclean.service.d/fogx.conf 644
    [[ $FILE_CHANGED -eq 1 ]] && systemctl_reload=1
fi
[[ $systemctl_reload -eq 1 ]] && systemctl daemon-reload
# Debian's /etc/cron.d/php does nothing under systemd (the timer above does the
# work) but cron logs its session every 30 min. Diverted: cron ignores file
# names with a dot, and package updates write to the diverted name.
if [[ -e /etc/cron.d/php ]] && ! dpkg-divert --list /etc/cron.d/php | grep -q .; then
    dpkg-divert --local --quiet --rename --divert /etc/cron.d/php.fogx-off --add /etc/cron.d/php
    info "diverted   /etc/cron.d/php -> /etc/cron.d/php.fogx-off (no-op under systemd)"
fi

# ---------------------------------------------------------------- Copy to drive
# fogx-export: FogBackup downloads the files of a backup over HTTPS, to copy it
# to a drive of the PC (restored later without a server by FogBackup Rescue).
# The storage is mounted read only on /run/fogx/export by an automount on the
# first read and unmounted after 2 minutes without use: nothing runs when idle.
say "Copy to drive: fogx-export"
EXPORT_WEB=/var/www/html/fogx-export
if ! php -m 2>/dev/null | grep -qix curl; then
    warn "the PHP curl extension is missing: fogx-export cannot check access keys (apt install php-curl)"
fi
install_file "$HERE/fogx-export.php" "$EXPORT_WEB/index.php" 644
if [[ $STORAGE == nfs ]]; then
    export_what=$NFS_EXPORT_READ export_type=nfs
    export_options=ro,soft,timeo=600,retrans=3,vers=3,nosuid,nodev,noexec
else
    export_what=$IMAGES_DIR export_type=none export_options=bind,ro
fi
sed -e "s|@WHAT@|$export_what|g" -e "s|@TYPE@|$export_type|g" -e "s|@OPTIONS@|$export_options|g" \
    "$HERE/run-fogx-export.mount.in" >"$TMP_DIR/run-fogx-export.mount"
if grep -q '@[A-Z_]*@' "$TMP_DIR/run-fogx-export.mount"; then
    die "run-fogx-export.mount.in holds a marker that install.sh does not know"
fi
install_file "$TMP_DIR/run-fogx-export.mount" "$UNIT_DIR/run-fogx-export.mount" 644
mount_changed=$FILE_CHANGED
install_file "$HERE/run-fogx-export.automount" "$UNIT_DIR/run-fogx-export.automount" 644
if [[ $mount_changed -eq 1 || $FILE_CHANGED -eq 1 ]]; then
    systemctl daemon-reload
    # a changed source is used from the next read on
    if [[ $mount_changed -eq 1 ]] && systemctl is-active -q run-fogx-export.mount; then
        systemctl stop run-fogx-export.mount || warn "run-fogx-export.mount is busy: the new source is used once it is unmounted"
    fi
fi
systemctl enable -q --now run-fogx-export.automount
info "enabled    run-fogx-export.automount ($export_what, read only, on first read)"
if [[ -d /etc/apache2/conf-available ]]; then
    apache_changed=0
    if [[ -e /etc/apache2/mods-available/xsendfile.load ]]; then
        if [[ ! -e /etc/apache2/mods-enabled/xsendfile.load ]]; then
            a2enmod -q xsendfile
            apache_changed=1
        fi
    else
        warn "mod_xsendfile is not installed: fogx-export sends the files through PHP, slower (apt install libapache2-mod-xsendfile, then run install.sh again)"
    fi
    install_file "$HERE/fogx-export.conf" /etc/apache2/conf-available/fogx-export.conf 644
    [[ $FILE_CHANGED -eq 1 ]] && apache_changed=1
    if [[ ! -e /etc/apache2/conf-enabled/fogx-export.conf ]]; then
        a2enconf -q fogx-export
        apache_changed=1
    fi
    if [[ $apache_changed -eq 1 ]]; then
        apache2ctl configtest >/dev/null 2>&1 || die "Apache configuration test failed after enabling fogx-export.conf (apache2ctl configtest)"
        systemctl reload apache2
        info "reloaded   apache2 (fogx-export.conf)"
    fi
fi

# ---------------------------------------------------------------- other servers
say "Network boot on this LAN (fogx-proxy-check)"
sleep 2   # dnsmasq restarted above: let it listen again
set +e
check_out=$("$SBIN/fogx-proxy-check" 2>&1)
check_rc=$?
set -e
while IFS= read -r line; do info "$line"; done <<<"$check_out"
case $check_rc in
    0) ;;
    2) warn "another server answers network boot for unknown PCs: with several FOG servers on one LAN, every one must have PXE_FILTER=tasks (see $STATUS_DIR/proxies.json)" ;;
    *) warn "the check could not run (see above); it runs again every hour" ;;
esac

# ---------------------------------------------------------------- authority
# FogBackup ("Get from server") shows this fingerprint before trusting the server
say "Root authority of this server (compare with FogBackup)"
if fp_out=$(/usr/local/bin/fogx-fingerprint 2>&1); then
    while IFS= read -r line; do info "$line"; done <<<"$fp_out"
else
    warn "$fp_out"
fi

# ---------------------------------------------------------------- postinit scripts
if [[ $STORAGE == nfs ]]; then
    mkdir -p "$IMAGES_DIR"
    if ! mountpoint -q "$IMAGES_DIR"; then
        say "Mounting $NFS_EXPORT on $IMAGES_DIR"
        mount -t nfs -o rw,hard,vers=3 "$NFS_EXPORT" "$IMAGES_DIR"
        MOUNTED_HERE=$IMAGES_DIR
    fi
fi
[[ -d $IMAGES_DIR ]] || die "$IMAGES_DIR not found: is the storage node of FOG set up?"
POSTINIT="$IMAGES_DIR/dev/postinitscripts"
say "fogx for FOS: $POSTINIT"
mkdir -p "$POSTINIT"
# FOG ships its own fog.postinit (a template that does nothing): keep it once.
if [[ -f $POSTINIT/fog.postinit && ! -e $POSTINIT/fog.postinit.before-fogx ]] \
   && ! grep -q 'fogx' "$POSTINIT/fog.postinit"; then
    cp -p "$POSTINIT/fog.postinit" "$POSTINIT/fog.postinit.before-fogx"
    info "kept       $POSTINIT/fog.postinit.before-fogx (FOG's original)"
fi
install_file "$EXT_DIR/fog.postinit" "$POSTINIT/fog.postinit" 755
install_file "$EXT_DIR/fogx.sh" "$POSTINIT/fogx.sh" 755

say "Done. fogx is used from the next FOG task on; nothing else to restart."
