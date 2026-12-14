# fogx extension — Windows and system partitions, without the data

Extension of FOS (the Linux of FOG 1.6.1 that runs the tasks) to back up a
PC **the way Paragon does**: Windows **with its system partitions** (EFI,
MSR, Recovery), never the data partitions (D: and others), then restore to
the same disk or to a new disk.

| File | Role | Installed as (by `server/install.sh`) |
| --- | --- | --- |
| [fog.postinit](fog.postinit) | loader, run by FOS at the start of every task; during FOG's own "Enroll Secure Boot" task, also sets the next boot to the network (`BootNext`) so that the blue MokManager screen appears | `$IMAGES_DIR/dev/postinitscripts/fog.postinit` (FOG's original kept once as `fog.postinit.before-fogx`) |
| [fogx.sh](fogx.sh) | the extension (replaces 8 functions of `funcs.sh`, keeps the originals as `fogx_orig_*`) | `$IMAGES_DIR/dev/postinitscripts/fogx.sh` |
| [server/install.sh](server/install.sh) | installs everything below on the FOG server from `site.conf`; idempotent | run from a copy of the repository: `sudo ./fos-extension/server/install.sh ./site.conf` |
| — | settings of the server scripts (`FOG_SERVER_IP`, `LAN_NETMASK`, `STORAGE`, `IMAGES_DIR`, `NFS_EXPORT`, `PXE_FILTER`, `PXE_TASK_TTL`), written by `install.sh` | `/etc/fogx/fogx.conf` |
| [server/fogx-shrink.sh](server/fogx-shrink.sh) | creates on the server a shrunk variant of an image (smaller disk); reads `/etc/fogx/fogx.conf` | `/usr/local/sbin/fogx-shrink` |
| [server/fogx-pxe-sync.sh](server/fogx-pxe-sync.sh) | list of the PCs the proxy answers (PXE filter) and network boot file of each (`fogx_pxe=` profiles), see [Which PCs are answered](#which-pcs-are-answered-pxe_filter) and [Network boot profiles](#network-boot-profiles-fogx_pxe) | `/usr/local/sbin/fogx-pxe-sync`, `fogx-pxe-sync.service`, `fogx-pxe-sync.timer` (10 s), `/etc/fogx/pxe-hosts` |
| [server/fog-proxy.conf.in](server/fog-proxy.conf.in) | template of the dnsmasq proxy DHCP (filter and profiles through tags); markers `@FOG_SERVER_IP@`, `@LAN_NETMASK@`, `@LAN_INTERFACE@`, `@PXE_FILTER_LINE@` filled in by `install.sh` | `/etc/dnsmasq.d/fog-proxy.conf` |
| [server/fogx-proxy-check.py](server/fogx-proxy-check.py) | sends one network boot request for a made-up card (`02:66:6f:67:78:78`) and lists who answers: another server that answers unknown PCs (it would race the right one) and the DHCP servers | `/usr/local/sbin/fogx-proxy-check`, `fogx-proxy-check.service`, `fogx-proxy-check.timer` (1 h), `fogx-status/proxies.json`; also run at the end of `install.sh` |
| [server/fogx-fingerprint.sh](server/fogx-fingerprint.sh) | prints the SHA-256 of the server's root authority (`ca.cert.der`), to compare with the one FogBackup shows on **Get from server**; any user | `/usr/local/bin/fogx-fingerprint`; also printed by `install.sh` |
| — | iPXE of FOG 1.5.9 for the `ipxe-1.5.9` profile, downloaded by `install.sh` from FOG's GitHub repository and checked against a fixed SHA-256 (a warning if offline) | `/tftpboot/old-1.5.9/snponly.efi` |
| [server/fogx-events.py](server/fogx-events.py) | FOG events for notifications, see [../notify/README.md](../notify/README.md) | `/usr/local/sbin/fogx-events`, `fogx-events.service`, `fogx-events.timer` (15 s), `/var/www/html/fogx-status/events.json` |
| [server/fogx-clear-wipe.sh](server/fogx-clear-wipe.sh) | safeguard: removes the single-use arguments (`fogx_wipe`, `sbmokpw`, `fogx_data`, `fogx_restore_data`) from every host without a task in progress, every minute | `/usr/local/sbin/fogx-clear-wipe`, `fogx-clear-wipe.timer` (1 min), log `/var/log/fogx-clear-wipe.log` |
| [server/fogx-copy.py](server/fogx-copy.py) | copies to this server a backup of another FOG server, requested by FogBackup (**Copy here**, followed in Activity): read-only NFS from the source's storage, every file read back and compared (SHA-256), nothing overwritten; see [Copies between FOG servers](#copies-between-fog-servers-fogx-copy) | `/usr/local/sbin/fogx-copy`, `fogx-copy.service`, `fogx-copy.timer` (15 s), `fogx-status/copy-<id>.json` and `copy-service.json`, state `/var/lib/fogx/copy/`, log `/var/log/fogx-copy.log` |
| [server/fogx-trash.py](server/fogx-trash.py) | **trash** of the backups (FogBackup 0.11.0): a deleted image record gets its folder moved to `<storage>/.fogx-trash/<key>` (original record kept to put it back), deleted for good after 30 days; runs the request records `[fogx-untrash] <key>` / `[fogx-purge] <key>` then deletes them; no extra FOG rights; see [Trash](#trash-fogx-trash) | `/usr/local/sbin/fogx-trash`, `fogx-trash.service`, `fogx-trash.timer` (15 s), `fogx-status/trash.json`, state `/var/lib/fogx/trash/`, NFS mount (read-write) `/run/fogx-trash/sN` only while moving, log `/var/log/fogx-trash.log` |
| [server/fogx-export.php](server/fogx-export.php), [server/fogx-export.conf](server/fogx-export.conf), [server/run-fogx-export.mount.in](server/run-fogx-export.mount.in), [server/run-fogx-export.automount](server/run-fogx-export.automount) | **Copy to drive** (FogBackup 0.12.0): serves over HTTPS the files of a backup to the PC that presents the FOG access key (checked by FOG's API: reading the image record); `Range` to resume; storage mounted **read only on demand** on `/run/fogx/export` (automount, unmounted after 2 min without use: nothing runs when idle); files sent by **Apache itself** (`mod_xsendfile`, `X-Sendfile` header; without the module the page sends them, slower). On a NAS that hosts the FOG VM, `NFS_EXPORT_READ` in `site.conf` keeps these reads inside the NAS | `/var/www/html/fogx-export/index.php`, `/etc/apache2/conf-available/fogx-export.conf`, `/etc/systemd/system/run-fogx-export.{mount,automount}` |
| — | state files read by FogBackup (`pxe.json`, `unknown.json`, `proxies.json`, `<image>.json` of `fogx-shrink`, `events.json`, `copy-<id>.json`, `copy-service.json`, `trash.json`); readable without authentication on the LAN | `/var/www/html/fogx-status/` |
| [../tests/fogx-disk-selection.sh](../tests/fogx-disk-selection.sh) | offline test bench of the disk choice (simulated disks) | not installed |

## Installation

Prerequisites: FOG 1.6.1 installed on the server (Debian 13), without a DHCP
service or proxy DHCP of its own; the network boot options of the existing
DHCP server disabled; the packages `dnsmasq`, `mariadb-client`, `python3`,
`xz-utils`, `cpio`, and `nfs-common` (required with `STORAGE=nfs`;
otherwise needed to receive copies of backups from another FOG server,
`install.sh` warns without it). The whole
procedure is in [../docs/INSTALL.md](../docs/INSTALL.md).

On the FOG server, from a copy of the repository:

```sh
cp site.conf.example site.conf      # then edit it
sudo ./fos-extension/server/install.sh ./site.conf
```

`install.sh`:

- refuses to run if FOG is not installed (`/var/www/html/fog` missing), if
  `site.conf` is incomplete (`FOG_SERVER_IP`, `LAN_NETMASK`, `STORAGE`,
  `IMAGES_DIR`, and `NFS_EXPORT` with `STORAGE=nfs`), if `FOG_SERVER_IP` is
  not an address of this server, or if a command it needs is missing (it
  names the packages to install);
- writes `/etc/fogx/fogx.conf`, the values of `site.conf` used on the server
  (same names, shell syntax);
- installs the scripts in `/usr/local/sbin`, the systemd units, the state
  folder `fogx-status` under the web root (and removes the cron file of
  installations made before 2026-12-12);
- stops and disables the FOG services FogBackup never uses, and leaves the
  reads of `/fogx-status/` out of Apache's access log
  (`fogx-access-log.conf`); makes `systemd-timesyncd`, PHP's session cleanup
  and `/etc/cron.d/php` quiet: idle, the server writes nothing to disk. FOG's
  installer enables these services again: run `install.sh` after updating
  FOG;
- renders `fog-proxy.conf.in` into `/etc/dnsmasq.d/fog-proxy.conf` (the
  interface is the one that carries `FOG_SERVER_IP`), checks it with
  `dnsmasq --test`, and restarts dnsmasq when it changed; it warns if FOG's
  own proxy DHCP (`/etc/dnsmasq.d/ltsp.conf`) is present;
- copies `fog.postinit` and `fogx.sh` to `$IMAGES_DIR/dev/postinitscripts/`;
- downloads one file, FOG 1.5.9's iPXE (`/tftpboot/old-1.5.9/snponly.efi`),
  checked against a fixed SHA-256; offline, it only warns;
- at the end, runs `fogx-proxy-check` (warns if another server answers
  unknown PCs) and prints the fingerprint of the server's root authority,
  to compare with FogBackup's **Get from server**.

Image storage (`STORAGE` in `site.conf`):

- `local`: the images are in `IMAGES_DIR` (FOG's `/images`) on the server
  itself, FOG's own storage node. Nothing is mounted.
- `nfs`: the images are on a NAS share (for example Synology), declared as
  FOG's master storage node. `install.sh` mounts `NFS_EXPORT` on
  `IMAGES_DIR` to copy the postinit scripts, then unmounts it if it mounted
  it; `fogx-shrink` mounts it there when it needs it.

`install.sh` is idempotent: it shows each file as `installed` or
`unchanged`, and only restarts what changed. After any change to these
files or to `site.conf`, run it again. fogx is used from the next task on,
nothing to restart.

## Why an extension

FOG can only capture "the whole disk", "the table only" or **one**
partition. The Resizable mode shrinks and enlarges again every NTFS
partition, D: included. The "Partition N only" mode only takes C:: the boot
must then be rebuilt by hand on a new disk. fogx adds the missing choice.

## Usage

1. Image: **Multiple Partition Image - Single Disk (Not Resizable)**,
   partition **Everything**. Name: `<pc>-os-<date>`.
2. Host: **Host Kernel Arguments** = `fogx=os`.
3. Capture: FOS shows the list of partitions (CAPTURE / skip) before
   starting.
4. Restore: nothing to set. FOS recognizes the image (file `d1.fogx`) and
   chooses by itself:

| Target disk | What fogx does |
| --- | --- |
| The same disk (Windows and system partitions with the same number, same start, same type, same GUID, size at least equal) | partition table **not rewritten**; only these partitions are restored; a partition enlarged since is extended again; **D: untouched** |
| Blank disk (no partition) | table recreated (same GUIDs, Windows boots without `bcdboot`); last data partition extended to the end of the disk, formatted empty (NTFS, same name) |
| Blank disk too small | **stop**, with the minimum size needed |
| Any other case | **stop, nothing is written**, with the list of differences |

Optional host arguments (separated by spaces):

- `fogx_parts=1,2,3,4`: forced list of the partitions to capture (otherwise
  automatic detection);
- `fogx_force=1`: restores even if the partition GUIDs differ (disk cloned by
  another tool);
- `fogx_wipe=1`: **erases the whole disk** and handles it as blank (the data
  partitions are lost). Removed automatically since 2026-12-01:
  `fogx-clear-wipe` (timer of the FOG server, every minute) removes it from
  every host that has no task in progress (Queued, Checked In, In-Progress).
  Set it **after** creating the task, otherwise it can be removed between
  the two (FogBackup does it in this order).
- `fogx_data=<GUID>[,<GUID>]` (since 2026-12-01, at capture): adds these
  **data** partitions to the backup, found by their unique GPT partition
  GUID (PARTUUID; `Get-Partition | select Guid` on Windows). A GUID that is
  missing or does not name a data partition: stop, nothing is captured.
  Written to `d1.fogx` (`data=`). Single use, like `fogx_wipe` (set after the
  task, removed by `fogx-clear-wipe`).
- `fogx_restore_data=1` (at restore): also puts back the data partitions of
  the image. **Without it, they are handled as not backed up**: untouched on
  the same disk, recreated empty on an erased disk. With it, they are
  checked like Windows on the same disk (same start, type, GUID, size at
  least equal), and on a disk of another size they take their proportional
  share **without going below their original size** (otherwise stop "disk
  too small"), then are enlarged. Single use, like `fogx_wipe`.
- `fogx_disk=<id>` (since 2026-12-02, **permanent**): names the Windows
  disk, see the next section. Set by FogBackup 0.5.3 at every backup and
  restore started from the PC.

## Disk choice (since 2026-12-02)

FOS takes the **first internal disk** it finds (`getHardDisk`). On a PC
with several SSDs, it is not necessarily the Windows one, and the order
changes if an SSD is moved from one M.2 slot to the other. When restoring,
the wrong disk would be written.

FOG's "Host Primary Disk" is not enough: it recognizes a disk by its path,
its size, its serial number or its WWN. Two SSDs of the same capacity have
the same size to the byte. For an NVMe, Windows gives an EUI serial number
(`0000_0000_…`), not the one Linux reads.

fogx therefore replaces `getHardDisk`, for single-disk images (`n`, `mps`,
`dd`), and chooses in this order:

1. **`fogx_disk=<id>`**: the disk whose table carries this identifier
   (`PTUUID` from blkid: GPT disk GUID, or MBR signature as 8 hexadecimal
   digits). It is written on the disk itself and so follows it from one
   slot to another. On the Windows side: `MSFT_Disk.Guid`
   (`Get-Disk | select Number, Guid`);
2. when restoring, if there is no identifier or it is not found: the
   **original disk of the backup**, the one that carries the `label-id` of
   `d1.partitions` or the GUID of the Windows partition of the image;
3. when restoring, otherwise: the **only blank disk** (Windows disk replaced
   by a new one).

**Stop, nothing is read or written**, if:

- `fogx_disk` names a disk that is not there, and nothing else fits;
- several disks carry the same identifier (clone);
- several disks carry the partitions of the backup;
- in a fogx task (`fogx=os` or image with `d1.fogx`), the PC has several
  internal disks and nothing says which one to take.

The screen shows it at the start of the task: `fogx: /dev/nvme1n1 (fogx_disk,
CT2000T700SSD3)`, or "disk of the backup", or "only blank disk". A "Host
Primary Disk" set in FOG keeps priority when `fogx_disk` is absent. USB and
removable disks are never chosen automatically.

## Partition detection (capture)

| Role | Recognized by | Captured |
| --- | --- | --- |
| efi | GPT type `C12A7328…` (or MBR `0xef`) | yes |
| msr | GPT type `E3C9E316…` | yes |
| recovery | GPT type `DE94BBA4…` (or MBR `0x27`) | yes |
| system | NTFS with `bootmgr` or `Boot\BCD` (System Reserved of an MBR disk) | yes |
| windows | NTFS with `Windows\System32\config\SYSTEM` (mounted read-only) | yes |
| data | everything else | **no**: neither read, nor shrunk, nor checked (BitLocker included) |

There must be **exactly one** Windows partition, otherwise stop (case of a
hibernated or encrypted partition: its name is given in the message).

`d1.fogx` (in the image): disk identifier (`disk_id=`, since 2026-12-02),
captured and excluded lists, role, filesystem, size and volume name of each
partition, minimum size of Windows (`ntfsresize --info`, for a later
restore to a smaller disk).

## Limits

A disk of another size is handled: see
[Disk of another size](#disk-of-another-size-proportional-layout-since-2026-12-01)
and [Smaller disk: `fogx-shrink`](#smaller-disk-fogx-shrink-v2-since-2026-12-01).

- Blank disk: GPT only (an MBR disk in Legacy mode must go through the
  manual procedure).
- If the loader does not run (files missing from `dev/postinitscripts`, NFS
  mount failed), FOS does its original "Everything" capture, **D:
  included**. It is slow, but nothing is destroyed. It shows by the "fogx
  loaded" message at the start of the task, and by a `d1p5.img` in the
  image.

## Tests

Logic tested on a PC (Git Bash, FOS functions simulated) with the real
partition table of a Dell Latitude E5420:

- table built for 250 GB, 1 TB and 200 GB;
- refusal for 128 GB;
- comparison with the disk in place: identical, C: enlarged, other GUID
  (with and without `fogx_force`), Recovery moved, MBR table, blank disk,
  filesystem without a table;
- `funcs.sh` loaded twice.

Disk choice (2026-12-02): [../tests/fogx-disk-selection.sh](../tests/fogx-disk-selection.sh),
a bench of simulated disks reproducing a desktop with three NVMe SSDs (two
of them 2 TB), a SATA SSD and a USB stick: `fogx_disk` found; SSDs swapped
between M.2 slots; capture without an identifier on a multi-disk PC
(refused); unknown identifier (refused); restore found from the image (by
table identifier, by Windows partition GUID); only blank disk; clone
(refused); ordinary capture without fogx (choice of FOS kept). The reference
`getHardDisk` was read in `init.xz` of FOG 1.6.1. Run it with
`bash tests/fogx-disk-selection.sh` (exit status 0 when every case passes).

Real trials:

- 2026-11-30, Dell Latitude E5420: capture (D: not read) then in-place
  restore (C: back to its state at capture, D: untouched, table kept);
  **successful**;
- 2026-11-30, HP ProDesk 400 G3 (test PC): capture, in-place restore,
  **refusal** of the Dell's image (different GUIDs and Recovery, nothing
  written), then the Dell's image with `fogx_wipe=1`: disk erased, Dell's
  table recreated, D: empty, the Dell's Windows boots on the HP;
- limit found: after an erase, the UEFI entry "Windows Boot Manager" of the
  firmware points to the old EFI partition; the PC boots another device
  (USB stick) or shows an error. Windows recreates the entry at its first
  boot (started, for example, from a rescue USB stick such as Medicat → F4 →
  "Search and boot Windows") — fixed since, see
  [UEFI boot entry](#uefi-boot-entry-since-2026-12-01-tested-and-validated);
- 2026-12-01: refusal of an SSD that is too small (HP image, 247 GB, on a
  240 GB SSD), then the Dell's image on this **blank** SSD without
  `fogx_wipe`: table created, D: empty, the Dell's Windows boots on the HP,
  all its devices recognized;
- 2026-12-01, **larger disk** (HP image made on 240 GB, Samsung 500 GB SSD,
  `fogx_wipe=1`): C: 110 → 229.8 GiB (filesystem enlarged), Recovery moved
  behind C: (Windows RE still "Enabled"), D: 234.9 GiB empty, direct boot.
  Before this fix, the original table was kept and only D: (last partition)
  took the extra space; and `fogx_wipe=1` did not erase a disk whose table
  matched (C: restored in place, D: kept).

## Disk of another size: proportional layout (since 2026-12-01)

On a blank or erased disk (`fogx_wipe=1`, which **always** erases):

| Disk | Table |
| --- | --- |
| same size as the backup's (within 1 GiB, `last-lba` of the dump) | original table; the last data partition extends to the end |
| larger | partitions before Windows unchanged; Windows and data in proportion to their original sizes (no data: everything to Windows); Recovery keeps its size, laid out right after; Windows filesystem enlarged |
| smaller | refused, unless the image is shrunk (`fogx-shrink`): same proportion, Windows never below its shrunk filesystem |

Dry run (table of the 240 GB image): 500 GB → C: 246.7 GB, D: 252.2 GB;
1 TB → C: 494 GB, D: 505 GB; without a data partition, 500 GB → C: 498.9 GB.

## Smaller disk: `fogx-shrink` (v2, since 2026-12-01)

**Rule: the capture never touches the disk of the backed-up PC** (no
shrinking, no partition moved, no `pagefile.sys` deleted). FOG's
"Resizable" mode, which shrinks and moves the partitions of the source PC
before capturing them, is ruled out.

To restore to a smaller disk, a shrunk variant of the image is created **on
the server**, on demand:

```sh
ssh <admin account>@<FOG server>
sudo fogx-shrink <image>        # creates <image>-small, registered in FOG
```

Source: [server/fogx-shrink.sh](server/fogx-shrink.sh), installed as
`/usr/local/sbin/fogx-shrink` on the FOG server. It uses the tools of FOS
itself (extracted from `init.xz` into `/var/lib/fogx/fos`), works in the
image store given by `/etc/fogx/fogx.conf` (`IMAGES_DIR`; with
`STORAGE=nfs`, it first mounts `NFS_EXPORT` there), restores the Windows
partition into a sparse file (`.fogx-work/`, deleted at the end), shrinks
the filesystem to the used size + max(1 GiB, 5 %), captures it again in the
FOS format (partclone + zstd), checks the image and completes `d1.fogx`
(`shrunk=1`, `shrunk_from`, `part.N.fs_bytes`). The other files are hard
links.

**Progress** (since 2026-12-01): published during the work in
`/var/www/html/fogx-status/<image>.json`, served by the FOG server at
`https://<FOG_SERVER_IP>/fogx-status/<image>.json` (local network; image
name and progress only). Fields: `state` (`running`, `done`, `failed`),
`step` (`start`, `restore` 1–39 %, `shrink` 40 %, `capture` 50–84 %,
`verify` 85–97 %, `register` 98 %), `percent`, `message` (shown by
FogBackup), `started`, `updated` (refreshed every 3 s, even during
`ntfsresize`). The percentages come from the read position in the source
image (`/proc/<pid>/fdinfo`) or from the size of the image being written.
FogBackup ("Restore another PC") shows it and selects the copy when it is
ready. Trial of 2026-12-01 on `hp-prodesk400g3-os-2026-12-01-1610`: 25 min,
steady progress, Windows shrunk from 118 to 33 GB.

When a shrunk image is restored:

- disk large enough for the original table: original table, then the
  Windows filesystem is enlarged to its partition;
- disk too small: the partitions before Windows keep their place; Windows
  and the data partitions share the space **in proportion** to their
  original sizes (choice of the user), Windows never below the size of its
  shrunk filesystem; the system partitions that follow (Recovery) keep
  their size and are shifted; a data partition smaller than 1 GiB is not
  recreated.

Tried on 2026-12-01: HP image (C: 230 GB, D: 235 GB on 500 GB) shrunk to
30.7 GB by `fogx-shrink` (23 min), restored to a 240 GB SSD: C: 118.1 GB,
D: 120.8 GB, Recovery shifted, WinRE still enabled, direct boot.

Possible limit: if Recovery is shifted, WinRE can end up disabled
(`reagentc /info`); Windows boots, `reagentc /disable` then
`reagentc /enable` enables it again.

## UEFI boot entry (since 2026-12-01, tested and validated)

After `restoreUUIDInformation` (which gives the partitions back the GUIDs
of the image), fogx checks with `efibootmgr -v` that a firmware entry
points to `bootmgfw.efi` on the restored EFI partition (found by its GUID).
Otherwise, it creates one, "Windows Boot Manager", placed first in the boot
order. It deletes no entry. In legacy BIOS boot, nothing.

Tried on 2026-12-01 on the HP ProDesk: after a restore with erase, the PC
boots directly into the restored Windows, without a rescue stick; message
shown: "fogx: creating the UEFI boot entry for Windows....Done".

## Which PCs are answered (`PXE_FILTER`)

The proxy DHCP answers only the PCs listed in `/etc/fogx/pxe-hosts`
(`dhcp-ignore=tag:!known`), with `PXE_FILTER=tasks` (default, in
`site.conf`). `fogx-pxe-sync` lists:

- a PC with a FOG task waiting (for less than `PXE_TASK_TTL` hours, 24 by
  default) or running on **this** server;
- a PC on its way to trusting the server's Secure Boot key (profile
  `secureboot*`, `sbenrollvia` not yet `mok`, `db` or `trusted`).

Any other PC gets no answer: it tries for about a minute, then starts from
its disk. Consequences:

- the FOG menu and quick registration are not reachable without a task;
- several FOG servers can share one LAN, each answering its own tasks;
- a task still waiting after `PXE_TASK_TTL` hours stops attracting its PC.
  It is reported as stale in `pxe.json`, not cancelled.

The PCs ignored in the last 15 minutes are listed in `fogx-status/unknown.json`
(MAC address, firmware, attempts). FogBackup's **New PC…** registers them.
dnsmasq logs them as `proxy-ignored` (`journalctl -u dnsmasq`).

`PXE_FILTER=all` answers every PC that boots from the network, as plain FOG
does. Use it with a single FOG server on the LAN only. The value is written
into `fog-proxy.conf` by `install.sh`: run it again after a change.

## Network boot profiles (`fogx_pxe`)

The proxy DHCP of the FOG server (dnsmasq, `/etc/dnsmasq.d/fog-proxy.conf`)
sends each PC the first program to boot: `snponly.efi` (not signed) by
default. A PC can have a profile, set in the kernel arguments of its FOG
host (FogBackup does it from its analysis of the PC):

| Host argument | Boot file | Use |
| --- | --- | --- |
| `fogx_pxe=secureboot` | `secureboot/snponly-shimx64.efi` | signed chain (Secure Boot) |
| `fogx_pxe=secureboot-ipxe` | `secureboot/ipxe-shimx64.efi` | same, with iPXE's network drivers |
| `fogx_pxe=ipxe-1.5.9` | `old-1.5.9/snponly.efi` | older iPXE (ASUS X201EP: the recent `snponly.efi` hangs) |

`fogx-pxe-sync`, run every 10 s, writes the list MAC → tags (the PCs
answered and their profile) to `/etc/fogx/pxe-hosts` and has dnsmasq read it
again when it changes. It publishes the state to
`https://<FOG_SERVER_IP>/fogx-status/pxe.json` (filter, PCs answered and why,
stale tasks). FogBackup reads it before restarting a PC on the network, and
reads the `pxe.json` of every other server to find a task of the same PC
there. Log:
`/var/log/fogx-pxe-sync.log` (changes only).

## Copies between FOG servers (`fogx-copy`)

FogBackup (0.10.0, **Copy here** since 0.11.0) copies a backup from one FOG
server to another. Nothing is copied by FogBackup itself: it creates, on the
receiving server, the **image record** (same name, folder, date, partition
sizes, type, format and compression as the original) with a request line at
the top of its description:

```text
[fogx-copy] src=<address>:<export> from=<name of the source server>
```

`<address>:<export>` is the master storage node of the source (column
`masternode` of the list of storage groups, readable with the
`storagegroup.view` right the `FogBackup` role already has).

`fogx-copy`, run every 15 s on the receiving server (one copy at a time,
oldest request first):

1. mounts the source's export **read-only** over NFS, and this server's
   master storage (read from FOG's database; mounted over NFS when it is on
   another machine), under `/run/fogx-copy`;
2. refuses a folder already there that does not come from an interrupted
   copy (**nothing is ever overwritten**), and a storage without enough free
   space (2 GB kept);
3. copies file by file: SHA-256 of the source while reading, written to
   `.<name>.part`, then the copy is **read back** (cache dropped) and its
   SHA-256 compared before it is renamed;
4. at the end, writes the size on the server and replaces the request line
   with `Copied from <source> on <date>.`: the backup can now be restored.

A copy not yet finished and verified is not a backup: FogBackup leaves it
out of the backup lists and of the restores. On failure the line becomes
`[fogx-copy-failed] …`. **Retry** and **Cancel / Discard** in FogBackup
delete the record (`image.delete`) rather than edit it: Retry creates it
again at once and `fogx-copy` resumes with the files already verified
(state per image folder in `/var/lib/fogx/copy/`); a deleted record stops a
copy in progress within 20 s, and the folder **that copy created** (never
another one) is removed, after a minute for a failed copy. The original is
never modified.

Progress: `fogx-status/copy-<id>.json` (state `running`, `done`, `failed`,
`cancelled`, step, percent, bytes, estimated time left); `copy-service.json`
tells FogBackup that `fogx-copy` is installed (without it, Copy here is
disabled). `fogx-events` turns finished and failed copies into events
(`kind` `copy`). Log: `/var/log/fogx-copy.log`.

Speed: about 60 MB/s between two servers of a gigabit LAN, read-back
included. Slower than a backup: everything goes through the receiving FOG
server (receive, write, read back, two SHA-256 per byte), whereas in a
backup the PC writes straight to the storage and compresses with its own
processor.

## Trash (`fogx-trash`)

A backup is deleted **one at a time, on one server**, from FogBackup's
details window (**Move to trash…**). FogBackup never deletes anything on its
own, and the `FogBackup` role needs **no extra right**:

- **Move to trash** deletes the FOG image record (`image.delete`; FOG's API
  touches no file). `fogx-trash`, run every 15 s, keeps a snapshot of the
  images table (`/var/lib/fogx/trash/snapshot.json`); when a known record is
  gone while its folder exists, it moves the folder to
  `<storage>/.fogx-trash/<key>` (a plain rename on the same file system) and
  keeps the original record. 30 days later it deletes it for good.
- **Put back** and **Delete now** (FogBackup's Trash screen) go through a
  **request record** created by FogBackup, named `fogx-req-<…>`, whose
  description is `[fogx-untrash] <key>` or `[fogx-purge] <key>`. `fogx-trash`
  runs it, publishes the outcome in `fogx-status/trash.json` and deletes the
  request record (Put back rewrites it with every field of the original:
  same name, note and storage group, new image id). Request records never
  show anywhere in FogBackup.
- FogBackup refuses Move to trash for an image **protected** in FOG, being
  written by a backup, or read by a restore or a copy (checked again on the
  server just before).
- An image deleted in FOG's web interface **without** its files also goes to
  the trash. Never touched: an unknown folder (no known record pointed to
  it), a folder still used by another record, the folder of a copy in
  progress (`/var/lib/fogx/copy/`).

When the master storage is on another machine (`STORAGE=nfs`), its export is
mounted read-write under `/run/fogx-trash/sN` only while moving, then
unmounted. State: `/var/lib/fogx/trash/` (entries in `items/`); log:
`/var/log/fogx-trash.log`.
