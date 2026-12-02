#!/bin/bash
# fogx.sh — FOS extension (FOG 1.6.1): backs up "Windows and system
# partitions", without the data partitions, the way Paragon does.
#
# Loaded at the end of /usr/share/fog/lib/funcs.sh (line added in RAM by
# postinitscripts/fog.postinit): fog.upload and fog.download are separate
# processes that read funcs.sh again, so that is where to hook in.
# When loaded, this file only defines functions.
#
# CAPTURE — enabled by the host kernel argument  fogx=os
#   (FOG → Hosts → the host → Host Kernel Arguments), with an image of type
#   "Multiple Partition Image - Single Disk (Not Resizable)" + "Everything".
#   - classifies each partition: efi, msr, recovery, system (System Reserved
#     of an MBR disk), windows (NTFS holding Windows\System32\config\SYSTEM),
#     data (everything else);
#   - captures everything except "data"; data partitions are neither read,
#     nor shrunk, nor checked (BitLocker included);
#   - exception, on request: fogx_data=<GUID>[,<GUID>] adds these data
#     partitions (unique GPT partition GUID, PARTUUID) to the capture;
#     single-use argument, removed by fogx-clear-wipe after the task;
#   - writes d1.fogx (roles, labels, minimum size of Windows) into the image;
#   - fogx_parts=1,2,3,4 forces the list to capture (no detection).
#   The source disk is never modified (NTFS mounted read-only).
#
# RESTORE — enabled when the image contains d1.fogx
#   - original disk (same Windows and system partitions: same number,
#     same start, same type, same GUID, size at least equal): the table is
#     not rewritten, only these partitions are restored; a partition
#     enlarged since the capture is extended again (ntfsresize); D: untouched;
#   - blank disk (no partition, no filesystem): table recreated (same
#     GUIDs), data partitions formatted empty (quick NTFS, same volume
#     name). Disk of the same size (within 1 GiB): original table, last data
#     partition extended to the end. Larger disk, or smaller with a shrunk
#     image (fogx-shrink): Windows and data share the space in proportion,
#     Recovery keeps its size, Windows is enlarged (without data, it takes
#     all the space);
#   - data partitions present in the image (fogx_data at capture): restored
#     only with fogx_restore_data=1 (single use); otherwise they are handled
#     as not backed up (untouched, or recreated empty);
#   - any other case: STOP, nothing is written. Host arguments to force it:
#       fogx_force=1  accepts different partition GUIDs (cloned disk);
#       fogx_wipe=1   erases the disk and handles it as a blank disk
#                     (data partitions are LOST).
#
# DISK CHOICE — FOS takes the first internal disk it finds: on a PC with
# several disks, nothing guarantees that it is the Windows one.
#   - fogx_disk=<id> (permanent host argument, set by FogBackup) names the
#     Windows disk by the identifier of its table (PTUUID from blkid: GPT
#     disk GUID, or MBR signature as 8 hexadecimal digits);
#   - restore without a fogx_disk that is found: original disk of the backup
#     (same identifier, or same Windows partition GUID), otherwise the only
#     blank disk;
#   - otherwise, with several internal disks: STOP, nothing is read or written
#     (unless "Host Primary Disk" is set in FOG, which keeps priority).

FOGX_VERSION=1
FOGX_GUID_EFI="c12a7328-f81f-11d2-ba4b-00a0c93ec93b"
FOGX_GUID_MSR="e3c9e316-0b5c-4db8-817d-f92df00215ae"
FOGX_GUID_WINRE="de94bba4-06d1-4d40-a16a-bfd50179d6ac"
FOGX_MNT="/tmp/fogx.mnt"

# Keeps a copy of the original functions as fogx_orig_<name>. Guarded against
# funcs.sh being loaded a second time in the same shell (otherwise the copy
# would point to the fogx version and loop).
fogx_wrap() {
    local f
    for f in "$@"; do
        declare -F "fogx_orig_$f" >/dev/null && continue
        declare -F "$f" >/dev/null || continue
        eval "fogx_orig_$(declare -f "$f")"
    done
}
fogx_wrap getHardDisk validResizeOS savePartitionTablesAndBootLoaders isBitlockedPartition savePartition restorePartitionTablesAndBootLoaders restorePartition restoreUUIDInformation

# -------------------------------------------------------------------- helpers

# $1 = item, $2 = space-separated list
fogx_in_list() {
    local x
    for x in $2; do
        [[ $x == "$1" ]] && return 0
    done
    return 1
}

# Path of partition number $2 of disk $1 (/dev/sda + 3, /dev/nvme0n1 + p3)
fogx_part_path() {
    [[ $1 =~ [0-9]$ ]] && echo "${1}p${2}" || echo "${1}${2}"
}

# Partition numbers of a "sfdisk -d" file, sorted
fogx_dump_numbers() {
    awk '$2 == ":" { d = $1; sub(/.*[^0-9]/, "", d); print d }' "$1" | sort -n
}

# Field $3 (start, size, type, uuid…) of partition number $2 of a "sfdisk -d";
# returned in lower case so that GUIDs can be compared.
fogx_dump_field() {
    awk -v n="$2" -v f="$3" '
        $2 == ":" {
            d = $1; sub(/.*[^0-9]/, "", d)
            if (d != n) next
            line = $0; sub(/^[^:]*: */, "", line)
            k = split(line, a, /, */)
            for (i = 1; i <= k; i++) {
                p = index(a[i], "=")
                if (p == 0) continue
                key = substr(a[i], 1, p - 1); gsub(/ /, "", key)
                if (key != f) continue
                v = substr(a[i], p + 1); gsub(/^ +| +$/, "", v)
                print tolower(v); exit
            }
        }' "$1"
}

# Line of partition number $2 of a "sfdisk -d", without the device name
fogx_dump_line() {
    awk -v n="$2" '
        $2 == ":" {
            d = $1; sub(/.*[^0-9]/, "", d)
            if (d != n) next
            line = $0; sub(/^[^:]*: */, "", line); print line; exit
        }' "$1"
}

