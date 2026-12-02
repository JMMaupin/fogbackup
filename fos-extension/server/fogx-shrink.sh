#!/bin/bash
# fogx-shrink — creates, on the server, a shrunk variant of a fogx image so
# that it can be restored to a smaller disk. The backed-up PC is never
# touched: everything is done on a copy, in a sparse file in the image store.
#
#   sudo fogx-shrink <image>          creates the image <image>-small
#
# Steps:
#   1. extracts FOS (FOG's init.xz) to use exactly its tools
#      (partclone 0.3.x, ntfsresize, zstdmt): the image produced is read back
#      by FOS without surprises;
#   2. restores the Windows partition of the image into a sparse file of the
#      original size (in the image store);
#   3. shrinks its filesystem to the used size + margin (ntfsresize);
#   4. captures it again in the FOS format (partclone.ntfs → zstdmt --rsyncable);
#      the other files of the image are hard links (no space used);
#   5. checks the image (partclone.chkimg), completes d1.fogx (shrunk=1,
#      part.N.fs_bytes) and registers the image in FOG (copy of the settings).
#
# The image store comes from /etc/fogx/fogx.conf (written by install.sh):
#   STORAGE=local  images in IMAGES_DIR on this server (FOG's /images);
#   STORAGE=nfs    NFS_EXPORT (the NAS share) is mounted on IMAGES_DIR if needed.
#
# Messages and identifiers in English.

set -euo pipefail

FOGX_CONF="/etc/fogx/fogx.conf"
FOS="/var/lib/fogx/fos"
INIT="/var/www/fog/service/ipxe/init.xz"
WORKDIR_NAME=".fogx-work"
MARGIN_MIN=$((1024 * 1024 * 1024))   # minimum margin: 1 GiB
MARGIN_PCT=5                        # or 5 % of the used size if larger

FAIL_MSG=""
die() { FAIL_MSG="$*"; echo "fogx-shrink: $*" >&2; exit 1; }
log() { echo "[$(date +%H:%M:%S)] $*"; }

[[ $EUID -eq 0 ]] || die "must be run with sudo"
[[ $# -eq 1 ]] || die "usage: fogx-shrink <image>"
IMG="$1"
NEW="${IMG}-small"
[[ $IMG =~ ^[A-Za-z0-9._-]+$ ]] || die "invalid image name: $IMG"

# ---------------------------------------------------------------- site settings
[[ -r $FOGX_CONF ]] || die "$FOGX_CONF not found: run fos-extension/server/install.sh first"
# shellcheck source=/dev/null
. "$FOGX_CONF"
STORAGE=${STORAGE:-local}
IMAGES_DIR=${IMAGES_DIR:-/images}
NFS_EXPORT=${NFS_EXPORT:-}
case $STORAGE in
    local) ;;
    nfs) [[ -n $NFS_EXPORT ]] || die "STORAGE=nfs but NFS_EXPORT is empty in $FOGX_CONF" ;;
    *) die "STORAGE=$STORAGE in $FOGX_CONF: expected local or nfs" ;;
esac
MNT="$IMAGES_DIR"

# ---------------------------------------------------------------- progress
# Published for FogBackup ("Restore another PC") on the web server of the FOG
# server:
#   https://<server>/fogx-status/<image>.json
# { image, state: running|done|failed, step, percent (0-100), message, started, updated }
# Only holds the image name and the progress. Steps and weights:
#   restore 40 %, shrink 10 %, capture 35 %, verify 13 %, register 2 %.
STATUS_DIR=/var/www/html/fogx-status
STATUS="$STATUS_DIR/$IMG.json"
STARTED=$(date -Iseconds)
STEP="start"
MON_PID=""
mkdir -p "$STATUS_DIR"
chmod 755 "$STATUS_DIR"

