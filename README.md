# FogBackup

Back up and restore **Windows and its boot partitions**, without the data
partitions, the way Paragon or similar imaging tools do, on top of
[FOG Project](https://fogproject.org/) 1.6.1. Two parts:

- **FogBackup**, a Windows application that installs itself and keeps
  itself up to date from the FOG server: the only thing users open;
- **fogx**, an extension of FOG: a few files loaded into FOS during each
  task, and a few scripts on the FOG server.

*Documentation: [architecture](docs/ARCHITECTURE.md),
[installation](docs/INSTALL.md), user guide in [English](docs/GUIDE.md)
and [French](docs/GUIDE.fr.md), with a screenshot of every screen.*

**Download:** [latest release](https://github.com/JMMaupin/fogbackup/releases/latest)
(`FogBackup.exe`, 64-bit Windows, self-contained). It runs as is in demo
mode (`FogBackup.exe --demo`); for real use it needs a FOG server with fogx,
which then serves its own build to the PCs.

![FogBackup Home screen](docs/screenshots/home.png)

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
- **FogBackup**, a Windows application served by the FOG server, checks that
  the PC is ready (UEFI, BitLocker, network boot…), prepares FOG through its
  REST API, restarts the PC from the network once, and follows the operation
  live. It also handles Secure Boot (enrolling FOG's key once per PC),
  restoring another PC, and an overview of all PCs and backups.
- **Several FOG servers** (an office one, a travel one…): FogBackup shows the
  backups of all of them side by side, **copies a backup from one server to
  another** (the receiving server reads every file back and compares it with
  the original), and deletes a backup one server at a time through a
  **30-day trash** kept on that server.
- **Restore without a server** (FogBackup 0.12.0): **Copy to drive…** puts a
  backup on a USB SSD or another internal disk of the PC, every file read
  back and checked; **FogBackup Rescue**, a small ISO started from a Ventoy
  stick, restores it offline, Secure Boot on (see [rescue/](rescue/)).
- **Leaves the other PCs alone**: the FOG server answers the network boot
  only of the PCs that have a task on it (PXE filter). Every other PC starts
  from its disk as usual, and several FOG servers can share one LAN.

![What is backed up, and what a restore writes](docs/img/partitions.svg)

Standard FOG captures either the whole disk (data included), or one
partition. Its "Resizable" mode shrinks and moves every NTFS partition of the
source PC, D: included. fogx adds the missing choice.

## Components

![FogBackup and fogx: overall architecture](docs/architecture.svg)

Grey: FOG 1.6.1 as installed, no program file changed. Blue: what fogx adds.
Green: FogBackup. [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) explains, in
three parts, what is used of FOG unchanged (and the exact places fogx touches
it), what fogx adds, and how the whole system works: network boot, several
servers, backup, restore, copy, trash and security.

During a task, the PC runs **FOS** (FOG's small Linux, loaded over the
network). FOS mounts the image storage over NFS, runs `fog.postinit`, which
loads **fogx**; fogx replaces eight FOS functions to select the partitions,
the disk and the partition table. FogBackup steers fogx through FOG **host
kernel arguments** (`fogx=os`, `fogx_disk`, `fogx_wipe`, `fogx_data`,
`fogx_restore_data`, `fogx_pxe`; `fogx_force` and `fogx_parts` for manual
use). On the server, a few scripts (`fogx-pxe-sync`, `fogx-copy`,
`fogx-trash`…) run next to FOG and publish their state in `/fogx-status/`.

## Repository layout

| Path | Content |
| --- | --- |
| [site.conf.example](site.conf.example) | the values of one installation (server address and name, storage, PXE filter, FogBackup's root authority); copy to `site.conf` (one `site*.conf` per server), never committed |
| [fos-extension/](fos-extension/README.md) | fogx: `fog.postinit` (loader) and `fogx.sh` (the extension, runs in FOS) |
| [fos-extension/server/](fos-extension/server/) | FOG server side: `install.sh`, proxy DHCP template, `fogx-pxe-sync`, `fogx-clear-wipe`, `fogx-events`, `fogx-copy`, `fogx-trash`, `fogx-proxy-check`, `fogx-shrink`, `fogx-fingerprint`, systemd units |
| [fogbackup/](fogbackup/README.md) | FogBackup, C# WPF on .NET 10; `tools/publish-vm.sh` (publish to the FOG server), `tools/Get-FogBackup.bat` (download on a PC); FOG 1.6.1 OpenAPI schema in `docs/` |
| [notify/](notify/README.md) | optional relay of FOG events to an HTTP notification endpoint |
| [tests/](tests/) | offline tests of fogx's disk selection (simulated disks, Git Bash) |
| [docs/](docs/) | [ARCHITECTURE.md](docs/ARCHITECTURE.md), [INSTALL.md](docs/INSTALL.md), [GUIDE.md](docs/GUIDE.md), [GUIDE.fr.md](docs/GUIDE.fr.md), [screenshots/](docs/screenshots/), diagrams generated by [diagrams/make_diagrams.py](docs/diagrams/make_diagrams.py) |

## Getting started

![Installation, step by step](docs/img/install-steps.svg)

1. Read [docs/INSTALL.md](docs/INSTALL.md): a Debian 13 VM (Hyper-V on an
   always-on Windows 11 Pro PC, or a NAS hypervisor), FOG 1.6.1, image
   storage on a local disk or a NAS share.
2. Copy `site.conf.example` to `site.conf` and fill it in.
3. On the FOG server: `sudo ./fos-extension/server/install.sh ./site.conf`.
4. On a development PC: `fogbackup/tools/publish-vm.sh` publishes
   FogBackup on the FOG server (once per server, same version everywhere).
5. In FOG: create the `FogBackup` role, the API-only account and its access
   key ([INSTALL.md §9.1](docs/INSTALL.md#91-fog-account-for-fogbackup)).
6. On each PC: `Get-FogBackup.bat` (FogBackup installs itself and adds that
   server), paste the key in Settings, then follow the
   [user guide](docs/GUIDE.md).
7. A second FOG server (another site, a travel server):
   [INSTALL.md §13](docs/INSTALL.md#13-adding-another-fog-server).

To look at FogBackup without a FOG server: `FogBackup.exe --demo`, with the
exe of the [latest release](https://github.com/JMMaupin/fogbackup/releases/latest) (made-up
PC and two servers, nothing changed on the PC; see
[fogbackup/README.md](fogbackup/README.md#demo-mode-and-screenshots)).

## Requirements and limits

- FOG **1.6.1** on Debian 13; network boot on the **local network** only,
  with a **single DHCP server**, its PXE options off. Each FOG server's proxy
  DHCP answers only the PCs that have a task on it, so several FOG servers
  can share a LAN.
- PCs: Windows, **UEFI**, wired Ethernet (or a PXE-capable USB adapter),
  **BitLocker off**. Secure Boot on or off (on: each FOG server's key
  enrolled once per PC).
- Rebuilding a blank disk: **GPT** only.
- File-level backup of user data is out of scope.
- A Hyper-V host cannot back itself up through its own FOG VM.

## Status

Tested on **FOG 1.6.1 with Debian 13**, with real backups and restores on
desktop and laptop PCs (same disk, wiped disk, larger and smaller disk,
Secure Boot on), and with two FOG servers on one LAN (copies, trash, PXE
filter), and offline restores from a USB SSD with FogBackup Rescue, and a Surface Pro 7 backed up through a USB adapter with the FogBackup NetBoot key (FogBackup 0.12.5). The Hyper-V installation variant is documented but
has not been tested end to end yet.

## License

Copyright (C) 2026 FogBackup contributors.

FogBackup, including the fogx extension, is free software: you can redistribute it and/or
modify it under the terms of the **GNU General Public License** as published
by the Free Software Foundation, either **version 3** of the License, or (at
your option) any later version. It is distributed in the hope that it will
be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the full text in
[LICENSE](LICENSE).

This is the license of [FOG Project](https://github.com/FOGProject/fogproject)
itself, which fogx extends (`fogx.sh` replaces functions of FOS's
`funcs.sh`).