# Value of key $2 in a d1.fogx file (key=value, one per line)
fogx_meta_get() {
    awk -v k="$2" 'index($0, k "=") == 1 { print substr($0, length(k) + 2); exit }' "$1"
}

fogx_trim() {
    echo $*
}

# ---------------------------------------------------------------- disk choice

# Disks of the machine, in FOS order; "internal" leaves out USB and
# removable media
fogx_list_disks() {
    local d kv
    for d in $(lsblk -dpno KNAME,SIZE -I 3,8,9,179,202,253,259 | awk '$2 != "0B" && !seen[$1]++ { print $1 }'); do
        if [[ $1 == internal ]]; then
            kv=$(lsblk -dPno TRAN,RM "$d" 2>/dev/null)
            [[ $kv == *'TRAN="usb"'* || $kv == *'RM="1"'* ]] && continue
        fi
        echo "$d"
    done
}

# Identifier of the table of disk $1 (GPT GUID or MBR signature), in lower case
fogx_disk_id() {
    blkid -po value -s PTUUID "$1" 2>/dev/null | tr 'A-Z' 'a-z'
}

# Blank disk: no partition, no filesystem (same rule as
# fogx_check_target)
fogx_disk_blank() {
    local n=$(flock "$1" sfdisk -d "$1" 2>/dev/null | awk '$2 == ":"' | wc -l)
    [[ $n -eq 0 && -z $(blkid -po value -s TYPE "$1" 2>/dev/null) ]]
}

# Does disk $1 carry a partition with GUID $2?
fogx_disk_has_part() {
    local p
    for p in $(lsblk -lnpo NAME,TYPE "$1" 2>/dev/null | awk '$2 == "part" { print $1 }'); do
        [[ $(blkid -po value -s PART_ENTRY_UUID "$p" 2>/dev/null | tr 'A-Z' 'a-z') == "$2" ]] && return 0
    done
    return 1
}

# Readable list of the disks, for error messages
fogx_disk_table() {
    local d id
    for d in $(fogx_list_disks all); do
        id=$(fogx_disk_id "$d")
        printf '\n     %-14s %-28s %8s  id %s' "$d" "$(lsblk -dno MODEL "$d" 2>/dev/null | xargs)" "$(lsblk -dno SIZE "$d" 2>/dev/null | xargs)" "${id:-none}"
    done
}

# Replaces the choice of FOS ($hd, $disks) with the Windows disk. Single-disk
# images only (n, mps, dd); multi-disk images keep the choice of FOS.
getHardDisk() {
    fogx_orig_getHardDisk "$@"
    [[ $imgType == +([nN]|mps|dd) ]] || return 0
    local fogx_job=0 restore=0
    [[ $type == up && -n $fogx ]] && fogx_job=1
    [[ $type == down && -r $imagePath/d1.fogx ]] && restore=1 && fogx_job=1
    local want="${fogx_disk,,}"
    local nothing="Nothing was captured."
    [[ $type == down ]] && nothing="Nothing was written to any disk."
    local internal=$(fogx_list_disks internal)
    local d chosen="" how="" matches=""
    if [[ -n $want ]]; then
        for d in $(fogx_list_disks all); do
            [[ $(fogx_disk_id "$d") == "$want" ]] && matches="$matches $d"
        done
        matches=$(fogx_trim $matches)
        # two disks with the same identifier (clone): do not pick one at random
        [[ $(echo $matches | wc -w) -gt 1 ]] && handleError "fogx: several disks carry the id fogx_disk=$want (cloned disks?):\n   $matches\n   Disks found:$(fogx_disk_table)\n   $nothing"
        if [[ -n $matches ]]; then
            chosen="$matches"
            how="fogx_disk"
        fi
        matches=""
    fi
    if [[ -z $chosen && $restore -eq 1 ]]; then
        # original disk of the backup: same table identifier, or
        # same Windows partition GUID
        local dump="$imagePath/d1.partitions"
        local img_id=$(awk '/^label-id:/ { print tolower($2); exit }' "$dump" 2>/dev/null)
        local wn=$(fogx_meta_get "$imagePath/d1.fogx" windows)
        local wguid=""
        [[ -n $wn ]] && wguid=$(fogx_dump_field "$dump" "$wn" uuid)
        for d in $internal; do
            if [[ -n $img_id && $(fogx_disk_id "$d") == "$img_id" ]] || { [[ -n $wguid ]] && fogx_disk_has_part "$d" "$wguid"; }; then
                matches="$matches $d"
            fi
        done
        matches=$(fogx_trim $matches)
        if [[ $(echo $matches | wc -w) -eq 1 ]]; then
            chosen="$matches"
            how="disk of the backup"
        elif [[ -z $matches ]]; then
            for d in $internal; do
                fogx_disk_blank "$d" && matches="$matches $d"
            done
            matches=$(fogx_trim $matches)
            if [[ $(echo $matches | wc -w) -eq 1 ]]; then
                chosen="$matches"
                how="only blank disk"
            fi
            matches=""
        fi
    fi
    if [[ -z $chosen ]]; then
        if [[ -n $want ]]; then
            handleError "fogx: the Windows disk of this PC (fogx_disk=$want) is not here.
   Disks found:$(fogx_disk_table)
   Disk replaced or reformatted? Run FogBackup on this PC again (it updates fogx_disk),
   or remove fogx_disk from the host kernel arguments.
   $nothing"
        fi
        if [[ -n $matches ]]; then
            handleError "fogx: several disks hold this backup's partitions:$matches
   Set fogx_disk=<disk id> in the host kernel arguments to choose one.
   Disks found:$(fogx_disk_table)
   $nothing"
        fi
        if [[ $fogx_job -eq 1 && -z $fdrive && $(echo $internal | wc -w) -gt 1 ]]; then
            handleError "fogx: this PC has $(echo $internal | wc -w) internal disks and nothing says which one holds Windows.
   Start the operation from FogBackup 0.5.3 or later on this PC (it sets fogx_disk),
   or set fogx_disk=<disk id> in the host kernel arguments.
   Disks found:$(fogx_disk_table)
   $nothing"
        fi
        return 0
    fi
    hd="$chosen"
    disks="$chosen"
    echo -n "fogx: $chosen ($how, $(lsblk -dno MODEL "$chosen" 2>/dev/null | xargs)), "
}

