#!/bin/bash
# fogx-rescue — restores a FogBackup backup WITHOUT a network or a FOG server:
# away from the office, FOG server out of reach or down.
#
# Started at boot by the "FogBackup Rescue" ISO (USB stick, Ventoy). The
# backups are FOG image folders copied as they are (d1.partitions, d1.fogx,
# d1pN.img = partclone compressed with zstd), on a USB SSD or on a partition
# of ANOTHER disk of the PC to restore.
#
# Same rules as fogx in FOS: this script loads fogx.sh and calls its
# functions (choice of the disk, comparison with the disk, table of a blank
# or smaller disk, data partitions, UEFI entry). Only the FOS commands are
# redone here, identically (zstd | partclone.restore, ntfsresize).
#
# Safeguards:
#   - every partition that holds backups is mounted READ ONLY;
#   - the disk that holds the chosen backup is never a target, except for a
#     "same disk" restore, where its partition is not rewritten;
#   - every file is checked (zstd -t) BEFORE the first write;
#   - nothing is written without confirmation; erasing a disk asks twice.

FOGX_LIB="${FOGX_LIB:-/usr/local/lib/fogx/fogx.sh}"
LOG=/tmp/fogx-rescue.log
SRC_ROOT=/run/fogx-rescue
RESCUE_VERSION=3
TITLE="FogBackup Rescue $RESCUE_VERSION"

# shellcheck source=/dev/null
source "$FOGX_LIB" || { echo "fogx.sh not found: $FOGX_LIB"; exit 1; }

# ------------------------------------------------ FOS functions expected
# fogx.sh calls these FOS functions; here they print and stop

handleError() {
    echo
    echo -e " !! $*"
    echo
    echo " Restore stopped."
    exit 1
}
handleWarning() { echo -e " !  $*"; }
dots() { printf ' * %s... ' "$1"; }
checkStatus() {
    if [[ $1 -eq 0 ]]; then
        [[ $2 == silent ]] || echo "Done"
    else
        echo "Failed"
        handleError "$3"
    fi
}

# ---------------------------------------------------------------- interface

ui_msg() { dialog --backtitle "$TITLE" --title "$1" --msgbox "$2" 0 0; }
ui_yesno() { dialog --backtitle "$TITLE" --title "$1" --defaultno --yesno "$2" 0 0; }

gb() { awk -v b="$1" 'BEGIN { if (b < 1e9) printf "%.0f MB", b / 1e6; else printf "%.1f GB", b / 1e9 }'; }

# Model and size of a disk, for display
disk_label() {
    echo "$(lsblk -dno MODEL "$1" 2>/dev/null | xargs), $(gb "$(blockdev --getsize64 "$1" 2>/dev/null)")"
}

# ------------------------------------------------------ looking for backups

# Mounts partition $1 read only on $2; 0 if mounted
mount_ro() {
    local dev="$1" dir="$2" fs
    fs=$(blkid -po value -s TYPE "$dev" 2>/dev/null)
    mkdir -p "$dir"
    case $fs in
        ntfs)
            # ntfs-3g mounts read only a Windows that is hibernated or was
            # shut down with fast startup; ntfs3 (kernel) as a fallback
            ntfs-3g -o ro "$dev" "$dir" 2>/dev/null || mount -t ntfs3 -o ro,force "$dev" "$dir" 2>/dev/null
            ;;
        ext2|ext3|ext4)
            # noload: no journal replay, hence no write at all
            mount -t "$fs" -o ro,noload "$dev" "$dir" 2>/dev/null
            ;;
        exfat|vfat|btrfs|xfs)
            mount -t "$fs" -o ro "$dev" "$dir" 2>/dev/null
            ;;
        *)
            return 1
            ;;
    esac
}

# Backups found: indexed arrays
declare -a B_DIR=() B_DEV=() B_DISK=() B_NUM=() B_WHEN=() B_BYTES=() B_OK=()