json_str() { printf '%s' "$1" | sed 's/\\/\\\\/g; s/"/\\"/g' | tr -d '\n\r'; }
status() {   # status <state> <step> <percent> <message>
    local tmp="$STATUS.tmp.$$"
    printf '{"image":"%s","state":"%s","step":"%s","percent":%s,"message":"%s","started":"%s","updated":"%s"}\n' \
        "$IMG" "$1" "$2" "$3" "$(json_str "$4")" "$STARTED" "$(date -Iseconds)" >"$tmp"
    chmod 644 "$tmp"
    mv -f "$tmp" "$STATUS"
}

# Progress of a long step, updated every 3 s in the background:
#   monitor <step> <base %> <span %> <message> read  <file read>      (read position)
#   monitor <step> <base %> <span %> <message> write <file written> <expected size>
monitor() {
    local step=$1 base=$2 span=$3 msg=$4 mode=$5 file=$6 expected=${7:-0}
    local total pos pid fd
    # the chroot process opens the file through the bind mount ($FOS/images):
    # compare the end of the path, relative to the image store
    local rel="${file#"$MNT"/}"
    [[ $mode == read ]] && total=$(stat -c %s "$file") || total=$expected
    (( total > 0 )) || total=1
    (
        while sleep 3; do
            pos=0
            if [[ $mode == read ]]; then
                # read position of the file in the process that opened it
                for fd in /proc/[0-9]*/fd/*; do
                    [[ $(readlink "$fd" 2>/dev/null) == *"/$rel" ]] || continue
                    pid=${fd#/proc/}; pid=${pid%%/*}
                    pos=$(awk '/^pos:/ { print $2 }' "/proc/$pid/fdinfo/${fd##*/}" 2>/dev/null || echo 0)
                    break
                done
            else
                pos=$(stat -c %s "$file" 2>/dev/null || echo 0)
            fi
            local pct=$(( base + span * pos / total ))
            (( pct > base + span - 1 )) && pct=$(( base + span - 1 ))
            status running "$step" "$pct" "$msg"
        done
    ) &
    MON_PID=$!
}
unmonitor() { [[ -n $MON_PID ]] && kill "$MON_PID" 2>/dev/null; wait "$MON_PID" 2>/dev/null || true; MON_PID=""; }
step() { unmonitor; STEP=$1; status running "$1" "$2" "$3"; }

# Log that can be followed during the work: tail -f /var/log/fogx-shrink.log
LOG=/var/log/fogx-shrink.log
exec > >(tee -a "$LOG") 2>&1
echo "===== $(date '+%Y-%m-%d %H:%M:%S') fogx-shrink $IMG"

LOOP=""
CLEAN_BINDS=0
DONE=0
cleanup() {
    local rc=$?
    set +e
    unmonitor
    if [[ $rc -eq 0 ]]; then
        status done done 100 "Reduced copy ready: $NEW"
    elif [[ -d $STATUS_DIR && -n ${IMG:-} ]]; then
        # message shown by FogBackup; the details are in the log
        status failed "$STEP" 0 "Failed at step \"$STEP\". Details in /var/log/fogx-shrink.log on the FOG server."
    fi
    # failure: no half-made variant
    [[ $DONE -eq 0 && -n ${DST:-} && -d ${DST:-} ]] && rm -rf "$DST"
    if [[ $CLEAN_BINDS -eq 1 ]]; then
        umount "$FOS/images" "$FOS/dev" "$FOS/proc" "$FOS/sys" 2>/dev/null
    fi
    [[ -n $LOOP ]] && losetup -d "$LOOP" 2>/dev/null
    [[ -n ${WORK:-} ]] && rm -rf "$WORK"
}
trap cleanup EXIT
step start 0 "Starting"

# 1. image store (read-write): the NAS share is mounted when STORAGE=nfs
if [[ $STORAGE == nfs ]]; then
    mkdir -p "$MNT"
    if ! mountpoint -q "$MNT"; then
        log "mounting $NFS_EXPORT on $MNT"
        mount -t nfs -o rw,hard,vers=3 "$NFS_EXPORT" "$MNT"
    fi