# ------------------------------------------------------------------- capture

# Role of a partition → fogx_role (efi, msr, recovery, system, windows, data)
fogx_classify_partition() {
    local part="$1"
    local parttype=""
    local fstype=""
    fogx_role="data"
    getPartType "$part"
    parttype="${parttype,,}"
    case $parttype in
        "$FOGX_GUID_EFI"|0xef)
            fogx_role="efi"
            return
            ;;
        "$FOGX_GUID_MSR")
            fogx_role="msr"
            return
            ;;
        "$FOGX_GUID_WINRE"|0x27)
            fogx_role="recovery"
            return
            ;;
    esac
    fsTypeSetting "$part"
    [[ $fstype == ntfs ]] || return
    mkdir -p "$FOGX_MNT"
    if ! ntfs-3g -o ro "$part" "$FOGX_MNT" >/dev/null 2>&1; then
        fogx_unreadable="$fogx_unreadable $part"
        return
    fi
    if compgen -G "$FOGX_MNT/[Ww][Ii][Nn][Dd][Oo][Ww][Ss]/[Ss][Yy][Ss][Tt][Ee][Mm]32/[Cc][Oo][Nn][Ff][Ii][Gg]/[Ss][Yy][Ss][Tt][Ee][Mm]" >/dev/null; then
        fogx_role="windows"
    elif compgen -G "$FOGX_MNT/[Bb][Oo][Oo][Tt][Mm][Gg][Rr]" >/dev/null || compgen -G "$FOGX_MNT/[Bb][Oo][Oo][Tt]/[Bb][Cc][Dd]" >/dev/null; then
        fogx_role="system"
    fi
    umount "$FOGX_MNT" >/dev/null 2>&1
}

# Minimum size of an NTFS (bytes), according to ntfsresize, without changing anything
fogx_ntfs_min_bytes() {
    ntfsresize --info --force --no-progress-bar "$1" 2>/dev/null | awk '/You might resize at/ { print $5; exit }'
}

# Chooses the partitions to capture on disk $1.
# Fills fogx_included, fogx_excluded, fogx_windows and the arrays
# fogx_roles, fogx_fs, fogx_labels, fogx_sizes (indexed by number).
fogx_select_partitions() {
    local disk="$1"
    local parts=""
    local part=""
    local part_number=0
    local fstype=""
    local wanted=""
    local n=""
    local guid=""
    local want_data="${fogx_data//,/ }"
    want_data="${want_data,,}"
    local found_data=""
    declare -gA fogx_roles=() fogx_fs=() fogx_labels=() fogx_sizes=()
    fogx_included=""
    fogx_excluded=""
    fogx_windows=""
    fogx_unreadable=""
    fogx_data_included=""
    [[ -n $fogx_parts ]] && wanted="${fogx_parts//,/ }"
    getPartitions "$disk"
    [[ -z $parts ]] && handleError "fogx: no partition found on $disk"
    for part in $parts; do
        getPartitionNumber "$part"
        fogx_classify_partition "$part"
        fsTypeSetting "$part"
        fogx_roles[$part_number]="$fogx_role"
        fogx_fs[$part_number]="$fstype"
        fogx_labels[$part_number]="$(blkid -po value -s LABEL "$part" 2>/dev/null)"
        fogx_sizes[$part_number]="$(blockdev --getsize64 "$part" 2>/dev/null)"
        guid="$(blkid -po value -s PART_ENTRY_UUID "$part" 2>/dev/null | tr 'A-Z' 'a-z')"
        [[ $fogx_role == windows ]] && fogx_windows="$fogx_windows $part_number"
        if [[ -n $wanted ]]; then
            fogx_in_list "$part_number" "$wanted" && fogx_included="$fogx_included $part_number" || fogx_excluded="$fogx_excluded $part_number"
        elif [[ $fogx_role == data ]]; then
            # data partition asked for (fogx_data, by its GUID): captured
            if [[ -n $guid ]] && fogx_in_list "$guid" "$want_data"; then
                fogx_included="$fogx_included $part_number"
                fogx_data_included="$fogx_data_included $part_number"
                found_data="$found_data $guid"
            else
                fogx_excluded="$fogx_excluded $part_number"
            fi
        else
            fogx_included="$fogx_included $part_number"
        fi
    done
    fogx_included=$(fogx_trim $fogx_included)
    fogx_excluded=$(fogx_trim $fogx_excluded)
    fogx_windows=$(fogx_trim $fogx_windows)
    fogx_data_included=$(fogx_trim $fogx_data_included)
    if [[ -z $wanted ]]; then
        for guid in $want_data; do
            fogx_in_list "$guid" "$found_data" || handleError "fogx: fogx_data asks for the data partition $guid, which is not a data partition of $disk.\n   Nothing was captured."
        done
    fi
    if [[ -n $wanted ]]; then
        for n in $wanted; do
            fogx_in_list "$n" "$fogx_included" || handleError "fogx: fogx_parts lists partition $n, which does not exist on $disk.\n   Nothing was captured."
        done
        return
    fi
    local count=$(echo $fogx_windows | wc -w)
    if [[ $count -ne 1 ]]; then
        local hint=""
        [[ -n $fogx_unreadable ]] && hint="\n   NTFS partitions that could not be opened:$fogx_unreadable (hibernation, fast startup or BitLocker?)"
        handleError "fogx: expected exactly one Windows partition on $disk, found $count (${fogx_windows:-none}).${hint}\n   Set the list by hand with the host kernel argument fogx_parts=1,2,3,4 if needed.\n   Nothing was captured."
    fi
}

