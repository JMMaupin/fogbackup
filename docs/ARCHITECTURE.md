# Architecture

How the pieces of FogBackup fit together (the Windows application and fogx,
its extension of FOG): what runs where, what was added to FOG
and what was left as FOG ships it, and what happens during a backup and a
restore. For the installation, see [INSTALL.md](INSTALL.md); for daily use,
the [user guide](GUIDE.md).

*Audience: IT staff who install or maintain the system. No knowledge of FOG
is assumed beyond what the [FOG documentation](https://docs.fogproject.org/)
covers.*

## In one paragraph

A technician opens **FogBackup** on a Windows PC and clicks **Back up**.
FogBackup checks the PC, prepares the **FOG server** through its REST API
(PC registered, dated image created, capture task queued), then restarts the
PC **once** from the network. The PC loads **FOS**, FOG's small Linux, which
copies the disk to the **image storage**. The **fogx** extension, loaded into
FOS at each task, limits the copy to Windows and its boot partitions, picks
the right disk, and refuses any restore that does not match. The PC then
restarts into Windows by itself, and FogBackup shows the outcome. A restore
follows the same path in the other direction.

## Overall picture

![FogBackup and fogx: overall architecture](architecture.svg)

Colours: **grey**, FOG 1.6.1 as installed, not modified; **blue**, what fogx
adds; **green**, the FogBackup application; **yellow**, the hardware.
Numbers: the steps of one backup, described in
[One backup, step by step](#one-backup-step-by-step).

## The pieces

### On the Windows PC: FogBackup

A single `FogBackup.exe` (C# WPF, .NET 10, self-contained), run as
administrator. At its first start it installs itself in
`C:\Program Files\FogBackup\`, then keeps itself up to date from the FOG
server it is connected to (`/fogbackup/version.json`, SHA-256 checked).
Source: [fogbackup/](../fogbackup/README.md).

| What it does | How |
| --- | --- |
| Checks that the PC can be backed up | UEFI, Secure Boot, BitLocker, fast startup, hibernation, network cable on the FOG network, UEFI IPv4 network boot entry, display (WMI, `bcdedit`, `powercfg`) |
| Describes the Windows disk | partitions, roles, used space, disk identifier (`Get-Disk` GUID) |
| Prepares FOG | REST API with a Bearer token: registers the PC (host), creates the dated image, writes the host arguments, queues the task |
| Starts the PC from the network, once | `bcdedit /set {fwbootmgr} bootsequence` on the UEFI IPv4 entry, then restart. The boot order stays unchanged |
| Follows the task live | FOG's task list (state, percentage, GB, time left), on this PC or any other |
| Secure Boot | has the PC enrol FOG's key once ("Trust FOG"), then marks it in FOG |
| Restore another PC | prepares a deploy for a PC that no longer starts, from any working PC |
| Overview | the **PCs** screen: every PC known to every FOG server of the settings (merged by MAC address), its last operation, its backups |
| Several servers | the **Backups** screen: one column per server; **Copy here** asks the receiving server to copy a backup (`fogx-copy`); **Move to trash** deletes a backup on one server (`fogx-trash` keeps it 30 days); **Activity** follows the operations of every server |

FogBackup only talks to the FOG server: HTTPS to the API (`https://<server>/fog/host`, `/fog/image`, `/fog/task`…)
and to the fogx state files (`/fogx-status/*.json`), with the FOG server's
own root certificate as the only trusted authority. It never writes to the
image storage and never touches a disk itself: the disk is read or written
by FOS, with Windows shut down.

### During the task: FOS and fogx

**FOS** (FOG's Linux, loaded over the network) is FOG's own tool: it mounts
the image storage over NFS and captures or deploys the partitions with
partclone. See FOG's documentation for FOS itself.

**fogx** is two shell files placed on the storage, in
`dev/postinitscripts/`: `fog.postinit`, which FOS runs at the start of every
task (a hook provided by FOG), loads `fogx.sh`, which replaces a few FOS
functions (eight of `funcs.sh`, the originals kept as `fogx_orig_*`):

| fogx decides | Instead of FOS, which would |
| --- | --- |
| **Which partitions**: EFI, MSR, Recovery, Windows (and System Reserved); data partitions only if a host argument names them | capture every partition ("Everything"), or one partition |
| **Which disk**: the one whose GPT identifier is `fogx_disk`, even if it moved to another slot; otherwise the disk of the backup, or the only blank disk | take the first internal disk it finds |
| **Same disk or new disk**: same disk, the partition table is kept and only the system partitions are written; blank disk, the table is rebuilt with the same GUIDs | rewrite the whole table |
| **Whether to write at all**: any mismatch between the disk and the backup stops the task before writing, with the list of differences | write |
| **Disk of another size**: Windows and data partitions share the space in proportion; a smaller disk takes a reduced copy built on the server | Resizable mode shrinks every NTFS partition of the source PC, data included |

Details, partition detection and the image's `d1.fogx` file:
[fos-extension/README.md](../fos-extension/README.md). If fogx fails to load,
FOS falls back to its own behaviour (a full "Everything" capture: slow, but
nothing is lost).

![What is backed up, and what a restore writes](img/partitions.svg)

### On the FOG server: FOG 1.6.1, unchanged

A Debian 13 virtual machine (Hyper-V on an always-on Windows PC, or a NAS
hypervisor) running FOG 1.6.1 as its installer sets it up: web interface,
REST API, database, TFTP, iPXE menu, FOS, storage node, task queue. **No
FOG file is modified.** fogx uses only what FOG offers for that purpose:
the API, the host kernel arguments, the `dev/postinitscripts` hook, the
storage node, and the signed Secure Boot boot chain that FOG ships.

For FOG itself (installation, menus, storage nodes, users), refer to:

- [FOG documentation](https://docs.fogproject.org/)
- [FOG Project on GitHub](https://github.com/FOGProject/fogproject)
- [FOG forums](https://forums.fogproject.org/)

### On the FOG server: what fogx adds

Installed by one command, `sudo ./fos-extension/server/install.sh
./site.conf`, which can be run again at any time (it only changes what
differs).

| Component | Runs | Purpose |
| --- | --- | --- |
| Proxy DHCP (dnsmasq, `/etc/dnsmasq.d/fog-proxy.conf`) | permanently | answers the network boot requests of the PCs **without** handing out addresses: the network's DHCP server (box, router, NAS) is left alone. Serves each PC the boot file of its profile |
| `fogx-pxe-sync` | every 10 s (systemd timer) | turns the `fogx_pxe=` host argument (standard, Secure Boot, old iPXE for picky firmware) into dnsmasq tags; publishes `/fogx-status/pxe.json` |
| `fogx-clear-wipe` | every minute (cron) | removes the one-shot host arguments (`fogx_wipe`, `fogx_data`, `fogx_restore_data`, `sbmokpw`) from any host without a running task, so that a forgotten wipe never applies to a later task |
| `fogx-shrink` | on demand (`sudo fogx-shrink <image>`) | builds a reduced copy `…-small` of an image, on the server, for a smaller disk; progress in `/fogx-status/<image>.json` |
| `fogx-events` | every 15 s (systemd timer) | writes the last task events (start, end, failure, durations) and copy outcomes to `/fogx-status/events.json`, for notifications and FogBackup's Activity |
| `fogx-copy` | every 15 s (systemd timer) | copies to this server a backup of another FOG server when FogBackup asks for it: read-only NFS from the source's storage, every file read back and compared (SHA-256), nothing overwritten; progress in `/fogx-status/copy-<id>.json` |
| `fogx-trash` | every 15 s (systemd timer) | moves the folder of a deleted image record to `<storage>/.fogx-trash/<key>`, deletes it for good after 30 days, runs FogBackup's Put back / Delete now requests; state in `/fogx-status/trash.json` |
| `fog.postinit` + `fogx.sh` | at every task, inside FOS | the extension described above, copied to the storage |
| `/fogbackup/` (web folder) | static files | `FogBackup.exe`, `version.json` (version, SHA-256), `Get-FogBackup.bat`; published by `fogbackup/tools/publish-vm.sh` |

How a PC reaches FOG over the network, and where the proxy DHCP fits in:

![Network boot sequence](img/network-boot.svg)

### Image storage

Either a disk of the FOG server (`STORAGE=local`), or a NAS share mounted
over NFS and declared as FOG's master storage node (`STORAGE=nfs`). One
folder per backup, named after the PC and the date:

| Image name | Content |
| --- | --- |
| `<pc>-os-<date>` | Windows and its boot partitions (normal case) |
| `<pc>-osdata-<date>` | the same plus one or more data partitions (rare, ticked by hand) |
| `<pc>-win-<date>` | C: only (system partitions unticked) |
| `<image>-small` | reduced copy made by `fogx-shrink` |

### Notifications (optional)

`notify/fog_notify.py` (any machine of the LAN, container provided) reads
`events.json` and relays new events to an HTTP endpoint: push service,
chat, home automation. See [notify/README.md](../notify/README.md).

## Host arguments: how FogBackup drives fogx

FogBackup and fogx never talk directly. FogBackup writes **host kernel
arguments** on the PC's FOG host; FOG passes them to FOS at the next task;
fogx reads them. They are visible and editable in the FOG web interface
(host page, field **Host Kernel Arguments**), which makes every decision
auditable.

| Argument | Set by FogBackup when | Lifetime | Effect in fogx |
| --- | --- | --- | --- |
| `fogx=os` | every backup | permanent | capture Windows and boot partitions only |
| `fogx_disk=<id>` | every backup and restore started on the PC | permanent | work on this disk, wherever it is plugged |
| `fogx_data=<GUID>` | a data partition is ticked for one backup | one task | also capture this partition (`-osdata-` image) |
| `fogx_restore_data=1` | "Also put back …" is ticked | one task | also restore the data partitions of an `-osdata-` image |
| `fogx_wipe=1` | "The disk was replaced or wiped" | one task | erase the disk and rebuild it from the backup |
| `fogx_pxe=secureboot` | Secure Boot is on | permanent | boot file of the signed chain (read by `fogx-pxe-sync`) |
| `sbmokpw=…` | "Trust FOG" | one task | password of the key enrolment screen |
| `fogx_force=1`, `fogx_parts=` | never (manual use) | permanent | accept other GUIDs (cloned disk); force the list of partitions |

One-shot arguments are set **after** the task is queued and removed by
`fogx-clear-wipe` as soon as the host has no running task.

## One backup, step by step

![What happens after each click](img/timeline.svg)

The numbers match the overall diagram.

1. **FogBackup prepares FOG.** It finds the PC in FOG by its MAC address
   (or registers it), creates the image `<pc>-os-<date>`, writes `fogx=os`
   and `fogx_disk=<id>`, and queues a capture task. Nothing has changed on
   the PC yet; **Cancel** removes the task and the still-empty image.
2. **Restart now.** FogBackup turns off fast startup and hibernation, sets a
   one-time network boot (`bcdedit`), and restarts Windows. If Windows
   restarts some other way, the PC simply comes back to Windows and the task
   waits.
3. **Network boot.** The firmware asks for a boot file; the proxy DHCP
   answers with the file of the PC's profile; iPXE sees the queued task and
   loads FOS.
4. **Capture.** FOS mounts the storage, runs `fog.postinit`, which loads
   fogx. fogx picks the disk, lists the partitions (CAPTURE / skip on
   screen), and FOS copies only those, read-only.
5. **Live progress.** FOS reports its progress to FOG; FogBackup reads it
   through the API (on this PC after the restart, or on any other PC, PCs
   screen).
6. **Done.** FOS marks the task complete and restarts the PC, which starts
   Windows from its disk as usual. FogBackup shows "Backup finished" on its
   Home screen; a notification is sent if configured.

A backup takes 3 to 5 minutes for a Windows of about 13 GB compressed.

## Restores

![Which restore: decision in three questions](img/restore-choice.svg)

| Case | Started from | What happens on the disk |
| --- | --- | --- |
| Same PC, same disk (Windows damaged, failed update) | FogBackup on the PC → **Restore** | the partition table is kept; EFI, MSR, Recovery and C: are written; D: is not touched |
| Disk replaced or wiped | any PC → **Restore another PC**, "disk replaced or wiped" | the disk is erased (`fogx_wipe=1`), the table rebuilt with the original GUIDs, Windows written, data partitions recreated empty |
| Larger disk | same | as above; C: and D: share the extra space in proportion |
| Smaller disk | same, with "smaller disk" | from the reduced copy `…-small` built by `fogx-shrink` on the server; the source PC is never touched |
| `-osdata-` backup | either | data partitions put back only if "Also put back …" is ticked |
| Disk does not match the backup | — | fogx stops **before writing anything** and lists the differences |

On the target PC, the network boot is either scheduled by FogBackup
(**Restart and do it now** on its Home screen) or chosen by hand in the
firmware boot menu (F12 → IPv4) when Windows no longer starts.

## Secure Boot

Secure Boot can stay on. FOG 1.6.1 ships a boot chain made of Microsoft's
signed shim, a signed iPXE and an FOS kernel signed with the FOG server's
own key. The PC accepts that key once it has been enrolled in its MOK list:
FogBackup's **Trust FOG** sets the `fogx_pxe=secureboot` profile and an
enrolment password, restarts the PC from the network, and the user confirms
the key on the blue MOK screen. FogBackup then records `sbenrollvia=mok` on
the host. The firmware's own Secure Boot keys are never modified.

![Secure Boot: the screens of the key enrolment](img/secure-boot.svg)

## Security model

![FogBackup's access key: role, user, token, paste per PC](img/access-key.svg)

- **Least privilege.** FogBackup uses an API-only service account whose role
  allows host, image and task operations and nothing else (no users, no
  settings, no storage nodes). Creating it: [INSTALL.md §9.1](INSTALL.md#91-fog-account-for-fogbackup).
- **Key per PC, encrypted.** The access key is entered once on each PC and
  stored encrypted by Windows (DPAPI) for that PC only. It is never in the
  repository, never in a file shipped with FogBackup.
- **Pinned server.** FogBackup trusts only the FOG server's root
  certificate, embedded at build time or imported in Settings. Its updates
  come from that server only, over the same pinned HTTPS, and their SHA-256
  is checked against `version.json` before the exe is replaced.
- **Nothing deleted at once.** A backup deleted in FogBackup goes to the
  trash of its server for 30 days (`fogx-trash`); copies between servers
  never overwrite anything and never modify the original. Neither needs
  more FOG rights than the role already has.
- **Nothing happens without a click.** Up to **Restart now** / **Restart and
  restore**, FogBackup has only prepared FOG; cancelling leaves the PC as it
  was.
- **The source disk is read only.** A backup never shrinks, moves or
  modifies a partition of the PC. Reduced copies are made on the server.
- **Refuse rather than guess.** Unknown disk, several candidate disks, a
  cloned disk, a backup that does not match: fogx stops without writing.
- **LAN only.** Network boot, the API and the storage are used on the local
  network; nothing needs to be exposed to the Internet.

## Repository map

| Path | Runs on | Content |
| --- | --- | --- |
| [fogbackup/](../fogbackup/README.md) | Windows PCs | FogBackup source, `publish-vm.sh`, `Get-FogBackup.bat` |
| [fos-extension/](../fos-extension/README.md) | FOS (during a task) | `fog.postinit`, `fogx.sh` |
| [fos-extension/server/](../fos-extension/server/) | FOG server | `install.sh`, proxy DHCP template, `fogx-*` scripts, systemd units |
| [notify/](../notify/README.md) | any LAN machine | optional notification relay |
| [tests/](../tests/) | development PC | offline tests of the disk choice |
| [docs/](.) | — | this page, [INSTALL.md](INSTALL.md), [GUIDE.md](GUIDE.md), [GUIDE.fr.md](GUIDE.fr.md), [screenshots](screenshots/) |
| `site.conf` (from `site.conf.example`) | development PC, FOG server | the values of one installation; never committed |
