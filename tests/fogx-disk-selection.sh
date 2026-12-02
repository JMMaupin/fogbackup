#!/bin/bash
# fogx-disk-selection.sh — test bench for the disk choice of fogx (getHardDisk).
#
#   tests/fogx-disk-selection.sh [path/to/fogx.sh]
#
# Loads fogx.sh (by default ../fos-extension/fogx.sh, relative to this script)
# with simulated disks: the tools fogx calls (lsblk, blkid, sfdisk, flock) and
# the FOS functions it wraps (getHardDisk, handleError) are replaced by shell
# functions that answer from a table of disks. Runs on any bash, Git Bash
# included: nothing is read from or written to a real disk.
#
# The simulated PC has several disks, as a desktop with three NVMe SSDs (two of
# 2 TB), a SATA SSD and a USB stick. The FOS getHardDisk stub takes the first
# disk listed (or "Host Primary Disk", fdrive), like FOS does.
#
# Each case gives the disk fogx must choose, or "refused" when the task must
# stop before reading or writing anything. Exit status: 0 when every case
# passes, 1 otherwise.

shopt -s extglob
set -u

HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
FOGX_SH=${1:-$HERE/../fos-extension/fogx.sh}
[[ -r $FOGX_SH ]] || { echo "fogx.sh not found: $FOGX_SH" >&2; exit 2; }

WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

# ---------------------------------------------------------------- simulated disks
# One entry per disk, in the order the kernel lists them:
#   name|transport|removable|table id (PTUUID)|model|size|partition GUIDs|filesystem on the whole disk
# A blank disk has no table id, no partition and no filesystem.
DISKS=()

disk_field() {   # disk_field <entry> <field number, from 1>
    local IFS='|'
    local -a f
    read -r -a f <<<"$1"
    echo "${f[$(($2 - 1))]:-}"
}

lsblk() {
    local args="$*" dev="${*: -1}" x n i g
    if [[ $args == "-dpno KNAME,SIZE -I 3,8,9,179,202,253,259" ]]; then
        for x in "${DISKS[@]}"; do
            echo "$(disk_field "$x" 1) $(disk_field "$x" 6)"
        done
        return 0
    fi
    for x in "${DISKS[@]}"; do
        n=$(disk_field "$x" 1)
        [[ $n == "$dev" ]] || continue
        case $args in
            "-dPno TRAN,RM "*) echo "TRAN=\"$(disk_field "$x" 2)\" RM=\"$(disk_field "$x" 3)\"" ;;
            "-dno MODEL "*) disk_field "$x" 5 ;;
            "-dno SIZE "*) disk_field "$x" 6 ;;
            "-lnpo NAME,TYPE "*)
                echo "$n disk"
                i=1
                for g in $(disk_field "$x" 7 | tr ',' ' '); do
                    echo "${n}p$i part"
                    i=$((i + 1))
                done
                ;;
        esac
    done
    return 0
}

blkid() {   # blkid -po value -s <KEY> <device>
    local dev="${*: -1}" key="${*: -2:1}" x n i g
    for x in "${DISKS[@]}"; do
        n=$(disk_field "$x" 1)
        if [[ $n == "$dev" ]]; then
            [[ $key == PTUUID ]] && disk_field "$x" 4
            [[ $key == TYPE ]] && disk_field "$x" 8
            return 0
        fi
        i=1
        for g in $(disk_field "$x" 7 | tr ',' ' '); do
            [[ ${n}p$i == "$dev" && $key == PART_ENTRY_UUID ]] && echo "$g"
            i=$((i + 1))
        done
    done
    return 0
}

flock() { shift; "$@"; }

sfdisk() {   # sfdisk -d <disk>: one line per partition
    local dev="${*: -1}" x i g
    for x in "${DISKS[@]}"; do
        [[ $(disk_field "$x" 1) == "$dev" ]] || continue
        i=1
        for g in $(disk_field "$x" 7 | tr ',' ' '); do
            echo "${dev}p$i : start=2048, size=2048, type=ebd0a0a2-b9e5-4433-87c0-68b6b72699c7, uuid=$g"
            i=$((i + 1))
        done
    done
}

# FOS: a fatal error stops the task
handleError() { echo "REFUSED: $(echo -e "$1" | head -1)"; exit 1; }

# FOS getHardDisk, reduced to what fogx relies on: "Host Primary Disk"
# (fdrive) if set, otherwise the first disk listed
getHardDisk() {
    if [[ -n ${fdrive:-} ]]; then
        hd=$fdrive
    else
        hd=$(lsblk -dpno KNAME,SIZE -I 3,8,9,179,202,253,259 | awk 'NR == 1 { print $1 }')
    fi
    disks="$hd"
}