# Writes the image's d1.fogx file
fogx_write_meta() {
    local disk="$1"
    local file="$2"
    local n=""
    local w="$fogx_windows"
    {
        echo "fogx_version=$FOGX_VERSION"
        echo "mode=os"
        # PC clock = local time (Windows sets the hardware clock that way)
        echo "captured=$(date +%Y-%m-%dT%H:%M:%S)"
        echo "disk_bytes=$(blockdev --getsize64 "$disk" 2>/dev/null)"
        echo "sector_size=$(blockdev --getss "$disk" 2>/dev/null)"
        echo "table=$(blkid -po value -s PTTYPE "$disk" 2>/dev/null)"
        echo "disk_id=$(fogx_disk_id "$disk")"
        echo "included=$fogx_included"
        echo "excluded=$fogx_excluded"
        echo "data=$fogx_data_included"
        echo "windows=$w"
        for n in $(echo "${!fogx_roles[@]}" | tr ' ' '\n' | sort -n); do
            echo "part.$n.role=${fogx_roles[$n]}"
            echo "part.$n.fs=${fogx_fs[$n]}"
            echo "part.$n.bytes=${fogx_sizes[$n]}"
            echo "part.$n.label=${fogx_labels[$n]}"
        done
        if [[ -n $w && ${fogx_fs[$w]} == ntfs ]]; then
            echo "part.$w.min_bytes=$(fogx_ntfs_min_bytes "$(fogx_part_path "$disk" "$w")")"
        fi
    } > "$file"
}

fogx_print_selection() {
    local n=""
    local what=""
    local gb=""
    echo
    if [[ -n $fogx_data_included ]]; then
        echo " * fogx: Windows and system partitions, plus the data partitions asked for: $fogx_data_included"
    else
        echo " * fogx: Windows and system partitions only (data partitions are never read)"
    fi
    for n in $(echo "${!fogx_roles[@]}" | tr ' ' '\n' | sort -n); do
        fogx_in_list "$n" "$fogx_included" && what="CAPTURE" || what="skip   "
        gb=$(awk -v b="${fogx_sizes[$n]}" 'BEGIN { printf "%.1f", b / 1e9 }')
        printf "   %s  partition %-2s %-9s %-6s %8s GB  %s\n" "$what" "$n" "${fogx_roles[$n]}" "${fogx_fs[$n]}" "$gb" "${fogx_labels[$n]}"
    done
    echo
}

# Resizable mode shrinks ALL NTFS partitions (data included) before
# calling savePartitionTablesAndBootLoaders: the refusal must come first.
validResizeOS() {
    if [[ $type == up && -n $fogx ]]; then
        handleError "fogx: the host kernel argument fogx=$fogx needs an image of type\n   'Multiple Partition Image - Single Disk (Not Resizable)' with partition 'Everything'.\n   This image is 'Single Disk - Resizable', which would shrink the data partitions.\n   Nothing was changed on the disk."
    fi
    fogx_orig_validResizeOS "$@"
}

savePartitionTablesAndBootLoaders() {
    fogx_orig_savePartitionTablesAndBootLoaders "$@"
    [[ $type == up && -n $fogx ]] || return 0
    local disk="$1"
    local disk_number="$2"
    local imagePath="$3"
    [[ $fogx == os ]] || handleError "fogx: unknown host kernel argument fogx=$fogx (expected fogx=os).\n   Nothing was captured."
    if [[ $imgType != mps || $imgPartitionType != all ]]; then
        handleError "fogx: fogx=os needs an image of type 'Multiple Partition Image - Single Disk (Not Resizable)'\n   with partition 'Everything' (this image: type $imgType, partition $imgPartitionType).\n   Nothing was captured."
    fi
    [[ $disk_number -eq 1 ]] || return 0
    fogx_select_partitions "$disk"
    fogx_write_meta "$disk" "$imagePath/d${disk_number}.fogx"
    fogx_print_selection
    fogx_capture_active=1
    debugPause
}

isBitlockedPartition() {
    if [[ $fogx_capture_active -eq 1 ]]; then
        local part_number=0
        getPartitionNumber "$1"
        fogx_in_list "$part_number" "$fogx_excluded" && return 0
    fi
    fogx_orig_isBitlockedPartition "$@"
}

savePartition() {
    if [[ $fogx_capture_active -eq 1 ]]; then
        local part_number=0
        getPartitionNumber "$1"
        if fogx_in_list "$part_number" "$fogx_excluded"; then
            echo " * fogx: data partition $1 ($part_number) not captured"
            return 0
        fi
    fi
    fogx_orig_savePartition "$@"
}

# -------------------------------------------------------------------- restore

# Image partitions to restore (d1.fogx file $1) → fogx_eff_included;
# data partitions backed up but left aside → fogx_skip_parts.
# A data partition is restored only on request (fogx_restore_data=1):
# otherwise it is handled as not backed up (untouched, or recreated empty).
fogx_effective_parts() {
    local meta="$1"
    local n=""
    fogx_eff_included=""
    fogx_skip_parts=""
    for n in $(fogx_meta_get "$meta" included); do
        if [[ $(fogx_meta_get "$meta" "part.$n.role") == data && $fogx_restore_data != 1 ]]; then
            fogx_skip_parts="$fogx_skip_parts $n"
        else
            fogx_eff_included="$fogx_eff_included $n"
        fi
    done
    fogx_eff_included=$(fogx_trim $fogx_eff_included)
    fogx_skip_parts=$(fogx_trim $fogx_skip_parts)
}

