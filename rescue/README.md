# FogBackup Rescue

A small Linux live ISO that restores a FogBackup backup **without a network
and without a FOG server**: away from the office, FOG server out of reach or
down. The backup is read from a drive plugged into the PC (a USB SSD), or
from a partition of **another** disk of the PC to restore.

The restore follows the same rules as fogx in FOS: `fogx-rescue.sh` loads
[`fos-extension/fogx.sh`](../fos-extension/fogx.sh) and calls its functions
(choice of the disk, comparison with the disk, table of a blank or smaller
disk, data partitions, UEFI boot entry). Only the FOS commands
(`zstd | partclone.restore`, `ntfsresize`) are redone in the script.

| File | Role |
| --- | --- |
| `fogx-rescue.sh` | the restore menu (`dialog`), started at boot on the first console |
| `build-iso.sh` | builds the ISO (Debian 13 live-build) |
| `publish-iso.sh` | uploads the ISO to a FOG server, next to `FogBackup.exe` (Rescue or NetBoot) |
| `netboot/build-netboot.sh` | builds `FogBackup_NetBoot.iso` (see below) |

## What it does

1. Looks for backups on every partition of every disk (NTFS, exFAT, FAT,
   ext2/3/4, btrfs, xfs), each one mounted **read only**. Partitions without
   a backup are unmounted at once.
2. Lists the backups found, most recent first; an incomplete backup (an
   image file missing) is marked and cannot be chosen.
3. Chooses the disk to restore: the original disk of the backup, otherwise
   the only blank disk, otherwise it asks. USB and removable disks are never
   offered; the disk that holds the backup only for a "same disk" restore
   when it is the original disk.
4. Same disk: only the Windows and system partitions are written, the
   partition table and the data partitions are left alone. Disk that does
   not match, or blank disk: the whole disk is rebuilt like the backup
   (same GUIDs), data partitions recreated empty. Data partitions saved in
   the backup are put back only if asked.
5. Checks every image file (`zstd -t`) **before the first write**, shows a
   summary and asks for confirmation; erasing a disk asks twice.
6. Restores, extends NTFS file systems to their partitions where needed
   (larger disk, reduced image), recreates the UEFI boot entry, then
   restarts the PC.

Leaving the menu ("Shell") opens a root shell with every disk unmounted;
`fogx-rescue` starts the menu again. The log of the last restore is in
`/tmp/fogx-rescue.log` (lost at power off).

## Folder layout on the drive

```
<drive>:\FogBackups\<backup>\
    d1.partitions          partition table of the source disk (sfdisk dump)
    d1.mbr                 first sectors of the source disk
    d1p<N>.img             one image per backed-up partition (partclone, zstd)
    d1.fogx                fogx metadata: written LAST
    fogbackup-copy.json    manifest of the copy: name, server, date, size and
                           SHA-256 of every file
```