# shellcheck source=/dev/null
. "$FOGX_SH"
declare -F fogx_orig_getHardDisk >/dev/null || { echo "fogx.sh did not wrap getHardDisk" >&2; exit 2; }

# ---------------------------------------------------------------- the simulated PC
# Disk identifiers (GPT disk GUIDs, MBR signatures) and partition GUIDs
WIN_ID=3f0c2a8e-5b1d-4c7a-9e6f-1a2b3c4d5e6f       # Windows disk (2 TB NVMe)
DATA_ID=8d41b7c2-0e9a-4f3b-b5d6-7c8e9f0a1b2c      # data disk (2 TB NVMe, same size)
GAME_ID=c6e2f1a0-9b8d-4e7c-a6b5-d4c3b2a1f0e9      # third NVMe (1 TB)
SATA_ID=1a2b3c4d                                  # SATA SSD, MBR
USB_ID=5e6f7a8b                                   # USB stick, MBR
OLD_ID=0b1c2d3e-4f50-4617-8293-a4b5c6d7e8f9       # table id of a disk that is gone
WIN_EFI=11111111-aaaa-4bbb-8ccc-000000000001
WIN_MSR=11111111-aaaa-4bbb-8ccc-000000000002
WIN_OS=11111111-aaaa-4bbb-8ccc-000000000003
WIN_RE=11111111-aaaa-4bbb-8ccc-000000000004
WIN_PARTS="$WIN_EFI,$WIN_MSR,$WIN_OS,$WIN_RE"

D_WIN="nvme|0|$WIN_ID|CT2000T700SSD3|1.8T|$WIN_PARTS|"
D_DATA="nvme|0|$DATA_ID|Samsung SSD 990 PRO 2TB|1.8T|22222222-aaaa-4bbb-8ccc-000000000001|"
D_GAME="nvme|0|$GAME_ID|WD_BLACK SN850X 1000GB|931.5G|33333333-aaaa-4bbb-8ccc-000000000001|"
D_SATA="sata|0|$SATA_ID|Samsung SSD 870 EVO 500GB|465.8G|$SATA_ID-01|"
D_USB="usb|1|$USB_ID|USB Flash Disk|14.9G|$USB_ID-01|"
D_BLANK="nvme|0||CT2000T700SSD3|1.8T||"

# Usual layout: the data disk comes first, so the choice of FOS alone is wrong
PC=("/dev/nvme0n1|$D_DATA" "/dev/nvme1n1|$D_WIN" "/dev/nvme2n1|$D_GAME" "/dev/sda|$D_SATA" "/dev/sdb|$D_USB")

# A fogx image (d1.partitions + d1.fogx) whose table id and Windows partition
# GUID are given: make_image <name> <label-id> <Windows partition GUID>
make_image() {
    local dir="$WORK/$1"
    mkdir -p "$dir"
    cat >"$dir/d1.partitions" <<EOF
label: gpt
label-id: ${2^^}
device: /dev/nvme0n1
unit: sectors
first-lba: 34
last-lba: 3907029134
sector-size: 512

/dev/nvme0n1p1 : start=2048, size=204800, type=C12A7328-F81F-11D2-BA4B-00A0C93EC93B, uuid=${WIN_EFI^^}, name="EFI system partition"
/dev/nvme0n1p2 : start=206848, size=32768, type=E3C9E316-0B5C-4DB8-817D-F92DF00215AE, uuid=${WIN_MSR^^}, name="Microsoft reserved partition"
/dev/nvme0n1p3 : start=239616, size=3905748992, type=EBD0A0A2-B9E5-4433-87C0-68B6B72699C7, uuid=${3^^}, name="Basic data partition"
/dev/nvme0n1p4 : start=3905988608, size=1040384, type=DE94BBA4-06D1-4D40-A16A-BFD50179D6AC, uuid=${WIN_RE^^}
EOF
    cat >"$dir/d1.fogx" <<EOF
fogx_version=1
mode=os
disk_id=$2
included=1 2 3 4
excluded=
data=
windows=3
EOF
    echo "$dir"
}
IMG_SAME=$(make_image same-disk "$WIN_ID" "$WIN_OS")          # backup of this Windows disk
IMG_PART=$(make_image by-partition "$OLD_ID" "$WIN_OS")       # table id changed since, Windows partition GUID kept
IMG_OTHER=$(make_image other-pc "$OLD_ID" 99999999-aaaa-4bbb-8ccc-000000000003)   # backup of another PC

# ---------------------------------------------------------------- running a case
PASSED=0
FAILED=0