# Compares disk $1 with the image partitions $3 (dump $2).
# Returns: 0 = compatible (fogx_grow_parts = partitions larger than at
# capture time), 1 = incompatible (fogx_mismatch), 2 = blank disk.
fogx_check_target() {
    local disk="$1"
    local dump="$2"
    local included="$3"
    local cur="/tmp/fogx.current.partitions"
    local n=""
    fogx_mismatch=""
    fogx_grow_parts=""
    rm -f "$cur"
    flock "$disk" sfdisk -d "$disk" >"$cur" 2>/dev/null
    if [[ ! -s $cur || -z $(fogx_dump_numbers "$cur") ]]; then
        if [[ -n $(blkid -po value -s TYPE "$disk" 2>/dev/null) ]]; then
            fogx_mismatch="\n   - the disk has no partitions but holds a filesystem"
            return 1
        fi
        return 2
    fi
    local itable=$(awk '/^label:/ { print $2 }' "$dump")
    local ctable=$(awk '/^label:/ { print $2 }' "$cur")
    [[ $itable != "$ctable" ]] && fogx_mismatch="$fogx_mismatch\n   - partition table is $ctable, backup is $itable"
    for n in $included; do
        local is=$(fogx_dump_field "$dump" "$n" start)
        local isz=$(fogx_dump_field "$dump" "$n" size)
        local it=$(fogx_dump_field "$dump" "$n" type)
        local iu=$(fogx_dump_field "$dump" "$n" uuid)
        local cs=$(fogx_dump_field "$cur" "$n" start)
        local csz=$(fogx_dump_field "$cur" "$n" size)
        local ct=$(fogx_dump_field "$cur" "$n" type)
        local cu=$(fogx_dump_field "$cur" "$n" uuid)
        if [[ -z $cs ]]; then
            fogx_mismatch="$fogx_mismatch\n   - partition $n is missing"
            continue
        fi
        [[ $cs != "$is" ]] && fogx_mismatch="$fogx_mismatch\n   - partition $n starts at sector $cs, backup at $is"
        [[ $ct != "$it" ]] && fogx_mismatch="$fogx_mismatch\n   - partition $n has type $ct, backup $it"
        if [[ $csz -lt $isz ]]; then
            fogx_mismatch="$fogx_mismatch\n   - partition $n is smaller ($csz sectors) than in the backup ($isz)"
        elif [[ $csz -gt $isz ]]; then
            fogx_grow_parts="$fogx_grow_parts $n"
        fi
        if [[ $cu != "$iu" && $fogx_force != 1 ]]; then
            fogx_mismatch="$fogx_mismatch\n   - partition $n has another GUID ($cu, backup $iu): other disk or reinstalled system"
        fi
    done
    fogx_grow_parts=$(fogx_trim $fogx_grow_parts)
    [[ -z $fogx_mismatch ]] && return 0
    return 1
}

# Builds in $5 the table of a blank disk of $4 sectors (disk $3),
# from dump $1 and fogx file $2. Returns 1 + fogx_error if impossible.
# Fills fogx_new_data (data partitions recreated).
fogx_build_new_table() {
    local dump="$1"
    local meta="$2"
    local disk="$3"
    local total="$4"
    local out="$5"
    local included="$fogx_eff_included"
    local ss=$(awk '/^sector-size:/ { print $2 }' "$dump")
    [[ -z $ss ]] && ss=512
    local n=""
    fogx_error=""
    fogx_new_data=""
    local table=$(awk '/^label:/ { print $2 }' "$dump")
    if [[ $table != gpt ]]; then
        fogx_error="restoring to a blank disk is only supported for GPT disks (backup: $table)"
        return 1
    fi
    # GPT: 33 sectors of backup table at the end of the disk
    local last_usable=$((total - 34))
    local nums=$(fogx_dump_numbers "$dump")
    local last_n=$(for n in $nums; do echo "$(fogx_dump_field "$dump" "$n" start) $n"; done | sort -n | tail -1 | awk '{ print $2 }')
    {
        echo "label: gpt"
        awk '/^label-id:/' "$dump"
        echo "unit: sectors"
        awk '/^sector-size:/' "$dump"
        awk '/^first-lba:/' "$dump"
    } >"$out"
    # Do the included partitions fit at their original place?
    local fits=1
    for n in $included; do
        local e=$(( $(fogx_dump_field "$dump" "$n" start) + $(fogx_dump_field "$dump" "$n" size) - 1 ))
        [[ $e -gt $last_usable ]] && fits=0
    done
    # Proportional layout:
    #  - disk too small, with an image shrunk by fogx-shrink;
    #  - disk larger than the backup's (by more than 1 GiB):
    #    otherwise only the last partition grew (the data, or nothing
    #    if it is Recovery) and Windows kept its original size.
    local orig_last=$(awk '/^last-lba:/ { print $2 }' "$dump")
    if [[ -z $orig_last ]]; then
        for n in $nums; do
            local pe=$(( $(fogx_dump_field "$dump" "$n" start) + $(fogx_dump_field "$dump" "$n" size) - 1 ))
            [[ $pe -gt ${orig_last:-0} ]] && orig_last=$pe
        done
    fi
    local slack=$(( 1073741824 / ss ))
    if [[ $fits -eq 0 && -n $(fogx_meta_get "$meta" shrunk) ]] \
       || [[ $fits -eq 1 && $last_usable -gt $((orig_last + slack)) ]]; then
        fogx_build_prorata_table "$dump" "$meta" "$disk" "$last_usable" "$ss" "$out"
        return $?
    fi
    for n in $nums; do
        local line=$(fogx_dump_line "$dump" "$n")
        local s=$(fogx_dump_field "$dump" "$n" start)
        local sz=$(fogx_dump_field "$dump" "$n" size)
        local end=$((s + sz - 1))
        local dev=$(fogx_part_path "$disk" "$n")
        if fogx_in_list "$n" "$included"; then
            if [[ $end -gt $last_usable ]]; then
                local need=$(awk -v e="$end" -v s="$ss" 'BEGIN { printf "%.1f", (e + 34) * s / 1e9 }')
                local have=$(awk -v t="$total" -v s="$ss" 'BEGIN { printf "%.1f", t * s / 1e9 }')
                fogx_error="disk too small: partition $n ends at sector $end, the disk needs at least $need GB (this disk: $have GB)"
                return 1
            fi
            echo "$dev : $line" >>"$out"
        elif [[ $n == "$last_n" ]]; then
            # last partition of the disk: its size is removed, sfdisk extends it
            # to the end of the disk
            if [[ $((s + 2048)) -lt $last_usable ]]; then
                echo "$dev : $(echo "$line" | sed -E 's/size= *[0-9]+, *//')" >>"$out"
                fogx_new_data="$fogx_new_data $n"
            else
                echo " * fogx: data partition $n does not fit on this disk, not recreated"
            fi
        elif [[ $end -le $last_usable ]]; then
            echo "$dev : $line" >>"$out"
            fogx_new_data="$fogx_new_data $n"
        else
            echo " * fogx: data partition $n does not fit on this disk, not recreated"
        fi
    done
    fogx_new_data=$(fogx_trim $fogx_new_data)
    return 0
}