fi
[[ -d $MNT ]] || die "image store $MNT not found"
SRC="$MNT/$IMG"
DST="$MNT/$NEW"
META="$SRC/d1.fogx"
[[ -r $META ]] || die "$META not found: this is not a fogx image"
[[ -z $(awk -F= '$1 == "shrunk" { print $2 }' "$META") ]] || die "$IMG is already a shrunk image"
[[ -e $DST ]] && die "$DST already exists (delete the old variant first)"

meta_get() { awk -F= -v k="$1" '$1 == k { sub(/^[^=]*=/, ""); print; exit }' "$META"; }
W=$(meta_get windows)
[[ -n $W ]] || die "Windows partition unknown in d1.fogx"
WBYTES=$(meta_get "part.$W.bytes")
WFS=$(meta_get "part.$W.fs")
[[ $WFS == ntfs ]] || die "the Windows partition is not NTFS ($WFS)"
WIMG="$SRC/d1p$W.img"
[[ -r $WIMG ]] || die "$WIMG not found"

# 2. extracted FOS (done again if init.xz has changed)
mkdir -p "$(dirname "$FOS")"
STAMP="$FOS/.init.sha256"
SUM=$(sha256sum "$INIT" | cut -d' ' -f1)
if [[ ! -x $FOS/usr/sbin/partclone.ntfs || $(cat "$STAMP" 2>/dev/null) != "$SUM" ]]; then
    log "extracting FOS from $INIT"
    rm -rf "$FOS.tmp"
    mkdir -p "$FOS.tmp"
    (cd "$FOS.tmp" && xz -dc "$INIT" | cpio -idm --quiet 2>/dev/null)
    rm -rf "$FOS"
    mv "$FOS.tmp" "$FOS"
    echo "$SUM" >"$STAMP"
fi
mkdir -p "$FOS/images" "$FOS/dev" "$FOS/proc" "$FOS/sys"
mount --bind /dev "$FOS/dev"
mount -t proc proc "$FOS/proc"
mount -t sysfs sys "$FOS/sys"
mount --bind "$MNT" "$FOS/images"
CLEAN_BINDS=1
fos() { chroot "$FOS" /bin/bash -c "$1"; }

# 3. restore into a sparse file
WORK="$MNT/$WORKDIR_NAME/$IMG"
mkdir -p "$WORK"
RAW="$WORK/p$W.raw"
truncate -s "$WBYTES" "$RAW"
LOOP=$(losetup -f --show "$RAW")
log "restoring partition $W ($((WBYTES / 1000000000)) GB) into $RAW ($LOOP)"
step restore 1 "Unpacking the Windows partition"
# read in the chroot under /images, seen here under $MNT: same file
monitor restore 1 39 "Unpacking the Windows partition" read "$WIMG"
fos "set -o pipefail; zstdmt -dc '/images/$IMG/d1p$W.img' | partclone.restore -q --ignore_crc -O '$LOOP'" \
    || die "partclone restore failed"

# 4. shrink
step shrink 40 "Shrinking the Windows file system"
# no measurable progress: heartbeat only (the page knows that the script is alive)
monitor shrink 40 10 "Shrinking the Windows file system" write /nonexistent 1
INFO=$(fos "ntfsresize --info --force --no-progress-bar '$LOOP'" 2>&1) || die "ntfsresize --info: $INFO"
MIN=$(echo "$INFO" | awk '/You might resize at/ { print $5 }')
[[ -n $MIN ]] || die "minimum size not found:\n$INFO"
MARGIN=$((MIN * MARGIN_PCT / 100))
[[ $MARGIN -lt $MARGIN_MIN ]] && MARGIN=$MARGIN_MIN
TARGET=$(( (MIN + MARGIN + 1048575) / 1048576 * 1048576 ))
if [[ $TARGET -ge $WBYTES ]]; then
    die "nothing to gain: used size + margin ($TARGET) >= partition ($WBYTES)"