scan_backups() {
    local dev disk dir mnt meta d n missing
    B_DIR=(); B_DEV=(); B_DISK=(); B_NUM=(); B_WHEN=(); B_BYTES=(); B_OK=()
    # every partition with a file system, plus the disks without a table
    # (stick or SSD formatted as a whole); partitions already mounted (the
    # live system itself) are left alone
    for dev in $(lsblk -lnpo NAME,FSTYPE,MOUNTPOINTS | awk -v r="$SRC_ROOT/" '$2 ~ /^(ntfs|exfat|vfat|ext[234]|btrfs|xfs)$/ && (NF == 2 || index($3, r) == 1) { print $1 }'); do
        mnt="$SRC_ROOT/$(basename "$dev")"
        mountpoint -q "$mnt" || mount_ro "$dev" "$mnt" || continue
        disk=$(lsblk -dno PKNAME "$dev" 2>/dev/null)
        [[ -n $disk ]] && disk="/dev/$disk" || disk="$dev"
        while IFS= read -r meta; do
            d=$(dirname "$meta")
            [[ -r $d/d1.partitions ]] || continue
            missing=""
            for n in $(fogx_meta_get "$meta" included); do
                [[ -r $d/d1p$n.img ]] || missing="$missing $n"
            done
            B_DIR+=("$d")
            B_DEV+=("$dev")
            B_DISK+=("$disk")
            n=$(lsblk -no PARTN "$dev" 2>/dev/null | xargs)
            B_NUM+=("${n:-0}")
            B_WHEN+=("$(fogx_meta_get "$meta" captured)")
            B_BYTES+=("$(du -cb "$d"/d1p*.img 2>/dev/null | tail -1 | cut -f1)")
            B_OK+=("${missing:-ok}")
        done < <(find "$mnt" -maxdepth 4 -name d1.fogx -type f 2>/dev/null)
        # no backup here: unmount right away, so that no disk stays busy for
        # nothing (a target disk that is mounted cannot be erased)
        [[ " ${B_DEV[*]} " == *" $dev "* ]] || umount "$mnt" 2>/dev/null
    done
}