# Proportional layout on a disk of another size than the backup's: smaller
# (image shrunk by fogx-shrink) or larger. The partitions before Windows keep
# their place; from Windows on, everything is laid out one after the other
# (aligned on 1 MiB). The system partitions that follow Windows (Recovery…)
# keep their size; Windows and the data partitions share the rest in
# proportion to their original sizes (without a data partition, everything
# goes to Windows). Windows never goes below the size of its filesystem:
# shrunk (fogx-shrink) or, otherwise, its original partition. A restored data
# partition (fogx_data) never goes below its original size. A data partition
# recreated empty is not recreated if it would be smaller than 1 GiB (its
# space goes to Windows).
# Sets fogx_windows_grown=1 if the Windows partition exceeds its original size
# (its filesystem will be extended after restore) and fogx_data_grown
# (restored data partitions larger than originally).
# $1 dump, $2 d1.fogx, $3 disk, $4 last usable sector, $5 sector
# size, $6 output file (headers already written)
fogx_build_prorata_table() {
    local dump="$1" meta="$2" disk="$3" last_usable="$4" ss="$5" out="$6"
    local included="$fogx_eff_included"
    local w=$(fogx_meta_get "$meta" windows)
    local fsb=$(fogx_meta_get "$meta" "part.$w.fs_bytes")
    local align=2048
    local n=""
    fogx_windows_grown=0
    fogx_data_grown=""
    if [[ -z $w ]]; then
        fogx_error="Windows partition unknown in d1.fogx"
        return 1
    fi
    # partitions sorted by position
    local order=$(for n in $(fogx_dump_numbers "$dump"); do echo "$(fogx_dump_field "$dump" "$n" start) $n"; done | sort -n | awk '{ print $2 }')
    local ws=$(fogx_dump_field "$dump" "$w" start)
    # minimum size of Windows: shrunk filesystem, otherwise original partition
    local minw
    if [[ -n $fsb ]]; then
        minw=$(( (fsb + ss - 1) / ss ))
    else
        minw=$(fogx_dump_field "$dump" "$w" size)
    fi
    minw=$(( (minw + align - 1) / align * align ))
    # after Windows: fixed partitions (system), restored data (inc_data,
    # at least the original size) and data recreated empty (exc_data)
    local fixed=0 orig_w=$(fogx_dump_field "$dump" "$w" size) orig_d=0 orig_exc=0 reqd=0 count=0
    local after="" inc_data="" exc_data=""
    for n in $order; do
        [[ $(fogx_dump_field "$dump" "$n" start) -le $ws ]] && continue
        after="$after $n"
        count=$((count + 1))
        local sz=$(fogx_dump_field "$dump" "$n" size)
        if fogx_in_list "$n" "$included"; then
            if [[ $(fogx_meta_get "$meta" "part.$n.role") == data ]]; then
                inc_data="$inc_data $n"
                orig_d=$((orig_d + sz))
                reqd=$(( reqd + (sz + align - 1) / align * align ))
            else
                fixed=$(( fixed + (sz + align - 1) / align * align ))
            fi
        else
            exc_data="$exc_data $n"
            orig_d=$((orig_d + sz))
            orig_exc=$((orig_exc + sz))
        fi
    done
    # space shared between Windows and the data (one alignment margin
    # per partition laid out)
    local avail=$(( (last_usable + 1 - ws) / align * align - fixed - count * align ))
    if [[ $avail -lt $((minw + reqd)) ]]; then
        local need=$(awk -v n="$(( ws + minw + reqd + fixed + count * align + 34 ))" -v s="$ss" 'BEGIN { printf "%.1f", n * s / 1e9 }')
        local have=$(awk -v t="$((last_usable + 35))" -v s="$ss" 'BEGIN { printf "%.1f", t * s / 1e9 }')
        fogx_error="disk too small for this backup: it needs at least $need GB (this disk: $have GB)"
        return 1
    fi
    local neww=$avail
    if [[ $orig_d -gt 0 ]]; then
        neww=$(awk -v a="$avail" -v w="$orig_w" -v d="$orig_d" -v al="$align" 'BEGIN { printf "%d", int(a * w / (w + d) / al) * al }')
    fi
    [[ $neww -lt $minw ]] && neww=$minw
    [[ $((avail - neww)) -lt $reqd ]] && neww=$((avail - reqd))
    local restd=$((avail - neww))
    # restored data: proportional share, never less than the original size
    declare -A nsizes=()
    local given_inc=0
    for n in $inc_data; do
        local sz=$(fogx_dump_field "$dump" "$n" size)
        local share=$(awk -v r="$restd" -v x="$sz" -v d="$orig_d" -v al="$align" 'BEGIN { printf "%d", int(r * x / d / al) * al }')
        local minsz=$(( (sz + align - 1) / align * align ))
        [[ $share -lt $minsz ]] && share=$minsz
        nsizes[$n]=$share
        given_inc=$((given_inc + share))
    done
    local rest_exc=$((restd - given_inc))
    local mind=$(( 1073741824 / ss ))
    if [[ -n $exc_data && $rest_exc -lt $mind ]]; then
        echo " * fogx: not enough room left for the data partitions that are not restored, they are not recreated"
        exc_data=""
    fi
    if [[ -z $exc_data && $rest_exc -gt 0 ]]; then
        # remainder (rounding, or data not recreated): to the last restored
        # data partition, otherwise to Windows
        local last_inc=$(echo $inc_data | awk '{ print $NF }')
        if [[ -n $last_inc ]]; then
            nsizes[$last_inc]=$(( ${nsizes[$last_inc]} + rest_exc ))
        else
            neww=$((neww + rest_exc))
        fi
        rest_exc=0
    fi
    local given_exc=0
    local last_exc=$(echo $exc_data | awk '{ print $NF }')
    for n in $exc_data; do
        local sz=$(fogx_dump_field "$dump" "$n" size)
        if [[ $n == "$last_exc" ]]; then
            nsizes[$n]=$((rest_exc - given_exc))
        else
            nsizes[$n]=$(awk -v r="$rest_exc" -v x="$sz" -v d="$orig_exc" -v al="$align" 'BEGIN { printf "%d", int(r * x / d / al) * al }')
        fi
        given_exc=$((given_exc + ${nsizes[$n]}))
    done
    local how="smaller"
    [[ $neww -gt $orig_w ]] && { how="larger"; fogx_windows_grown=1; }
    echo " * fogx: disk $how than the backup's, sizes shared in proportion: Windows $(awk -v x="$neww" -v s="$ss" 'BEGIN { printf "%.1f", x * s / 1e9 }') GB, data $(awk -v x="$restd" -v s="$ss" 'BEGIN { printf "%.1f", x * s / 1e9 }') GB"
    # writing: unchanged before Windows, then one after the other
    local pos=""
    for n in $order; do
        local line=$(fogx_dump_line "$dump" "$n")
        local s=$(fogx_dump_field "$dump" "$n" start)
        local sz=$(fogx_dump_field "$dump" "$n" size)
        local dev=$(fogx_part_path "$disk" "$n")
        if [[ $s -lt $ws ]]; then
            echo "$dev : $line" >>"$out"
            continue
        fi
        [[ -z $pos ]] && pos=$ws
        pos=$(( (pos + align - 1) / align * align ))
        local nsz
        if [[ $n == "$w" ]]; then
            nsz=$neww
        elif fogx_in_list "$n" "$inc_data"; then
            nsz=${nsizes[$n]}
            [[ $nsz -gt $sz ]] && fogx_data_grown="$fogx_data_grown $n"
        elif fogx_in_list "$n" "$included"; then
            nsz=$sz
        elif fogx_in_list "$n" "$exc_data"; then
            nsz=${nsizes[$n]}
            fogx_new_data="$fogx_new_data $n"
        else
            echo " * fogx: data partition $n not recreated"
            continue
        fi
        echo "$dev : $(echo "$line" | sed -E "s/start= *[0-9]+/start=$pos/; s/size= *[0-9]+/size=$nsz/")" >>"$out"
        pos=$((pos + nsz))
    done
    fogx_new_data=$(fogx_trim $fogx_new_data)
    fogx_data_grown=$(fogx_trim $fogx_data_grown)
    return 0
}