- A folder is a backup only once `d1.fogx` is there, so `d1.fogx` must be
  the **last file written**: an interrupted copy is then simply not seen.
  FogBackup's **Copy to drive…** (FogBackup 0.12.0 and later) writes this
  layout: it copies into `<backup>.partial\`, `d1.fogx` last, reads every
  file back and checks its SHA-256, then renames the folder.
- A copy made by hand from the FOG storage works too (same files, `d1.fogx`
  last). The rescue looks for `d1.fogx` up to four folder levels below the
  root of each partition; `FogBackups\` is the convention, not a
  requirement. It does not read `fogbackup-copy.json`.
- The drive: exFAT or NTFS (FAT32 cannot hold files over 4 GB). A partition
  of another internal disk of the PC works; a partition of the Windows disk
  itself (D:) only allows a "same disk" restore that does not touch that
  partition.

## Building the ISO

On a Debian 13 (amd64) machine or VM, as root, from a copy of the
repository:

```sh
sudo rescue/build-iso.sh fos-extension/fogx.sh rescue/fogx-rescue.sh FogBackup_Rescue.iso
sudo rescue/build-iso.sh fos-extension/fogx.sh rescue/fogx-rescue.sh FogBackup_Rescue.iso de   # German keyboard
```

- The fourth argument is the console keyboard layout, `us` by default. The
  menus only need the arrow keys and Enter; the layout matters only in the
  shell.
- `build-iso.sh` installs `live-build` if it is missing (remove it
  afterwards with `apt-get purge live-build && apt-get autoremove` if the
  machine has another role, a FOG server for example). The work folder,
  `/var/tmp/fogbackup-rescue` (~3 GB), is deleted at the end.
- The ISO (about 370 MB) uses Debian's signed shim, grub and kernel: it
  boots with **Secure Boot on**. Its boot options include `toram`: the whole
  system is copied to memory at boot, so the stick can be removed without
  harm once the menu is shown.
- After a change to `fogx-rescue.sh`, raise `RESCUE_VERSION` in it: the
  number is shown in the menu title and published in `rescue.json`.

## Publishing it on a FOG server

From Git Bash on the development PC, with the same `site.conf` as
[`fogbackup/tools/publish-vm.sh`](../fogbackup/tools/publish-vm.sh) (values
`FOG_SERVER_IP`, `FOG_SSH`, `FOG_SSH_KEY`, `FOG_SSH_HOSTKEY_ALIAS`, see
[`site.conf.example`](../site.conf.example)):

```sh
rescue/publish-iso.sh FogBackup_Rescue.iso                     # site.conf at the repository root
rescue/publish-iso.sh FogBackup_Rescue.iso site-travel.conf    # another FOG server
```

The ISO is uploaded to a temporary file, its SHA-256 checked on the server,
then renamed, so a download in progress never sees a half-written file. The
server then serves, next to `FogBackup.exe`:

- `http://<FOG_SERVER_IP>/fogbackup/FogBackup_Rescue.iso`
- `http://<FOG_SERVER_IP>/fogbackup/rescue.json`: version, SHA-256, size and
  date, kept apart from `version.json` (which `publish-vm.sh` rewrites).

## FogBackup NetBoot

A second, tiny ISO (about 6 MB) for PCs whose firmware cannot start on the
network through their adapter, typically a USB adapter of another brand
(seen: a Surface Pro 7 with an ASIX AX88179). It only holds FOG's iPXE
loader (`/tftpboot/ipxe.efi` of the FOG server), which drives the adapter
itself (iPXE `axge`, `ecm`, `ncm`... drivers) and then carries on like an
ordinary network start: FOG's proxy DHCP answers the PC if it has a task,
so the PXE filter still applies. The same ISO works with every server.

- UEFI only; `ipxe.efi` is not signed, so **Secure Boot must be off**.
- Built on the development PC (Git Bash on Windows), nothing to install:
  `make-fat.py` writes the FAT12 boot image in Python, `make-iso.ps1` makes
  the ISO with Windows' IMAPI2 (El Torito, EFI platform, no emulation; the
  loader is also in the ISO tree, for Ventoy).

```sh
rescue/netboot/build-netboot.sh FogBackup_NetBoot.iso                    # site.conf at the repository root
rescue/publish-iso.sh FogBackup_NetBoot.iso                              # then on each server
rescue/publish-iso.sh FogBackup_NetBoot.iso site-travel.conf
```

Served as `http://<FOG_SERVER_IP>/fogbackup/FogBackup_NetBoot.iso`, with
`netboot.json`. On a Ventoy stick, put it next to `FogBackup_Rescue.iso`.
FogBackup (0.12.5 and later) tells the user to start from it when the
network start adapter is a USB adapter without a firmware entry of its own.

Publish the same ISO on every FOG server.

## Booting it from a Ventoy stick

1. Download `FogBackup_Rescue.iso` from a FOG server **before leaving**
   (address above) and copy it into any folder of a
   [Ventoy](https://www.ventoy.net/) USB stick. Without Ventoy, the ISO can
   also be written to a stick of its own (it is a hybrid ISO: Rufus in DD
   mode, or `dd`).
2. Copy the backup to a drive (see the layout above).
3. To restore: plug in the Ventoy stick **and** the backup drive, start the
   PC from the stick (boot menu key of the PC), choose
   `FogBackup_Rescue.iso`, then **Boot in normal mode**.
4. Follow the menu. At the end, press Enter: the PC restarts; remove the USB
   drives while it restarts.

With Secure Boot on, Ventoy itself must have been enrolled once on the PC
(see Ventoy's documentation); the ISO's own boot chain is signed by Debian.
