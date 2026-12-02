# fogx

Back up and restore **Windows and its boot partitions**, without the data
partitions, the way Paragon or similar imaging tools do, on top of
[FOG Project](https://fogproject.org/) 1.6.1, driven from a Windows
application, **FogBackup**.

*Documentation: [installation](docs/INSTALL.md), user guide in
[English](docs/GUIDE.md) and [French](docs/GUIDE.fr.md).*

## What it does

- **Backs up the operating system and its boot**: Windows (C:) with the EFI,
  MSR and Recovery partitions, as a dated image on the FOG server's storage.
  Data partitions (D: and others) are **neither read nor overwritten**. They
  are backed up separately with a file backup tool. As a rare exception, a
  data partition of the Windows disk can be added to one backup and is put
  back only on request.
- **Restores** to:
  - the **same disk**: only the Windows and system partitions are written,
    the partition table and D: are left alone;
  - a **new or wiped disk**: the partition table is rebuilt (same GUIDs,
    Windows starts without `bcdboot`), data partitions are recreated empty;
  - a **larger disk**: Windows and data partitions share the extra space in
    proportion to their original sizes;
  - a **smaller disk**: from a reduced copy of the image built on the server
    (`fogx-shrink`), never by touching the source PC.
- **Chooses the right disk** on PCs with several disks: the Windows disk is
  identified by its partition table identifier (`fogx_disk`), which follows
  it from one slot to another. When in doubt, fogx stops without writing.
- **Refuses rather than guesses**: a restore onto a disk that does not match
  the backup stops, with the list of differences, and nothing is written.
- **FogBackup**, a portable Windows application, checks that the PC is ready
  (UEFI, BitLocker, network boot…), prepares FOG through its REST API,
  restarts the PC from the network once, and follows the operation live. It
  also handles Secure Boot (enrolling FOG's key once per PC), restoring
  another PC, and an overview of all PCs.

Standard FOG captures either the whole disk (data included), or one
partition. Its "Resizable" mode shrinks and moves every NTFS partition of the
source PC, D: included. fogx adds the missing choice.

## Components

```text
                Windows PC (UEFI, wired Ethernet)
   ┌──────────────────────────────────────────────────────┐
   │  FogBackup.exe   checks the PC, drives FOG, restarts  │
   │                  the PC from the network once         │
   └───────┬──────────────────────────────────┬────────────┘
           │ HTTPS: FOG REST API,             │ network boot (PXE)
           │ /fogx-status/*.json              │ then FOS + fogx
           ▼                                  ▼
   ┌──────────────────────────────────────────────────────┐
   │  FOG server 1.6.1 (Debian 13 VM: Hyper-V, NAS…)      │
   │   web UI + REST API, MariaDB, TFTP                   │
   │   proxy DHCP (dnsmasq): boot file per PC profile     │
   │   fogx-pxe-sync    fogx_pxe= profiles → dnsmasq      │
   │   fogx-clear-wipe  removes one-shot host arguments   │
   │   fogx-shrink      reduced copy for a smaller disk   │
   │   fogx-events      events for notifications          │
   │   /fogbackup/      FogBackup.exe, version.json       │
   └───────┬──────────────────────────────────────────────┘
           │ storage node: images + fogx loader
           │ (dev/postinitscripts/fog.postinit, fogx.sh)
           ▼
   ┌──────────────────────────────────────────────────────┐
   │  Image storage                                       │
   │   STORAGE=local: /images on a disk of the server     │
   │   STORAGE=nfs:   a NAS share (NFS), FOG master node  │
   └──────────────────────────────────────────────────────┘

   optional: notify/fog_notify.py reads events.json → HTTP endpoint
```

During a task, the PC runs **FOS** (FOG's small Linux, loaded over the
network). FOS mounts the image storage over NFS, runs `fog.postinit`, which
loads **fogx**; fogx replaces a few FOS functions to select the partitions,
the disk and the partition table. FogBackup steers fogx through FOG **host
kernel arguments** (`fogx=os`, `fogx_disk`, `fogx_wipe`, `fogx_data`,
`fogx_restore_data`, `fogx_force`, `fogx_parts`, `fogx_pxe`).

## Repository layout

| Path | Content |
| --- | --- |
| [site.conf.example](site.conf.example) | the values of one installation (server address, storage, FogBackup's root authority, notifications); copy to `site.conf`, never committed |
| [fos-extension/](fos-extension/README.md) | fogx: `fog.postinit` (loader) and `fogx.sh` (the extension, runs in FOS) |
| [fos-extension/server/](fos-extension/server/) | FOG server side: `install.sh`, proxy DHCP template, `fogx-pxe-sync`, `fogx-clear-wipe`, `fogx-events`, `fogx-shrink`, systemd units |
| [fogbackup/](fogbackup/README.md) | FogBackup, C# WPF on .NET 10; `tools/publish-vm.sh` (publish to the FOG server), `tools/Get-FogBackup.bat` (download on a PC); FOG 1.6.1 OpenAPI schema in `docs/` |
| [notify/](notify/README.md) | optional relay of FOG events to an HTTP notification endpoint |
| [tests/](tests/) | offline tests of fogx's disk selection (simulated disks, Git Bash) |
| [docs/](docs/) | [INSTALL.md](docs/INSTALL.md), [GUIDE.md](docs/GUIDE.md), [GUIDE.fr.md](docs/GUIDE.fr.md) |

## Getting started

1. Read [docs/INSTALL.md](docs/INSTALL.md): a Debian 13 VM (Hyper-V on an
   always-on Windows 11 Pro PC, or a NAS hypervisor), FOG 1.6.1, image
   storage on a local disk or a NAS share.
2. Copy `site.conf.example` to `site.conf` and fill it in.
3. On the FOG server: `sudo ./fos-extension/server/install.sh ./site.conf`.
4. On a development PC: `fogbackup/tools/publish-vm.sh` publishes
   FogBackup on the FOG server.
5. On each PC: `Get-FogBackup.bat`, then follow the
   [user guide](docs/GUIDE.md).

## Requirements and limits

- FOG **1.6.1** on Debian 13; network boot on the **local network** only,
  with a **single DHCP server** and the FOG server's proxy DHCP.
- PCs: Windows, **UEFI**, wired Ethernet (or a PXE-capable USB adapter),
  **BitLocker off**. Secure Boot on or off (on: FOG's key enrolled once per
  PC).
- Rebuilding a blank disk: **GPT** only.
- File-level backup of user data is out of scope.
- A Hyper-V host cannot back itself up through its own FOG VM.

## Status

Tested on **FOG 1.6.1 with Debian 13**, with real backups and restores on
desktop and laptop PCs (same disk, wiped disk, larger and smaller disk,
Secure Boot on). FogBackup 0.6.0. The Hyper-V installation variant is
documented but has not been tested end to end yet.

## License

To be decided.