fi
log "shrinking the filesystem: $((MIN / 1000000)) MB used, target $((TARGET / 1000000)) MB"
fos "ntfsresize --force --no-action --no-progress-bar --size $TARGET '$LOOP'" >/dev/null 2>&1 \
    || die "trial shrink refused by ntfsresize"
fos "yes | ntfsresize --force --no-progress-bar --size $TARGET '$LOOP'" >"$WORK/ntfsresize.log" 2>&1 \
    || die "shrink failed (see $WORK/ntfsresize.log)"
# ntfsresize marks the volume "to be checked": partclone would refuse to read it.
# FOS does the same after its own shrinks (resetFlag: ntfsfix -b -d).
fos "ntfsfix -b -d '$LOOP'" >/dev/null 2>&1 || die "ntfsfix could not clear the check flag"

# the device now only shows the shrunk filesystem
losetup -d "$LOOP"
LOOP=$(losetup -f --show --sizelimit "$TARGET" "$RAW")

# 5. new image: hard links + Windows partition captured again
mkdir "$DST"
for f in "$SRC"/*; do
    b=$(basename "$f")
    [[ $b == "d1p$W.img" || $b == "d1.fogx" ]] && continue
    ln "$f" "$DST/$b"
done
log "capturing the shrunk partition to $DST/d1p$W.img"
step capture 50 "Packing the reduced partition"
# expected size ≈ that of the original image (same data, same compression)
monitor capture 50 35 "Packing the reduced partition" write "$DST/d1p$W.img" "$(stat -c %s "$WIMG")"
fos "set -o pipefail; partclone.ntfs -q -c -s '$LOOP' -o - | zstdmt -q --rsyncable --ultra -6 > '/images/$NEW/d1p$W.img'" \
    || die "partclone capture failed"
log "checking the image"
step verify 85 "Checking the new backup"
monitor verify 85 13 "Checking the new backup" read "$DST/d1p$W.img"
fos "set -o pipefail; zstdmt -dc '/images/$NEW/d1p$W.img' | partclone.chkimg -s -" >"$WORK/chkimg.log" 2>&1 \
    || die "the new image cannot be read"
step register 98 "Registering the backup in FOG"
{
    cat "$META"
    echo "shrunk=1"
    echo "shrunk_from=$IMG"
    echo "shrunk_date=$(date +%Y-%m-%dT%H:%M:%S)"
    echo "part.$W.fs_bytes=$TARGET"
} >"$DST/d1.fogx"
chmod -R 775 "$DST" 2>/dev/null || true
DONE=1

# 6. registration in FOG (copy of the settings of the source image)
SIZE=$(du -sb "$DST" | cut -f1)
mysql fog <<SQL
INSERT INTO images (imageName,imageDesc,imagePath,imageProtect,imageMagnetUri,imageDateTime,imageCreateBy,imageBuilding,imageSize,imageTypeID,imagePartitionTypeID,imageOSID,imageFormat,imageCompress,imageEnabled,imageReplicate,imageServerSize,imageSectorSize,imageArchID)
SELECT '$NEW', CONCAT('Shrunk copy of $IMG (fogx-shrink, Windows filesystem $((TARGET / 1000000000)) GB) for smaller disks. ', imageDesc), '$NEW', imageProtect, '', NOW(), 'fogx-shrink', 0, '', imageTypeID, imagePartitionTypeID, imageOSID, imageFormat, imageCompress, 1, imageReplicate, $SIZE, imageSectorSize, imageArchID
FROM images WHERE imageName='$IMG';
INSERT INTO imageGroupAssoc (igaImageID,igaStorageGroupID,igaPrimary)
SELECT i.imageID, a.igaStorageGroupID, a.igaPrimary FROM images i, imageGroupAssoc a, images s
WHERE i.imageName='$NEW' AND s.imageName='$IMG' AND a.igaImageID=s.imageID;
SQL
log "done: image $NEW (Windows filesystem $((TARGET / 1000000)) MB instead of $((WBYTES / 1000000)) MB)"