# run_case <description> <expected: disk or "refused"> <type up|down> <fogx> <fogx_disk>
#          <image dir or ""> <image type> <fdrive> <disk entries...>
run_case() {
    local desc=$1 expected=$2 out result
    out=$(
        type=$3 fogx=$4 fogx_disk=$5 imagePath=$6 imgType=$7 fdrive=$8
        shift 8
        DISKS=("$@")
        hd="" disks=""
        getHardDisk
        echo
        echo "CHOSEN: $hd"
    )
    if [[ $out == *REFUSED:* ]]; then
        result=refused
    else
        result=$(echo "$out" | awk '/^CHOSEN:/ { print $2 }')
    fi
    local detail
    detail=$(echo "$out" | grep -o 'REFUSED: .*\|fogx: /dev/[^,]*([^)]*)' | head -1)
    if [[ $result == "$expected" ]]; then
        PASSED=$((PASSED + 1))
        printf 'PASS  %-62s -> %s\n' "$desc" "$result"
    else
        FAILED=$((FAILED + 1))
        printf 'FAIL  %-62s -> %s (expected %s)\n' "$desc" "$result" "$expected"
    fi
    [[ -n $detail ]] && printf '      %s\n' "$detail"
    return 0
}

# ---------------------------------------------------------------- the cases
# Capture with fogx_disk (upper case on purpose: the id is compared in lower case)
run_case "capture, fogx_disk names the Windows disk" /dev/nvme1n1 \
    up os "${WIN_ID^^}" "" mps "" "${PC[@]}"

# Capture on a multi-disk PC without fogx_disk: nothing says which disk to take
run_case "capture, several internal disks, no fogx_disk" refused \
    up os "" "" mps "" "${PC[@]}"

# Single internal disk (the USB stick does not count): the choice of FOS is kept
run_case "capture, single internal disk (plus a USB stick)" /dev/nvme0n1 \
    up os "" "" mps "" "/dev/nvme0n1|$D_WIN" "/dev/sda|$D_USB"

# fogx_disk that no disk carries
run_case "capture, unknown fogx_disk" refused \
    up os "$OLD_ID" "" mps "" "${PC[@]}"

# Restore without fogx_disk: the disk is found from the image (label-id)
run_case "restore, no fogx_disk, disk found by the table id of the image" /dev/nvme1n1 \
    down "" "" "$IMG_SAME" mps "" "${PC[@]}"

# Restore without fogx_disk: the disk is found by the Windows partition GUID
run_case "restore, no fogx_disk, disk found by the Windows partition GUID" /dev/nvme1n1 \
    down "" "" "$IMG_PART" mps "" "${PC[@]}"

# Restore of another PC's image: the Windows disk was replaced by a blank one
run_case "restore, Windows disk replaced: the only blank disk" /dev/nvme1n1 \
    down "" "" "$IMG_OTHER" mps "" "/dev/nvme0n1|$D_DATA" "/dev/nvme1n1|$D_BLANK" "/dev/nvme2n1|$D_GAME" "/dev/sdb|$D_USB"

# Restore with two blank disks and nothing else matching
run_case "restore, two blank disks, nothing matches the image" refused \
    down "" "" "$IMG_OTHER" mps "" "/dev/nvme0n1|$D_BLANK" "/dev/nvme1n1|$D_BLANK" "/dev/nvme2n1|$D_GAME"

# SSDs swapped between M.2 slots: fogx_disk follows the disk
run_case "SSDs swapped between slots, fogx_disk follows the disk" /dev/nvme0n1 \
    down "" "$WIN_ID" "$IMG_SAME" mps "" "/dev/nvme0n1|$D_WIN" "/dev/nvme1n1|$D_DATA" "/dev/nvme2n1|$D_GAME" "/dev/sda|$D_SATA"

# Clone: two disks carry the id of fogx_disk
run_case "clone, two disks carry the fogx_disk id" refused \
    up os "$WIN_ID" "" mps "" "/dev/nvme0n1|$D_WIN" "/dev/nvme1n1|$D_WIN" "/dev/sda|$D_SATA"

# Ordinary capture, without fogx: fogx does not interfere
run_case "ordinary capture without fogx: choice of FOS kept" /dev/nvme0n1 \
    up "" "" "" n "" "${PC[@]}"

# "Host Primary Disk" set in FOG, no fogx_disk: it keeps priority
run_case "capture, Host Primary Disk set, no fogx_disk: kept" /dev/sda \
    up os "" "" mps /dev/sda "${PC[@]}"

# Multi-disk image type: fogx leaves the choice to FOS, even with fogx_disk
run_case "multi-disk image (mpa): choice of FOS kept" /dev/nvme0n1 \
    up os "$WIN_ID" "" mpa "" "${PC[@]}"

echo
echo "$PASSED passed, $FAILED failed"
[[ $FAILED -eq 0 ]]