# Unmounts everything but the chosen source $1 (mount point)
unmount_others() {
    local m
    for m in "$SRC_ROOT"/*; do
        [[ $m == "$1" ]] && continue
        mountpoint -q "$m" && umount "$m" 2>/dev/null
    done
}

# ------------------------------------------------------------------ steps

choose_backup() {
    local i items=() label
    while :; do
        dialog --backtitle "$TITLE" --infobox "Looking for backups on every disk (read only)..." 3 60
        scan_backups
        if [[ ${#B_DIR[@]} -eq 0 ]]; then
            dialog --backtitle "$TITLE" --title "No backup found" --yes-label "Search again" --no-label "Shell" --yesno \
"No FogBackup backup was found on the disks of this PC.

Plug in the drive that holds the backups (USB SSD), wait a few seconds, then search again." 0 0 || return 1
            continue
        fi
        items=()
        # most recent first
        for i in $(for i in "${!B_DIR[@]}"; do echo "${B_WHEN[$i]} $i"; done | sort -r | awk '{ print $2 }'); do
            label="$(basename "${B_DIR[$i]}")  ${B_WHEN[$i]/T/ }  $(gb "${B_BYTES[$i]}")  on $(disk_label "${B_DISK[$i]}")"
            [[ ${B_OK[$i]} == ok ]] || label="$label  [INCOMPLETE]"
            items+=("$i" "$label")
        done
        CHOICE=$(dialog --backtitle "$TITLE" --title "Backups found" --cancel-label "Search again" \
            --extra-button --extra-label "Shell" --menu \
            "Choose the backup to restore. The disks that hold backups are only read." 0 0 0 "${items[@]}" 3>&1 1>&2 2>&3)
        case $? in
            0) ;;
            3) return 1 ;;
            *) continue ;;
        esac
        if [[ ${B_OK[$CHOICE]} != ok ]]; then
            ui_msg "Incomplete backup" "Files are missing in ${B_DIR[$CHOICE]}: partitions ${B_OK[$CHOICE]}.\n\nCopy this backup again, or choose another one."
            continue
        fi
        return 0
    done
}

# Internal disks that can receive Windows: those of fogx_list_disks (USB and
# removable disks left out), except what is not a real writable disk:
# /dev/mapper/ventoy (the ISO as seen by Ventoy), loop devices, read only
target_disks() {
    local d
    for d in $(fogx_list_disks internal); do
        [[ $(lsblk -dno TYPE "$d" 2>/dev/null) == disk ]] || continue
        [[ $(lsblk -dno RO "$d" 2>/dev/null | xargs) == 0 ]] || continue
        echo "$d"
    done
}

# Target disk, same rules as fogx's getHardDisk: the original disk of the
# backup, otherwise the only blank disk; otherwise the user chooses.
# The disk of the source is left out, unless it is the original disk.
choose_target() {
    local d img_id wn wguid matches="" blank="" cands="" items=()
    local internal=$(target_disks)
    img_id=$(awk '/^label-id:/ { print tolower($2); exit }' "$DUMP")
    wn=$(fogx_meta_get "$META" windows)
    [[ -n $wn ]] && wguid=$(fogx_dump_field "$DUMP" "$wn" uuid)
    for d in $internal; do
        if [[ -n $img_id && $(fogx_disk_id "$d") == "$img_id" ]] || { [[ -n $wguid ]] && fogx_disk_has_part "$d" "$wguid"; }; then
            matches="$matches $d"
        fi
        [[ $d == "$SRC_DISK" ]] && continue
        cands="$cands $d"
        fogx_disk_blank "$d" && blank="$blank $d"
    done
    matches=$(fogx_trim $matches)
    blank=$(fogx_trim $blank)
    cands=$(fogx_trim $cands)
    if [[ $(echo $matches | wc -w) -eq 1 ]]; then
        TARGET="$matches"
        TARGET_HOW="disk of the backup"
        return 0
    fi
    if [[ -z $matches && $(echo $blank | wc -w) -eq 1 ]]; then
        TARGET="$blank"
        TARGET_HOW="only blank disk"
        return 0
    fi
    if [[ -z $cands ]]; then
        ui_msg "No disk to restore to" "The only internal disk of this PC holds the backup itself.\n\nPut the backup on a USB drive, or install the disk that will receive Windows."
        return 1
    fi
    for d in $cands; do
        items+=("$d" "$(disk_label "$d"), id $(fogx_disk_id "$d" | sed 's/^$/none/'), $(lsblk -lno TYPE "$d" | grep -c part) partitions")
    done
    TARGET=$(dialog --backtitle "$TITLE" --title "Which disk receives Windows?" --menu \
"Nothing says which disk receives Windows (several disks fit, or none is the disk of the backup and none is blank).

The disk that holds the backup is not listed." 0 0 0 "${items[@]}" 3>&1 1>&2 2>&3) || return 1
    TARGET_HOW="chosen by you"
}

# Summary of the restore; sets MODE to inplace or new
plan_restore() {
    local state n line role src_n
    fogx_check_target "$TARGET" "$DUMP" "$INCLUDED"
    state=$?
    if [[ $(awk '/^sector-size:/ { print $2 }' "$DUMP") != "$(blockdev --getss "$TARGET")" ]]; then
        ui_msg "Disk not supported" "The sector size of $TARGET differs from the backup's.\n\nNothing was written."
        return 1
    fi
    if [[ $TARGET == "$SRC_DISK" ]]; then
        # the backup is on the Windows disk itself (D:): only the "same
        # disk" restore, without touching the source partition
        src_n="$SRC_NUM"
        if [[ $state -ne 0 ]] || fogx_in_list "$src_n" "$INCLUDED"; then
            ui_msg "Not possible from this disk" "The backup is on $TARGET, the disk to restore, and this disk no longer matches the backup.\n\nCopy the backup to a USB drive or another disk first.\n\nNothing was written."
            return 1
        fi
    fi
    case $state in
        0)
            MODE=inplace
            ;;
        1)
            dialog --backtitle "$TITLE" --title "This disk does not match the backup" --defaultno \
                --yes-label "Erase it" --no-label "Cancel" --yesno \
"$TARGET ($(disk_label "$TARGET")) is not laid out like the backup:$(echo -e "$fogx_mismatch")

To restore anyway, the WHOLE disk can be erased and rebuilt like the backup.
Its data partitions are then lost (recreated empty)." 0 0 || return 1
            MODE=new
            fogx_grow_parts=""
            ;;
        2)
            MODE=new
            ;;
    esac
    if [[ $MODE == new ]]; then
        local ss=$(blockdev --getss "$TARGET")
        local total=$(( $(blockdev --getsize64 "$TARGET") / ss ))
        NEWTABLE=/tmp/fogx.new.partitions
        fogx_windows_grown=0
        fogx_data_grown=""
        if ! fogx_build_new_table "$DUMP" "$META" "$TARGET" "$total" "$NEWTABLE" >/tmp/fogx.table.txt; then
            ui_msg "Cannot restore to this disk" "$fogx_error\n\nNothing was written."
            return 1
        fi
    fi
    # partitions to extend after the restore (same rule as fogx)
    local w=$(fogx_meta_get "$META" windows)
    if [[ -n $(fogx_meta_get "$META" shrunk) || ${fogx_windows_grown:-0} -eq 1 ]]; then
        fogx_in_list "$w" "$fogx_grow_parts" || fogx_grow_parts=$(fogx_trim $fogx_grow_parts $w)
    fi
    for n in $fogx_data_grown; do
        fogx_in_list "$n" "$fogx_grow_parts" || fogx_grow_parts=$(fogx_trim $fogx_grow_parts $n)
    done
    # text of the summary
    SUMMARY="Backup:  $(basename "$BACKUP")  (${WHEN/T/ })
Disk:    $TARGET  $(disk_label "$TARGET")  [$TARGET_HOW]
"
    if [[ $MODE == inplace ]]; then
        SUMMARY+="Mode:    same disk, partition table kept
"
    else
        SUMMARY+="Mode:    WHOLE DISK ERASED and rebuilt like the backup
"
    fi
    SUMMARY+="
Written:"
    for n in $INCLUDED; do
        role=$(fogx_meta_get "$META" "part.$n.role")
        SUMMARY+="
  partition $n  $role  $(gb "$(fogx_meta_get "$META" "part.$n.bytes")")"
    done
    if [[ $MODE == inplace ]]; then
        line=$(fogx_trim $(fogx_meta_get "$META" excluded) $fogx_skip_parts)
        [[ -n $line ]] && SUMMARY+="

Not touched: partitions $line (data)"
    else
        [[ -n $fogx_new_data ]] && SUMMARY+="

Recreated EMPTY: partitions $fogx_new_data (data)"
    fi
    [[ -n $fogx_grow_parts ]] && SUMMARY+="
Extended after restore: partitions $fogx_grow_parts"
    return 0
}

# Checks every file before the first write
verify_files() {
    local n f i=0 count=$(echo $INCLUDED | wc -w)
    echo
    echo "=== Checking the backup files (nothing is written yet)"
    for n in $INCLUDED; do
        i=$((i + 1))
        f="$BACKUP/d1p$n.img"
        echo " * [$i/$count] $(basename "$f")  $(gb "$(stat -c %s "$f")")"
        zstd -t -q --progress "$f" || handleError "$f is damaged (zstd check failed).\n   Nothing was written to the disk. Copy this backup again."
    done
}

# The restore: the only writes of this script
run_restore() {
    local n dev out i=0 count=$(echo $INCLUDED | wc -w)
    local fs
    echo
    echo "=== Restoring to $TARGET ($(disk_label "$TARGET"))"
    if [[ -n $(lsblk -lno MOUNTPOINTS "$TARGET" | xargs) ]]; then
        handleError "a partition of $TARGET is in use:\n$(lsblk -lno NAME,MOUNTPOINTS "$TARGET")\n   Nothing was written."
    fi
    if [[ $MODE == new ]]; then
        cat /tmp/fogx.table.txt
        dots "Erasing the partition table"
        sgdisk -Z "$TARGET" >/tmp/fogx.out 2>&1
        [[ $? -le 2 ]] && echo "Done" || { echo "Failed"; handleError "sgdisk: $(cat /tmp/fogx.out)"; }
        wipefs -aq "$TARGET" >/dev/null 2>&1
        dots "Writing the partition table"
        out=$(flock "$TARGET" sfdisk -q "$TARGET" <"$NEWTABLE" 2>&1)
        checkStatus $? "done" "sfdisk could not create the partition table\n$out"
        partprobe "$TARGET" >/dev/null 2>&1
        udevadm settle
        fogx_format_data "$TARGET" "$META"
    fi
    for n in $INCLUDED; do
        i=$((i + 1))
        dev=$(fogx_part_path "$TARGET" "$n")
        [[ -b $dev ]] || { udevadm settle; sleep 2; }
        [[ -b $dev ]] || handleError "$dev does not exist"
        echo
        echo " * [$i/$count] partition $n ($(fogx_meta_get "$META" "part.$n.role")) → $dev"
        # as in FOS: zstdmt -dc | partclone.restore --ignore_crc -O <target> -f 1
        zstd -dc -T0 "$BACKUP/d1p$n.img" | partclone.restore --ignore_crc -O "$dev" -f 1
        out="${PIPESTATUS[*]}"
        [[ $out == "0 0" ]] || handleError "restoring partition $n failed (exit codes: $out).\n   The disk is incomplete: run the restore again."
    done
    for n in $fogx_grow_parts; do
        dev=$(fogx_part_path "$TARGET" "$n")
        fs=$(blkid -po value -s TYPE "$dev" 2>/dev/null)
        [[ $fs == ntfs ]] || continue
        dots "Extending NTFS $dev to its partition"
        yes | ntfsresize "$dev" -fbP >/tmp/fogx.out 2>&1
        checkStatus $? "done" "ntfsresize: $(cat /tmp/fogx.out)"
        ntfsfix -d "$dev" >/dev/null 2>&1
    done
    fogx_efi_boot_entry "$TARGET" "$META"
    sync
    echo
    echo "=== Restore finished"
}

# ------------------------------------------------------------------ main

main() {
    [[ $EUID -eq 0 ]] || { echo "Run as root."; exit 1; }
    while :; do
        # to the shell: clean screen and no disk mounted any more
        choose_backup || { unmount_others ""; clear; return 1; }
        BACKUP="${B_DIR[$CHOICE]}"
        SRC_DEV="${B_DEV[$CHOICE]}"
        SRC_DISK="${B_DISK[$CHOICE]}"
        SRC_NUM="${B_NUM[$CHOICE]}"
        WHEN="${B_WHEN[$CHOICE]}"
        META="$BACKUP/d1.fogx"
        DUMP="$BACKUP/d1.partitions"
        fogx_restore_data=0
        fogx_effective_parts "$META"
        if [[ -n $fogx_skip_parts ]]; then
            ui_yesno "Data partitions in this backup" \
"This backup also holds data partitions: $fogx_skip_parts.

Restore them too? Their current content on the disk is then REPLACED.
No: they are left as they are (or recreated empty on an erased disk)." && { fogx_restore_data=1; fogx_effective_parts "$META"; }
        fi
        INCLUDED="$fogx_eff_included"
        choose_target || continue
        plan_restore || continue
        ui_yesno "Restore?" "$SUMMARY

Restore now?" || continue
        if [[ $MODE == new ]]; then
            ui_yesno "Last check" "EVERYTHING on $TARGET ($(disk_label "$TARGET")) is erased.

Erase it and restore?" || continue
        fi
        unmount_others "$SRC_ROOT/$(basename "$SRC_DEV")"
        clear
        ( verify_files && run_restore ) 2>&1 | tee -a "$LOG"
        if [[ ${PIPESTATUS[0]} -eq 0 ]]; then
            echo
            # the live system is in memory (toram): removing the sticks no
            # longer harms it, but the simplest is still to remove them
            # during the restart
            read -rp " Restore finished. Press Enter to restart, then remove the USB drives while the PC restarts." _
            systemctl reboot
            # reboot returns at once: do not start the search again
            exit 0
        else
            echo
            read -rp " Press Enter to go back to the menu (log: $LOG)." _
        fi
    done
}

main "$@"