# Formats the recreated data partitions empty (same volume name)
fogx_format_data() {
    local disk="$1"
    local meta="$2"
    local n=""
    for n in $fogx_new_data; do
        local dev=$(fogx_part_path "$disk" "$n")
        local fs=$(fogx_meta_get "$meta" "part.$n.fs")
        local label=$(fogx_meta_get "$meta" "part.$n.label")
        case $fs in
            ntfs)
                dots "fogx: formatting empty NTFS $dev"
                mkntfs -Q -L "$label" "$dev" >/tmp/fogx.mkntfs.txt 2>&1
                checkStatus $? "done" "fogx: could not format $dev\n   Info: $(cat /tmp/fogx.mkntfs.txt)"
                ;;
            fat)
                dots "fogx: formatting empty FAT32 $dev"
                mkfs.fat -F 32 -n "${label:0:11}" "$dev" >/tmp/fogx.mkfs.txt 2>&1
                checkStatus $? "done" "fogx: could not format $dev\n   Info: $(cat /tmp/fogx.mkfs.txt)"
                ;;
            *)
                echo " * fogx: data partition $dev left unformatted (was: ${fs:-unknown})"
                ;;
        esac
    done
}

restorePartitionTablesAndBootLoaders() {
    local disk="$1"
    local disk_number="$2"
    local imagePath="$3"
    local meta="$imagePath/d${disk_number}.fogx"
    if [[ ! -r $meta || $nombr -eq 1 || $imgPartitionType != all ]]; then
        fogx_orig_restorePartitionTablesAndBootLoaders "$@"
        return
    fi
    local dump="$imagePath/d${disk_number}.partitions"
    [[ -r $dump ]] || handleError "fogx: image store corrupt, $dump is missing.\n   Nothing was written to the disk."
    local included=$(fogx_meta_get "$meta" included)
    local excluded=$(fogx_meta_get "$meta" excluded)
    fogx_restore_active=1
    fogx_meta="$meta"
    fogx_windows_grown=0
    fogx_data_grown=""
    fogx_effective_parts "$meta"
    echo
    echo " * fogx: backup of Windows and system partitions ($included); not in the backup: ${excluded:-none}"
    if [[ -n $fogx_skip_parts ]]; then
        echo " * fogx: data partitions in the backup NOT restored (no fogx_restore_data=1): $fogx_skip_parts"
    elif [[ -n $(fogx_meta_get "$meta" data) ]]; then
        echo " * fogx: fogx_restore_data=1 → the data partitions of the backup are restored too: $(fogx_meta_get "$meta" data)"
    fi
    included="$fogx_eff_included"
    validateImageSectorSize "$disk" "$disk_number" "$imagePath"
    fogx_check_target "$disk" "$dump" "$included"
    local state=$?
    # fogx_wipe=1: erase requested and confirmed (FogBackup: "The whole disk
    # is erased, then rebuilt"); it also applies to a disk whose table matches
    # the backup (before 2026-12-01, only when it differed: D: was then kept
    # and the table was not rebuilt to the size of the disk)
    if [[ $fogx_wipe == 1 && $state -ne 2 ]]; then
        if [[ $state -eq 1 ]]; then
            echo -e " * fogx: disk layout differs, fogx_wipe=1 → the whole disk is erased:$fogx_mismatch"
        else
            echo " * fogx: fogx_wipe=1 → the whole disk is erased and rebuilt, data partitions included"
        fi
        fogx_grow_parts=""
        state=2
    fi
    case $state in
        0)
            echo " * fogx: same disk, partition table kept; data partitions not restored are untouched"
            [[ -n $fogx_grow_parts ]] && echo " * fogx: partitions larger than in the backup, extended after restore: $fogx_grow_parts"
            fogx_restore_mode="inplace"
            debugPause
            ;;
        1)
            handleError "fogx: this disk does not match the backup:$fogx_mismatch\n   Nothing was written to the disk.\n   To restore anyway: host kernel argument fogx_force=1 (other GUIDs only),\n   or fogx_wipe=1 (ERASES the whole disk, data partitions included)."
            ;;
        2)
            local ss=$(blockdev --getss "$disk")
            local total=$(( $(blockdev --getsize64 "$disk") / ss ))
            local script="/tmp/fogx.new.partitions"
            fogx_build_new_table "$dump" "$meta" "$disk" "$total" "$script" || handleError "fogx: $fogx_error.\n   Nothing was written to the disk."
            echo " * fogx: blank disk, creating the partition table (data partitions recreated empty: ${fogx_new_data:-none})"
            fogx_restore_mode="new"
            clearPartitionTables "$disk"
            dots "fogx: writing partition table"
            local out
            out=$(flock "$disk" sfdisk "$disk" <"$script" 2>&1)
            checkStatus $? "done" "fogx: sfdisk could not create the partition table\n$out"
            runPartprobe "$disk"
            fogx_format_data "$disk" "$meta"
            debugPause
            ;;
    esac
    # Shrunk image (fogx-shrink): the Windows filesystem is smaller than its
    # partition, it is always extended after restore.
    # Larger disk: the Windows partition has grown, its filesystem must
    # fill it too.
    local w=$(fogx_meta_get "$meta" windows)
    if [[ -n $(fogx_meta_get "$meta" shrunk) ]]; then
        fogx_in_list "$w" "$fogx_grow_parts" || fogx_grow_parts=$(fogx_trim $fogx_grow_parts $w)
        echo " * fogx: shrunk image (from $(fogx_meta_get "$meta" shrunk_from)), Windows filesystem extended after restore"
    elif [[ ${fogx_windows_grown:-0} -eq 1 && -n $w ]]; then
        fogx_in_list "$w" "$fogx_grow_parts" || fogx_grow_parts=$(fogx_trim $fogx_grow_parts $w)
        echo " * fogx: Windows partition larger than in the backup, its filesystem is extended after restore"
    fi
    if [[ -n $fogx_data_grown ]]; then
        local n=""
        for n in $fogx_data_grown; do
            fogx_in_list "$n" "$fogx_grow_parts" || fogx_grow_parts=$(fogx_trim $fogx_grow_parts $n)
        done
        echo " * fogx: restored data partitions larger than in the backup, extended after restore: $fogx_data_grown"
    fi
}

