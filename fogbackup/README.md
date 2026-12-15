# FogBackup

Windows application that backs up and restores **Windows and its boot**
(EFI, MSR, C:, Recovery) with FOG and the fogx extension. Data partitions
(D: and others) are neither read nor written, except on request: a data
partition ticked in Back up (image `-osdata-`, `fogx_data=`), put back only if
asked for at restore time (`fogx_restore_data=1`). User guide, with
screenshots of the main screens: [../docs/GUIDE.md](../docs/GUIDE.md); how it
fits in the whole: [../docs/ARCHITECTURE.md](../docs/ARCHITECTURE.md);
server side: [../fos-extension/README.md](../fos-extension/README.md).

## Technical choices

| Point | Choice |
| --- | --- |
| Language | C# + WPF, .NET 10, Windows 11 Fluent theme |
| Delivery | a single self-contained `FogBackup.exe` (`dotnet publish -c Release`) that **installs itself** in `C:\Program Files\FogBackup\` and **updates itself from the selected FOG server** (0.9.0, see [Installation and updates](#installation-and-updates-since-090)); **served by every FOG server** on the local network: `http://<FOG server>/fogbackup/FogBackup.exe` and `version.json` (version, SHA-256, size, date, commit, server name), uploaded by [tools/publish-vm.sh](tools/publish-vm.sh) (run after each delivered commit, once per server: same version everywhere) |
| Rights | administrator (manifest, in Release only) |
| Server | FOG 1.6 REST API, `https://<FOG server>/fog`; several servers in Settings (0.8.0); schema: [docs/fog-openapi-1.6.1.json](docs/fog-openapi-1.6.1.json) |
| HTTPS | chain checked against the root authority **of the server it talks to**, the only authority accepted: embedded at build time (only for the build's own server), taken from the server by **Get from server** after confirming its SHA-256 fingerprint, or a `.cer`, `.crt`, `.der` or `.pem` file chosen in Settings; a server without an authority is not contacted; no revocation check (FOG publishes none) |
| Access | Bearer token `fog_…` of the FOG user `fogbackup` (role `FogBackup`), one per server, typed in the **Settings** screen (masked field) and **encrypted by Windows** (DPAPI, machine scope): it can only be decrypted on this PC, is never shown again nor logged |
| Settings | Settings screen: **one profile per FOG server** (name, address, root authority, access key) and the selected server; saved in `%ProgramData%\FogBackup\settings.json`, a folder restricted to administrators and SYSTEM (in Debug: `%LOCALAPPDATA%\FogBackup-dev`) |
| Language of the code | English throughout: interface, identifiers, comments |
| Version | `x.y.z`, `<Version>` tag of `src/FogBackup.csproj`, shown in the title, at the bottom of the left bar ("FogBackup x.y.z") and in Settings → About: `z` for a fix, `y` for a new feature; to change before each exe delivered to a PC (the updater only installs a higher version) |

## Building for your FOG server

The values specific to an installation are not in the sources. They are
given to the build as MSBuild properties:

| Property | Effect | Without it |
| --- | --- | --- |
| `FogServer` | default server address, e.g. `https://192.0.2.10/fog` | empty: to type in Settings |
| `FogRootCa` | path of FOG's root authority (`.cer`), embedded in the exe so that it trusts this server without asking | no embedded authority: **Get from server** (or a file) in Settings |

```text
dotnet publish src/FogBackup.csproj -c Release -o build/publish -p:FogServer=https://192.0.2.10/fog -p:FogRootCa=C:/path/to/fog-root-ca.cer
```

FOG's root authority is downloaded from
`https://<FOG server>/fog/management/other/ca.cert.der`.

**Normal route: [tools/publish-vm.sh](tools/publish-vm.sh)**, from Git Bash
on the development PC:

```text
fogbackup/tools/publish-vm.sh [path of a site.conf]
```

Without an argument it reads `site.conf` at the repository root (copy of
`site.conf.example`). `FOG_SERVER_IP` gives `FogServer`, `FOG_ROOT_CA`
(relative to the repository root, or absolute) gives `FogRootCa`,
`FOG_SERVER_NAME` (optional, no quote nor backslash) the name announced to
the PCs, and `FOG_SSH`, `FOG_SSH_KEY`, `FOG_SSH_HOSTKEY_ALIAS` the SSH access
to the FOG server (account with `sudo`; the server's host key must already be
accepted, the script runs SSH in batch mode). The script then:

1. builds in `build/publish-stage` (a running `publish/FogBackup.exe` is
   locked by Windows);
2. uploads the exe to `/var/www/html/fogbackup/` on the FOG server under a
   temporary name, checks its SHA-256 there, then renames it: a download in
   progress never sees a half-written exe;
3. writes `version.json` (version, SHA-256, size, date, git commit of the
   repository, `+modified` if `fogbackup/src` has uncommitted changes,
   `unknown` outside a git repository, and `server`: the value of
   `FOG_SERVER_NAME`);
4. uploads [tools/Get-FogBackup.bat](tools/Get-FogBackup.bat), with the
   `@FOG_SERVER_IP@` marker replaced by the server's address;
5. copies the exe to `publish/` if that file is not in use.

**Several FOG servers**: one `site*.conf` per server (for example
`site.conf` and `site-travel.conf`), and the script run once per server with
the same version:

```text
fogbackup/tools/publish-vm.sh
fogbackup/tools/publish-vm.sh site-travel.conf
```

Each server's exe embeds that server's address and authority; the version
and the code are the same everywhere, so a PC updates from whichever server
it has selected.

`site.conf`, `site*.conf`, `*.cer`, `build/`, `bin/`, `obj/` and `publish/`
are never committed.

## Getting FogBackup on a PC

`Get-FogBackup.bat`, taken from `http://<FOG server>/fogbackup/Get-FogBackup.bat`:
double-click, it downloads `FogBackup.exe`, checks its SHA-256 against
`version.json` and puts it on the Desktop. Browsers block `.exe` downloads;
the .bat does not go through them. It writes the exe's `Zone.Identifier`
stream itself (`ZoneId=1`, local intranet, and `HostUrl=` with the server's
address), the way a browser records a download: Windows does not block the
exe, and FogBackup knows which server it comes from
([Several FOG servers](#several-fog-servers-since-080)). No administrator
rights needed for the download; FogBackup itself asks for them when started.

The .bat and the exe come over plain HTTP on the local network: the hash
check catches a damaged download, not a forged one. The first start trusts
the server the exe comes from; every update after that goes over HTTPS
checked against that server's authority.

## Installation and updates (since 0.9.0)

- **Installation**: started outside `C:\Program Files\FogBackup\` (a
  downloaded copy), FogBackup copies itself there, creates a shortcut in the
  Start menu (all users) and on the **current user's Desktop**, registers in
  Windows Settings → Apps (uninstall: `FogBackup.exe --uninstall`, which
  keeps the settings and keys), then restarts from Program Files; the
  downloaded copy is deleted if it is identical. The shortcuts are created
  again at every update.
- **Mandatory update, without a question**: at start and at every change of
  server, FogBackup reads `https://<server>/fogbackup/version.json` (HTTPS
  checked against that server's authority, so only the real server can
  provide the exe, which runs as administrator); a newer version is
  downloaded, its SHA-256 checked, then the exe is replaced (the running one
  renamed `.old`, deleted at the next start) and restarted. Never back to an
  older version; server unreachable: nothing changes. A failed download
  leaves the current version in place ("Update failed, this version stays").
- **Announced update** (0.11.8; a silent restart left users in doubt): at
  start, before deleting the `.old` exe, FogBackup reads its version
  (`Installer.PreviousVersion`); older than its own → green banner on the
  home screen until OK is clicked. Nothing is written to disk to know it,
  and it works from an update made by 0.11.7, which passes no argument when
  it restarts.
- No installation nor update in Debug, in demo mode, with any command-line
  argument (see [Command-line options](#command-line-options-tool-modes)),
  nor for the exe of the repository's `publish/` folder.
- **About** (Settings, top right): description, author, links to the source
  code and to the user guide (English, French).

## Several FOG servers (since 0.8.0)

The exe is not tied to one server. **Settings** holds one profile per
server: **Add server**, then a **Name** (shown in the left bar), the **FOG
server address**, the **Server certificate authority** and the **Access
key** of that server (each server issues its own keys). **Remove** takes a
profile out of this PC's settings; nothing changes on the server.

- **Get from server** downloads `https://<server>/fog/management/other/ca.cert.der`
  without sending any key, checks that the server's certificate comes from
  it, then shows its **SHA-256 fingerprint** ("Trust this FOG server?"): trust
  it only after comparing it with the output of `fogx-fingerprint` on that
  server, like a first SSH connection. An authority that differs from the one
  saved is shown as a replacement, with a warning. **Choose file…**
  (`.cer`, `.crt`, `.der`, `.pem`) is the fallback; **Use built-in** (only
  for the build's own server) goes back to the embedded authority.
- **Origin server** ([src/Services/Origin.cs](src/Services/Origin.cs),
  0.8.3): at first start, FogBackup reads the `HostUrl=` line of its
  `Zone.Identifier` stream (browser or `Get-FogBackup.bat`); when it points
  to `/fogbackup/` on a server, that server is added and selected, with its
  authority taken without asking (the exe already comes from it) and the
  name given by the `server` field of its `version.json` (otherwise its
  address). A "FOG server added" message then opens Settings for the access
  key. Once per server: a profile removed afterwards does not come back. On
  a new PC it replaces the default profile.
- **Selected server**: picker at the bottom of the left bar, shown from two
  servers, with a dot per server: green connected, grey checking, orange no
  access key on this PC, red key refused or unreachable (state in the
  tooltip). Backups, restores, Trust FOG and the lists of Home and Restore
  use it; the texts name it ("on Office"). Backups, PCs, Activity and Trash
  show every server. Changing server keeps the screen shown (read again for
  that server) and checks for an update on that server.
- **Safeguard** before any operation (backup, restore, Restore another PC,
  Trust FOG): FogBackup reads the network start status of the other servers
  (`fogx-status/pxe.json`, no key needed). If the PC has a task or a Secure
  Boot step waiting there, both servers would answer its next network start:
  the "Task on another FOG server" dialog offers to cancel it there (needs
  that server's key on this PC); otherwise nothing is prepared.
- **Network start on this server**: **Test connection** also shows the
  server's PXE filter (only PCs with a task waiting, or all), the PCs served
  now, tasks waiting more than a day and no longer served, and the other
  network start servers seen on the network by the server's hourly probe.
- **New PC…** (Restore another PC): for a PC the selected server does not
  know, blank disk included. With the PXE filter, the server does not answer
  it; it records the request in `fogx-status/unknown.json`, which FogBackup
  lists (requests of the last 15 minutes). Choose it, give it a name,
  **Register**, then choose a backup. Known to another server of the
  settings (same MAC address, key present): its name and its network start
  profile (`fogx_pxe=`) are reused (0.8.4).
- **Secure Boot**: each FOG server signs with its own key, so Trust FOG is
  done once per PC **and per server**.

An old plain-text `fogbackup.token` file next to the exe is offered for
import (into the server shown), then deleted.

## All servers, Activity and trash (since 0.11.0)

- **Shared catalog** ([src/Services/Catalog.cs](src/Services/Catalog.cs)):
  backups, PCs, tasks, copies and trash of **every server of the settings**,
  read in parallel (12 s at most per server; a server unreachable or without
  a key on this PC blocks nothing). Read again every 4 s while a screen that
  shows it is open, every 60 s otherwise (Activity badge). A backup = an
  **image name**: a copy keeps the name of the original.
- **Backups**: one row per backup (PC, date · note, or the type when there
  is no note; size), **one column per server** (Stored, Backing up…,
  **+ Copy here**, Copying or Checking with a percentage and a bar, Copy
  failed, In trash);
  filter All / By PC / This PC (This PC by default). "target" marks the
  selected server, where new backups go. **Trash (N)** at the top.
- **PCs**: the PCs of every server, merged by **primary MAC address** (FOG
  `primac`, 0.11.2): the same PC can carry a different host name on each
  server, its card then says "Also named …"; "Known to …" lists the servers
  that have it. A backup belongs to a PC when its name starts with one of
  that PC's names on any server or, for the PC running FogBackup, with its
  Windows name (0.11.5); otherwise to the PC whose task used it; a `-small`
  copy follows its original. Task in progress and last operation with the
  server running it; on each backup, a three-letter tag per server
  ([src/Views/Ui.cs](src/Views/Ui.cs), `ServerPill`).
- **Details window**
  ([src/Views/BackupDetailsWindow.cs](src/Views/BackupDetailsWindow.cs)): a
  separate WPF window (owned by the main window, one at a time), placed
  against the right edge of FogBackup, then where it was last moved during
  the session; follows the selection and **closes when the screen
  changes**. One card per server: Restore this PC… or Restore… (selects
  that server first), **+ Copy here**, Cancel copy, Retry / Discard of a
  failed copy, **Move to trash…**, Put back.
- **Activity** replaces the "Copy backups" screen of 0.10.0, in three
  sections: **In progress** (backups, restores, Secure Boot steps, copies,
  moves to and from the trash, on every server: step, bar, Cancel), **Needs
  attention** (failed copies: Retry, Discard), **Recent** (outcomes from
  fogx-events and the trash). Menu badge: number of operations in progress.
- **Changing server keeps the screen shown** (read again for the new
  server).
- **Dark theme** (0.11.1): status colours use Windows' light tints when apps
  are in dark mode (read at start).

### Trash (fogx-trash)

A backup is deleted **one at a time, on one server**, from the details
window. FogBackup never deletes anything on its own.

- **Move to trash…** deletes the FOG **record** (`image.delete` right,
  already given: **no extra right**). `fogx-trash` on the server sees the
  record disappear and moves its folder to `<storage>/.fogx-trash/<key>`;
  30 days later it deletes it.
- **Refused** if the image is protected in FOG, if a backup is writing it,
  or if a restore or a copy is reading it (checked again just before).
- **Second confirmation** for the most recent backup of its PC on that
  server; the first one says whether another server keeps a copy.
- **Trash** screen (**Trash (N)** button at the top of Backups and Activity;
  filter by server when several have a trash): PC, date, server, size, days
  left, Put back (same name, note and group; new image id) and Delete now…
  (confirmation, cannot be undone). Both go through a **request record**
  created by FogBackup, named `fogx-req-<…>`, with the description
  `[fogx-untrash] <key>` or `[fogx-purge] <key>`: fogx-trash runs it,
  publishes the outcome in `fogx-status/trash.json` and deletes the request
  record. These records never show anywhere.
- An image deleted in FOG's web interface **without** "delete files" also
  goes to the trash (on purpose).

### Copying a backup to another server (since 0.10.0)

Since 0.11.0: **+ Copy here** in Backups or in the details window; followed
in **Activity**. The source is the selected server if it has the backup,
otherwise the first one that has it. A backup in the trash of the receiving
server is not copied again: put it back instead.

- FogBackup creates on the receiving server the **image record** (same name,
  folder, date, partition sizes, type, format and compression as the
  original), with a request line `[fogx-copy] src=<ip>:<export> from=<name>`
  at the top of its description; `<ip>:<export>` is the master storage node
  of the source (column `masternode` of the list of storage groups).
- The receiving server's **`fogx-copy`** (15 s timer, see
  [../fos-extension/README.md](../fos-extension/README.md#copies-between-fog-servers-fogx-copy))
  copies the files from the source's storage (read-only NFS), reads every
  copy back and compares its SHA-256 with the original's, then replaces the
  line with `Copied from <source> on <date>.`. One copy at a time.
- **Nothing is overwritten**: a name already on the receiving server blocks
  (FogBackup), so does a folder already there (fogx-copy). The original is
  never modified.
- A copy not yet finished and verified **is not a backup**: it shows
  neither in the backup lists nor in the restores, and the cleanup of empty
  images never sees it.
- **No extra FOG right** for the `FogBackup` role: Retry and Cancel/Discard
  **delete the record** (`image.delete`) instead of editing it; Retry
  creates it again at once and fogx-copy resumes with the files already
  verified. A deleted record stops the copy in progress (20 s at most) and
  the folder it created is removed; for a failed copy, after a minute.
- A receiving server without fogx-copy (no `fogx-status/copy-service.json`):
  Copy here is disabled and says why.
- **Speed**: about 60 MB/s between two servers of a gigabit LAN,
  verification included. Slower than a backup: everything goes through the
  receiving FOG server (receive, write, read back, two SHA-256 per byte),
  whereas in a backup the PC writes straight to the storage and compresses
  with its own processor.

## Copying a backup to a drive of the PC (since 0.12.0)

Goal: restore a PC **without a server** (travelling, server down). The
backup is copied to a USB SSD, or to another internal disk of the PC to
restore; it is then restored by starting from the Medicat stick, entry
**FogBackup Rescue** ([../rescue/](../rescue/), ISO served by each server
next to FogBackup.exe).

- **Copy to drive…** in the card of each server that holds the backup
  (details window); the window lists the drives of the PC, those that do
  not fit greyed out with the reason: disk of Windows (or of its EFI
  partition), Ventoy/Medicat stick (the rescue system cannot read the stick
  it starts from), BitLocker, FAT32 (files over 4 GB), ReFS and other file
  systems Linux cannot read, Storage Spaces, dynamic disk, not enough room,
  backup already there. A USB drive is offered first.
- **Backup already there** (0.12.1): searched the way FogBackup Rescue
  searches, **whatever the folder names**: a `d1.fogx` at the root or up to
  3 folder levels down, identical byte for byte to the server's (it dates
  the capture), with every file of the backup at the right size. The window
  shows the folder found. Read only; system folders, links and `.partial`
  skipped, 20,000 folders at most per drive. Copies can be moved or renamed
  freely.
- **"Local" column of Backups** (0.12.2): a green dot when a copy of the
  backup is on a drive of the PC (same search, on every fixed and removable
  drive, and `d1p<N>.img` of every included partition present, as Rescue
  requires); a number next to it when there are several, folders in the
  tooltip; **a click opens the folder in Explorer**. Searched when the
  screen opens, on Refresh and at the end of a copy, never in the
  background; the server's `d1.fogx` is asked only for a local copy that
  looks like the backup (folder or manifest name, capture within 12 hours),
  then kept in memory.
- **PC recognised without a cable** (0.12.3): a laptop on Wi-Fi, cable
  unplugged, is still identified by the MAC address of its Ethernet card
  (even without a link; the one FOG knows if there are several): its FOG
  host, the Home screen and its "This PC" backups stay right. Backing up and
  restoring still need the cable. Sorting of the cards reviewed: .NET also
  lists Windows' internal layers, of type Ethernet and often "Up" ("WAN
  Miniport (IP)", no MAC; filters "<card>-QoS Packet Scheduler-0000") and
  Bluetooth (personal area network): all left out. Without it, a PC on Wi-Fi
  looked wired and Home said "not on the FOG server's network" instead of
  "Only Wi-Fi is connected".
- **PC identity from its built-in adapters** (0.12.4): FOG is asked in the
  order built-in Ethernet, built-in Wi-Fi (permanent address, never used to
  start), then USB adapters. A USB adapter moves from one PC to another, and
  two cheap adapters can carry the same address (seen with ASIX AX88179
  adapters): it only identifies the PC when no built-in adapter is known.
  Before each task, the built-in adapters (Wi-Fi included) and the network
  start adapter are added to the FOG host; a network start adapter already
  registered to another host blocks the task (it would go to the other PC).
  Wired adapters sorted built-in before USB, Wi-Fi left out. The Surface's
  "PXE Network" firmware entry is accepted (no "IPv4" in its name); when the
  firmware has one entry per adapter with the address in its name, the
  network start adapter's entry is taken.
- **FogBackup NetBoot key** (0.12.5): a USB network start adapter with no
  network start entry of its own in the firmware (Surface Pro 7 + ASIX
  AX88179) is not started by the firmware. Home says so (cable line in
  orange, with the ISO's address), "What happens" and the restart screen
  say to start from the key (`FogBackup_NetBoot.iso` under Ventoy, Secure
  Boot off). ISO built by `rescue/netboot/build-netboot.sh`, published by
  `rescue/publish-iso.sh` (`netboot.json`).
- The "**-small**" copy (smaller disk) on the same server comes along, box
  ticked by default. If a newer backup of the PC exists, the window says
  so.
- Files served by **fogx-export** on the server (HTTPS, access key of the
  profile; see [../fos-extension/README.md](../fos-extension/README.md)).
  A server without fogx-export: the button is disabled and the screen says
  why.
- On the drive: `FogBackups\<name>.partial\` during the copy, renamed
  `FogBackups\<name>\` once everything is checked; `d1.fogx` is written
  last (Rescue ignores a folder without it). `fogbackup-copy.json`: server,
  date, size and SHA-256 of each file.
- **Verification**: each file is hashed while it is received, then **read
  back from the drive without the Windows cache** (`FILE_FLAG_NO_BUFFERING`)
  and compared. **Nothing is overwritten** (final folder already there:
  refused).
- **Resume**: on a network cut the copy resumes at the exact byte
  (`Range`), 5 tries; a stream silent for 60 s counts as a cut. Copy
  cancelled or failed: the files already checked stay in `.partial` and are
  reused next time.
- Followed in **Activity** (step, %, time left, Cancel) and in the details
  window; outcome in "Recent" (in memory, nothing written on the PC). One
  copy at a time; no sleep during the copy; closing FogBackup asks for
  confirmation; no automatic update during a copy.

## FOG server side

Each server used by FogBackup needs FOG 1.6 with the API enabled, a user
with the `FogBackup` role (below) and its own access key, and the fogx
extension installed on its storage (`dev/postinitscripts/fog.postinit` and
`fogx.sh`, see [../fos-extension/README.md](../fos-extension/README.md));
`fogx-shrink` only for smaller disks, `fogx-copy` and `fogx-trash` for
copies and the trash. Use the same fogx version on every server.

FOG role `FogBackup` (permissions): `host.view`, `host.create`,
`host.edit`, `host.task`, `image.view`, `image.create`, `image.delete`,
`storagegroup.view`, `task.view`; task types Capture and Deploy (tasks are
started and cancelled through `host.task`; `image.task` and `task.task`
are not needed). The MAC address lookup (`macaddressassociation`) falls
under `host.view`. `image.delete` removes the still-empty image of a
cancelled backup, moves a backup to the trash (fogx-trash keeps its files
30 days) and cancels or retries a copy; `image.create` also makes the
records of copies and of trash requests; `storagegroup.view` gives the
source's storage for a copy. No right beyond these. Step by step, token
included:
[../docs/INSTALL.md §9.1](../docs/INSTALL.md#91-fog-account-for-fogbackup).

## Screens

Screenshots of the main screens: [../docs/screenshots/](../docs/screenshots/),
shown in context in the [user guide](../docs/GUIDE.md).

| Screen | Purpose |
| --- | --- |
| Home | readiness of the PC (UEFI, BitLocker, fast startup, hibernation, network cable on the FOG network, UEFI IPv4 network boot, Windows first in the boot order, screen, Secure Boot, FOG server, access key), last backup on the selected server ("See backups"), outcome of the last operation for 24 h ("Restart and do it now", "Cancel it"), the Windows disk with one box per partition (used and free space, backed up or never touched) |
| Back up | backup of this PC to the selected server, with "Include system partitions", optional data partitions (unticked by default) and a note; "Restart and back up", then "Restart now" once FOG is ready |
| Restore | restore of this PC from one of its six most recent backups on the selected server (reduced copies excluded, list read again when the screen opens), with before / after comparison and confirmation; "Restart and restore" |
| Restore another PC | restore prepared from any working PC: same disk, replaced or wiped disk, smaller disk (reduced copy made on the server by `fogx-shrink`), live progress; **New PC…** registers a PC the server does not know yet |
| Backups | the backups of every server, one column per server (Stored, Backing up…, + Copy here, Copying, Copy failed, In trash), **Local** column (green dot: a copy on a drive of this PC, a click opens its folder), filter All / By PC / This PC, **Trash (N)**; a click opens the details window |
| Backup details | separate window: one card per server with Restore this PC… / Restore…, + Copy here, Cancel copy, Retry, Discard, Move to trash…, Put back, Copy to drive… |
| Copy to drive | choice of the drive of the PC to copy a backup to (drives that do not fit greyed out with the reason), with its "-small" copy; restored later without a server by FogBackup Rescue |
| PCs | every PC known to every FOG server (merged by MAC address): operation in progress with live progress, outcome of the last one, Secure Boot trust, network boot profile, "Known to …", "Also named …", five most recent backups with a tag per server, "Restore this PC…" or "Restore this PC from another…" |
| Activity | In progress (Cancel), Needs attention (failed copies: Retry, Discard), Recent, on every server and for copies to a drive of this PC; menu badge with the count; **Trash (N)** |
| Trash | the trash of each server, filter by server: days left, Put back, Delete now… |
| Settings | FOG servers (Add server, Remove), name, address, certificate authority (Get from server, Choose file…, Use built-in) with its fingerprint, access key, Test connection with "Network start on this server"; About |
| About | description, author, links to the source code and to the guide |
| Update | download of a newer version published on the selected server, then restart (or "Update failed, this version stays") |
| Trust FOG | one-time enrolment, per server, of FOG's Secure Boot key on a PC with Secure Boot on: signed network start (`fogx_pxe=secureboot`), FOG menu entry "Enroll Secure Boot Key (MOK attended setup)", confirmation in FogBackup afterwards |

## What a backup does

1. Reads the PC (read only): Windows disk, partition roles, BitLocker, fast
   startup, network cable, UEFI IPv4 network boot entry, boot order.
2. Checks that this PC has nothing waiting on another FOG server of the
   settings (see [Several FOG servers](#several-fog-servers-since-080)).
3. In FOG (selected server): finds the host by the MAC address of the
   Ethernet adapter (or creates it), creates the dated image
   `<host>-os-YYYY-MM-DD-HHMM`, sets the host to that image with `fogx=os`
   and the Windows disk identifier (`fogx_disk`), queues a capture task.
   With "Include system partitions" unticked: image `<host>-win-…` of type
   "Partition N only", without fogx (can only be restored to the same disk).
4. No countdown: the screen waits for an explicit "Restart now" click.
   Only then, in Windows: fast startup turned off if it is on, hibernation
   turned off for good (`powercfg /hibernate off`: Windows deletes
   `hiberfil.sys`, so it is not in the image; FOS never writes to the disk),
   one-time network boot scheduled (`bcdedit /set {fwbootmgr} bootsequence`), restart.
5. "Cancel", leaving the screen or closing FogBackup removes the FOG task and
   the image created in step 3 if it is still empty: a FogBackup name, no
   bytes on the server, no capture finished or running. FOG's API only
   deletes the image record, never files. A Windows restart without the
   click comes back to Windows.

A restore of the same PC follows the same path with a deploy task; the
button is a red "Restart and restore", under a red banner that names the
backup date and what is lost. fogx refuses to write if the disk no longer
matches.

## Starting from another disk and "Repair startup" (since 0.11.7)

Windows installed on a PC with several disks plugged in sometimes puts its
EFI partition on a data disk; once that disk is replaced, the PC no longer
starts, although Windows is intact.

- **Detection**: the `IsSystem` partition (MSFT_Partition) is on another disk
  than C: → check "Windows starts from its own disk" in **yellow** (never
  blocking), banner on the home screen (`PcInfo.StartsFromOtherDisk`).
- **Back up**: "Include system partitions" is **unchecked and disabled**;
  only C: can be backed up (`-win-` image), data partitions disabled too.
- **Repair startup…** ([src/Services/StartupRepair.cs](src/Services/StartupRepair.cs),
  screen `RepairStartupView`): room (unused EFI partition of the Windows
  disk, otherwise free space ≥ 200 MB, otherwise C: shrunk by 300 MB),
  `diskpart` (creation, FAT32, temporary letter), `bcdboot`, then **the
  `bootmgfw.efi` of the current EFI partition copied over if it is signed
  differently**, `bcdedit /set {bootmgr} device` and
  `{fwbootmgr} displayorder … /addfirst`. Each step is checked on the real
  state (WMI, files, hashes), never on `diskpart`'s messages (localized).
  UEFI + GPT + BitLocker off. **Deliberate exception** to the rule
  "FogBackup never changes the disk": only on a click, after confirmation,
  with progress shown; the other disk's files stay in place (if anything
  fails, the PC starts as before).
- **Offline disk** (`IsOffline`, reason 4 = Collision: a clone with the same
  GUID): yellow line "Disk N is offline", shown only in that case.

Traps found while testing: `bcdboot` copies a `bootmgfw.efi` signed
"Windows Production PCA 2026" that a firmware `db` holding only PCA 2011
refuses **silently**; `bcdboot /s` did not point the firmware entry at the
new partition; `IsSystem` follows the BCD's `device` and can be wrong: the
reliable indicator is
`HKLM\SYSTEM\CurrentControlSet\Control\FirmwareBootDevice`. Final test:
repair with free space, green check, then a start **with the second SSD
unplugged**, Secure Boot on.

## Icon

Drawn as vectors in [tools/IconGen/Program.cs](tools/IconGen/Program.cs)
(rounded blue square, white disk, upward arrow; simplified drawing at 24 px
and below). To regenerate it:

```text
dotnet run --project tools/IconGen -- src/Assets
```

Produces `src/Assets/FogBackup.ico` (16 to 256 px), `FogBackup-256.png` and
`preview.png` (light and dark preview). The menu icons come from the Segoe
Fluent Icons font of Windows 11.

## Command-line options (tool modes)

```text
FogBackup.exe --inspect file.json          state of the PC as JSON
FogBackup.exe --check-server file.txt      connection test to the selected FOG server
FogBackup.exe --fetch-ca <address> file.txt   authority published by a server and its SHA-256 fingerprint (what Get from server shows), nothing saved
FogBackup.exe --snapshot home|backup|backups|restore|restoreother|pcs|activity|trash|settings file.png
FogBackup.exe --demo --snapshot <screen> file.png   same, on the demo
FogBackup.exe --demo                       demo mode (below)
FogBackup.exe --screenshots <folder>       the screenshots of the guide, in demo mode
FogBackup.exe --uninstall                  uninstallation (Windows Settings → Apps)
FogBackup.exe --portable                   runs from where it is: no installation, no update
```

`<address>` is a server address such as `https://192.0.2.10/fog`.
**Any** argument turns installation and updates off; `--portable` is just
the conventional one for running a copy as it is. `--installed-from <path>`
is internal: the installed copy receives it at its first start, to delete
the downloaded one.

`--snapshot` and `--screenshots` render **beyond the right edge of all the
screens together** (Windows' virtual screen) and never show a window on any
monitor; then they exit.

## Demo mode and screenshots

`--demo` starts FogBackup on a made-up PC ("OFFICE-PC", one 1 TB NVMe disk
with Windows and a "Data (D:)" partition) talking to two made-up FOG servers
([src/Services/Demo.cs](src/Services/Demo.cs)), "Office" (`192.0.2.10`,
selected) and "Travel" (`192.0.2.20`): FOG's REST API is answered in memory
by an `HttpMessageHandler`. Each server has its own content, so that the
several-server screens show something: a few PCs, backups and a capture in
progress on Office; Travel lacks the newest backup, receives a copy in
progress, has a failed copy and an item in its trash, and knows one PC under
another name. Addresses are documentation values (RFC 5737
IP, RFC 7042 MAC). **Nothing is changed on the PC**: no restart, no
`bcdedit`, no `powercfg`, no settings saved. Useful to try the interface or
to show it without a FOG server.

`--screenshots <folder>` runs the demo off-screen and saves the PNG files of
[../docs/screenshots/](../docs/screenshots/) (scenes and clicks in
[src/DemoScreenshots.cs](src/DemoScreenshots.cs)), then exits. The images
follow the Windows theme (light or dark) of the PC that generates them. Run
it after a change to a screen, from a **Debug** build (the Release build
asks for administrator rights):

```text
dotnet build src/FogBackup.csproj -c Debug -o build/debug
build/debug/FogBackup.exe --screenshots ../docs/screenshots
```