# Windows UEFI boot entry. It lives in the NVRAM of the motherboard, not on
# the disk: after a restore to a new or erased disk, the firmware has no entry
# for the restored EFI partition and boots something else (USB stick,
# network) or shows an error. One is created if no entry already points to
# bootmgfw.efi on this partition (found by its GUID).
# Stale entries are not deleted: the firmware cleans them up by itself,
# and another disk of the PC may carry its own Windows.
# $1 = disk, $2 = d1.fogx file
fogx_efi_boot_entry() {
    local disk="$1" meta="$2"
    if [[ ! -d /sys/firmware/efi ]]; then
        echo " * fogx: legacy BIOS boot, no UEFI boot entry to check"
        return 0
    fi
    if ! command -v efibootmgr >/dev/null 2>&1; then
        echo " * fogx: efibootmgr not found, UEFI boot entry not checked"
        return 0
    fi
    local n efi=""
    for n in $(fogx_meta_get "$meta" included); do
        if [[ $(fogx_meta_get "$meta" "part.$n.role") == efi ]]; then
            efi=$n
            break
        fi
    done
    [[ -n $efi ]] || return 0
    # efivarfs is not always mounted in FOS
    [[ -n $(ls -A /sys/firmware/efi/efivars 2>/dev/null) ]] || mount -t efivarfs efivarfs /sys/firmware/efi/efivars >/dev/null 2>&1
    local dev=$(fogx_part_path "$disk" "$efi")
    local partuuid=$(blkid -po value -s PART_ENTRY_UUID "$dev" 2>/dev/null | tr 'A-Z' 'a-z')
    if [[ -z $partuuid ]]; then
        handleWarning "fogx: GUID of the EFI partition $dev unknown, UEFI boot entry not checked"
        return 0
    fi
    local list
    list=$(efibootmgr -v 2>&1)
    if [[ $? -ne 0 ]]; then
        handleWarning "fogx: efibootmgr cannot read the UEFI boot entries:\n$list"
        return 0
    fi
    if echo "$list" | tr 'A-Z' 'a-z' | grep -q "$partuuid.*bootmgfw\.efi"; then
        echo " * fogx: UEFI boot entry for Windows already points to this disk"
        return 0
    fi
    dots "fogx: creating the UEFI boot entry for Windows"
    local out
    out=$(efibootmgr -q -c -d "$disk" -p "$efi" -L "Windows Boot Manager" -l '\EFI\Microsoft\Boot\bootmgfw.efi' 2>&1)
    if [[ $? -eq 0 ]]; then
        echo "Done"
    else
        echo "Failed"
        handleWarning "fogx: efibootmgr could not create the UEFI boot entry:\n$out"
    fi
}

restoreUUIDInformation() {
    fogx_orig_restoreUUIDInformation "$@"
    [[ $fogx_restore_active -eq 1 ]] || return 0
    fogx_efi_boot_entry "$1" "$fogx_meta"
}

restorePartition() {
    # data partition backed up but not asked for (fogx_restore_data):
    # nothing is written to it (untouched, or recreated empty on a new disk)
    if [[ $fogx_restore_active -eq 1 && -n $fogx_skip_parts ]]; then
        local part_number=0
        getPartitionNumber "$1"
        if fogx_in_list "$part_number" "$fogx_skip_parts"; then
            echo " * fogx: data partition $1 ($part_number) is in the backup but not restored"
            return 0
        fi
    fi
    fogx_orig_restorePartition "$@"
    [[ $fogx_restore_active -eq 1 && -n $fogx_grow_parts ]] || return 0
    local part_number=0
    getPartitionNumber "$1"
    fogx_in_list "$part_number" "$fogx_grow_parts" || return 0
    expandPartition "$1" ""
}
