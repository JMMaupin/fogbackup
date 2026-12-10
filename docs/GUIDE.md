# User guide: back up and restore Windows with FogBackup

*Version française : [GUIDE.fr.md](GUIDE.fr.md).*

For FogBackup 0.11.2, fogx and FOG 1.6.1. Project overview:
[README.md](../README.md); how the pieces fit together:
[ARCHITECTURE.md](ARCHITECTURE.md); server installation: [INSTALL.md](INSTALL.md);
technical details of the extension: [fos-extension/README.md](../fos-extension/README.md).

In this guide, `192.0.2.10` stands for the address of your FOG server:
replace it with yours. The screenshots come from FogBackup's demo mode
(`FogBackup.exe --demo`): a fictitious PC "OFFICE-PC" and fictitious
backups, so that every screen can be shown without a real network.

## How it works

**FogBackup** is a portable Windows application. It prepares the FOG server,
restarts the PC from the network and follows the operation to the end.
**FOS**, the small Linux that FOG loads over the network, reads or writes the
disk while Windows is shut down, with the **fogx** extension.

What is backed up: **Windows (C:) and its boot partitions** (EFI, MSR,
Recovery). What is not, unless asked: the **data partitions** (D: and
others), neither read during a backup nor overwritten by a restore on the
same disk. User files are backed up separately (file backup software, manual
copy…). Rare exception: a data partition of the Windows disk can be added to
**one** backup (see "Back up this PC").

A backup is a **dated image** on the FOG server's storage: the history is
kept and you choose the date to restore.

![FogBackup and fogx: overall architecture](architecture.svg)

The whole picture, piece by piece: [ARCHITECTURE.md](ARCHITECTURE.md).

| Backup name | Content | Can be restored to |
| --- | --- | --- |
| `<pc>-os-<date>` | Windows and boot partitions (default) | the same disk, a new disk, a larger or smaller one |
| `<pc>-osdata-<date>` | the same, plus one or more ticked data partitions (rare) | the same; the data is put back only on request |
| `<pc>-win-<date>` | C: only ("Include system partitions" unticked) | the same disk only |
| `…-small` | reduced copy of an `-os-` backup, made on the server | a smaller disk |

![What is backed up, and what a restore writes](img/partitions.svg)

Times measured on a test desktop PC: backup 3 to 5 min, restore 3 to 4 min
(C: of 13 GB compressed), reduced copy 20 to 25 min on the server. With a
data partition holding 11 GB (`-osdata-`): backup 5 min, restore 2 min 30
without the data, 4 min with it.

## First of all: prepare a PC (once)

### Hardware

- **Ethernet cable** plugged in: network boot does not work over Wi-Fi (a
  laptop without a port: PXE-capable USB adapter).
- The PC must be on the **same local network** as the FOG server.

### BIOS / UEFI

- **UEFI** mode (not "Legacy", not "CSM").
- **UEFI IPv4 network boot enabled**. On an HP ProDesk: Advanced → Option ROM
  Launch Policy → **All UEFI**. On a Dell: Integrated NIC = Enabled w/PXE. On
  an MSI motherboard (Z890…): Settings → Advanced → Network Stack
  Configuration → Network Stack and IPv4 PXE Support = Enabled. On an ASUS:
  Advanced → Network Stack Configuration, same; the "UEFI: PXE IP4..."
  entries only appear after **F10 (Save & Exit), then back into the BIOS**.
  On a recent HP (ProBook G8...), the 4-digit code asked at restart after a
  Secure Boot change is typed on a QWERTY layout: on an AZERTY keyboard,
  **without Shift**.
- **Windows Boot Manager first** in the boot order: FogBackup itself
  schedules the network boot, once, when it needs it.
- **Secure Boot**: on or off, both work (on: see "Secure Boot" below, one
  more step the first time).
- **Never** tick "Reset Secure Boot keys to factory defaults" (MSI: "Restore
  Factory Keys", "Reset to Setup Mode", "Delete keys"): Windows has installed
  the Microsoft 2023 certificates, which the factory keys do not necessarily
  have, and the PC might no longer start Windows with Secure Boot on.
  Disabling Secure Boot does not touch the keys. Windows activation does not
  depend on them.

### PCs with several disks

With FogBackup **0.5.3 or later**, nothing special to do, on one condition:
**start the backup from FogBackup on the PC itself**. FogBackup then records
the identifier of the Windows disk in FOG (`fogx_disk`). fogx works on that
disk and no other, even if the SSDs have moved to other slots on the
motherboard between the backup and the restore.

- At the start of the task, the PC screen shows the chosen disk:
  `fogx: /dev/nvme1n1 (fogx_disk, CT2000T700SSD3)`.
- Windows disk replaced by a **new** one: fogx takes the only blank disk.
- Windows disk replaced by an **already used** disk: fogx refuses (no disk
  fits). Wipe it first (a rescue tool on a USB stick, or `diskpart` →
  `clean` on another PC), then start again.
- When in doubt, fogx **stops without writing anything** and lists the disks.

### Windows

- **BitLocker off** on C: (device encryption too): fogx cannot read an
  encrypted disk.
- Fast startup is turned off by FogBackup itself before a backup.

## Start FogBackup

1. Get the latest version from the FOG server (local network only) with
   **`Get-FogBackup.bat`**: double-click it, it downloads `FogBackup.exe`,
   checks its hash (`version.json`) and puts it on the Desktop. Browsers
   block `.exe` files; the .bat is not blocked (a file
   downloaded by PowerShell does not carry the "comes from the Internet"
   mark). Get the .bat itself from the server, at
   `http://192.0.2.10/fogbackup/Get-FogBackup.bat` (the server address is
   already filled in); keep it on the Desktop or a USB stick (if the Desktop is on a data partition, it
   survives restores). Without the .bat, in PowerShell:

   ```powershell
   Invoke-WebRequest http://192.0.2.10/fogbackup/FogBackup.exe -OutFile $HOME\Desktop\FogBackup.exe
   ```

2. Double-click, accept the administrator prompt. The first time, FogBackup
   **installs itself** in `C:\Program Files\FogBackup\` (shortcuts in the
   Start menu and on the Desktop, entry in Windows Settings → Apps, where it
   can be uninstalled; its settings and keys are kept), restarts from there
   and deletes the downloaded copy. It then **updates itself**: at every
   start, and when another FOG server is selected, a newer version published
   on that server is downloaded, checked and installed, and FogBackup
   restarts. It never goes back to an older version.
3. The first time on this PC: **Settings** → paste the **access key** (it
   starts with `fog_`) → **Save**. It is encrypted by Windows for this PC
   only: on another PC, it must be entered again. If FogBackup was published
   for your server (see [INSTALL.md](INSTALL.md)), the server address
   (`https://192.0.2.10/fog`) and its certificate authority are already set;
   otherwise, enter them on the same screen. For **another FOG server**
   than the one FogBackup was published for: its address, its certificate
   authority (**Choose file…**, see
   [INSTALL.md §9.2](INSTALL.md#92-fogs-root-certificate)) and its own key;
   **Use built-in** goes back to the authority built into FogBackup.
   **Test connection** checks everything. Where the key comes from (created once by whoever installed
   the FOG server): [INSTALL.md §9.1](INSTALL.md#91-fog-account-for-fogbackup).

![Settings screen: server, certificate authority, access key](screenshots/settings.png)

The first start, before the key is entered: the last line of Home is red,
and **Back up now** stays greyed out until it is fixed.

![Home on the first start: access key not set](screenshots/home-first-start.png)

The version number is shown at the bottom of the menu ("FogBackup 0.11.2")
and in **Settings → About** (description, author, links to the source code
and to this guide). The green dot "FOG server connected" confirms the link.

## Home: is the PC ready?

![Home screen: last backup, Windows disk, readiness checks](screenshots/home.png)

The **Ready to back up** list gives the state of the PC. Everything must be
green (or yellow) to back up.

| Line | If it is red |
| --- | --- |
| UEFI firmware | PC in Legacy mode: switch to UEFI in the BIOS |
| Secure Boot | Secure Boot on and FOG not trusted yet: "Trust FOG…" banner (see below) |
| BitLocker off | decrypt C: and wait for the end |
| Fast startup off | yellow only: turned off automatically before the backup |
| Hibernation off | yellow only: hibernation is turned off **for good** by the **Restart now** click; Windows then deletes `hiberfil.sys` (often 10 to 30 GB), which is not in the backup (since 0.6.4) |
| Network cable on the FOG network | plug in the Ethernet cable. Also red if the cable leads to another network than the FOG server's; Wi-Fi does not count (the network start uses the cable). The detail names the card and its address |
| Network start available (UEFI IPv4) | enable UEFI network boot in the BIOS |
| Screen: HDMI on ... | never red, information (since 0.6.6): connector and graphics card of the screen under Windows. The backup screens appear where the BIOS appears (FOS starts with `nomodeset`). Yellow if the screen is virtual or missing, or if the screens are on two graphics cards: check which one shows the BIOS |
| FOG server reachable | FOG server stopped, or wrong address in Settings |
| Access key set | enter the key in Settings |

Example: a laptop on Wi-Fi only. The network start needs the cable, so
the line is red and the detail says why.

![Home: network cable check red on a Wi-Fi-only PC](screenshots/home-wifi-only.png)


Above it, Home shows the **latest backup** and, for 24 h, the **outcome of
the last operation**: green (finished), red (failed), or yellow if it is
still waiting because Windows restarted without going through the network
("**Restart and do it now**" to run it again, "**Cancel it**" to drop it).

| Finished | Waiting | Failed |
| --- | --- | --- |
| ![Backup finished banner](screenshots/home-backup-finished.png) | ![Backup still waiting banner](screenshots/home-backup-waiting.png) | ![Backup failed banner](screenshots/home-backup-failed.png) |

In the middle, the **Windows disk**: one box per partition in the bar, with
the used space in a dark shade and the free space in a light shade ("613.5 /
688.5 GB"). Below, one line per partition: number and name, file system,
size, used space (value, gauge, percentage) and **Backup**: "backed up"
(always backed up) or "never touched" (data, never read unless ticked).
Hovering over a box gives the details.

## Back up this PC

![What happens after each click](img/timeline.svg)

![Back up screen: system partitions, data partitions, note](screenshots/backup.png)

1. **Back up now** (or the **Back up** menu).
2. Leave **Include system partitions** ticked (normal case). Unticked: C:
   only, restorable on the same disk only.
3. **Data partitions** (rare): each one is listed under its name and letter
   ("NVME (F:)"), **unticked**. Ticking it adds it to this backup only
   (`-osdata-` name): a much bigger and longer backup (estimate shown). Only
   possible with "Include system partitions" and on a GPT disk.
4. An optional **note** ("before changing the SSD"…), then **Back up**.
5. FogBackup prepares FOG, then **waits** on "Ready to back up": no countdown
   (since 0.6.3). Save your work, then **Restart now**. **Cancel**, leaving
   the screen or closing FogBackup cancels everything: the task and the
   still-empty backup, removed from the list (likewise for **Cancel it** on
   the Home screen). A backup already made is never touched.

   ![FOG prepared, waiting for Restart now](screenshots/backup-ready.png)

6. The PC starts from the network, backs up, then returns to Windows by
   itself.
7. Open FogBackup again: green banner "Backup finished", the backup is in
   **Backups**. If notifications are set up, a notification arrives too (see
   "Notifications").

### Also back up a data partition (rare)

To keep, exceptionally, the state of a data partition of the Windows disk
together with the system (D:, F:…): before a risky operation, for example.
This is not a file backup; it is the whole partition, at a given date.

- **When backing up**: tick the partition ("Data (D:)") in **Back up**. The
  backup is named `<pc>-osdata-<date>`, its badge in **Backups** is
  "Windows + boot + data".

  ![Back up with the data partition ticked: estimate of the larger backup](screenshots/backup-with-data.png)

- **When restoring**: the partition is put back **only if you tick** "Also
  put back Data (D:)…" (Restore or Restore another PC), with a
  confirmation. Unticked, it stays as it is (same disk) or is recreated empty
  (wiped disk). So you can always go back to the Windows of that date without
  touching today's data.
- Ticked, everything that changed on the partition since the backup is lost,
  and it keeps at least its original size: on a smaller disk, the restore
  stops ("disk too small") without writing anything.

Example check, with a 10 GB file on D::

| Step | Result |
| --- | --- |
| Backup with D: ticked | 20.8 GB on the storage (D: 9.9 GB: a big file compresses poorly), 5 min |
| Folder added on D: after the backup | marker for what follows |
| Restore, box unticked | C: and Recovery only; D: not transferred, the folder **stayed** |
| Restore, box ticked (Restore another PC, from another PC) | C:, Recovery then D:; the folder is **gone**, the 10 GB file is there |

## Which restore?

Three questions decide; the next two sections detail each branch.

![Which restore: decision in three questions](img/restore-choice.svg)

## Restore this PC (Windows still starts)

To go back to the state of a backup: failed update, virus, damaged Windows.

![Restore screen: backup to restore and before/after comparison](screenshots/restore.png)

1. **Restore** → choose the backup (date).
2. Read the before/after comparison, tick the confirmation, **Restore**.

   ![Restore confirmation ticked](screenshots/restore-confirmed.png)

3. FogBackup prepares FOG, then **waits**: red banner "Windows on this PC
   will be replaced" with the date of the backup, and a red **Restart and
   restore** button. No countdown: nothing happens without that
   click. Save your work, then click.

   ![Restore prepared: Restart and restore](screenshots/restore-ready.png)

4. The PC restarts from the network, restores C: and the boot partitions,
   then returns to Windows. **D: is not touched.**

Wrong click: **Cancel**, leaving the screen or closing FogBackup cancels the
restore (the task is removed from FOG). The network boot is only scheduled
by the **Restart and restore** click: a Windows restart without it (update,
Start menu) comes back to Windows, and the task is cancelled. If the home
screen shows a pending restore, **Restart and do it now** asks again, naming
the backup.

`-osdata-` backup: an **Also put back NVME (F:)…** box, unticked, appears.
Ticking it also puts the data partition back in the state of the backup:
everything that changed on it since is lost (the confirmation says so).
Unticked, F: stays as it is.

## Restore another PC (disk replaced, PC that no longer starts)

This is done from **any working PC** that has FogBackup.

![Restore another PC: PC to restore and backup](screenshots/restore-other.png)


1. **Restore another PC** → **PC to restore** → **Backup** (an `-os-`
   backup).
2. Depending on the case:
   - **same disk**, damaged Windows: tick nothing;
   - **new disk or disk to wipe**: tick **The disk was replaced or wiped**
     and the confirmation (red banner). The whole disk is wiped, then
     rebuilt; D: is recreated **empty**;
   - **smaller disk**: also tick **The new disk is smaller than the old one**
     (see below);
   - `-osdata-` backup: **Also put back … from the backup** also puts back
     the data partition (red confirmation). Unticked, it stays intact, or is
     recreated empty on a wiped disk. Ticked, it keeps at least its original
     size: the disk must be large enough.
3. **Prepare the restore**.

   ![Restore another PC onto a new, smaller disk: wipe and reduced copy ticked](screenshots/restore-other-new-disk.png)

4. On the PC to restore, if Windows still starts there: FogBackup → Home →
   **Restart and do it now** (no key to press). Otherwise: cable plugged in,
   power on, **F12** at the logo (HP, Dell), choose the **IPv4** entry.
5. The progress card follows everything: waiting for the PC, preparing the
   disk, writing (percentage, GB, time left), then "Restore finished". The PC
   restarts into Windows by itself.

A larger disk is shared out automatically: C: and D: grow in proportion to
their original sizes (C: takes all the space if there was no D:). The
Windows recovery partition (WinRE) follows.

If the screen is closed and reopened during the operation, it reopens by
itself on the PC being restored.

### Smaller disk: the reduced copy

The backup is made for the size of the original disk. For a smaller disk,
the server builds a **reduced copy** (`…-small`), without touching the PC:

1. Tick **The new disk is smaller than the old one**: FogBackup tells whether
   the copy already exists.
2. Otherwise, it shows the command to run on the FOG server:
   `ssh <admin account>@192.0.2.10`, then
   `sudo fogx-shrink <backup name>`.
3. The bar follows the build (20 to 25 min); FogBackup can be closed. If
   notifications are set up, one of them announces that the copy is ready;
   FogBackup selects it by itself.
4. Then **Prepare the restore**, as above.

## Typical scenario: replace the disk of a PC

1. On the PC, with FogBackup: check Home (all green), **Back up**.
2. Save the user's files that are on D: (or elsewhere) separately: FogBackup
   does not back them up.
3. Shut down, fit the new disk.
4. On another PC that has FogBackup: **Restore another PC** → this PC →
   today's backup → **The disk was replaced or wiped** (+ "smaller" if the
   disk is smaller) → **Prepare the restore**.
5. On the PC: F12 → IPv4. It returns to Windows by itself.
6. Put the user's files back.

## Secure Boot: have FOG trusted (once per PC)

With Secure Boot on, the PC accepts FOG only after it has enrolled its key.
Home says so: "Secure Boot is on: this PC must trust FOG once".

![Home: Secure Boot on, FOG not trusted yet](screenshots/home-secure-boot.png)


1. **Trust FOG…** → **Prepare** → sit in front of the PC screen →
   **Restart now**.

   | Before | Prepared |
   | --- | --- |
   | ![Trust FOG: the steps](screenshots/trust.png) | ![Trust FOG prepared: Restart now](screenshots/trust-ready.png) |

2. The PC starts from the network and shows the **FOG menu**: arrow keys down
   to **Enroll Secure Boot Key (MOK attended setup)**, Enter.
3. Blue **Perform MOK management** screen: press a key **within 10
   seconds**.
4. **Enroll key from disk** → the last **iPXE** entry → **MOK.der**.
5. Optional: **View key 0** must show "FOG Secure Boot CA".
6. **Continue** → **Yes** → **Reboot**. Windows restarts.
7. Open FogBackup again: **Yes, it is done**. The Secure Boot line turns
   green.

![Secure Boot: the screens of the key enrolment](img/secure-boot.svg)

Screen missed: **Start again…** on Home. After that, backups and restores
work with Secure Boot on, with nothing more to do.

## The PCs screen: all PCs at a glance

![PCs screen: one card per PC, a backup in progress first](screenshots/pcs.png)

**PCs** menu. No need to open the FOG web interface to know where a PC
stands. One card per PC known to FOG, on **every server** of the settings,
those with an operation in progress first:

- **the state**: operation in progress with its live bar (GB copied, time
  left), or outcome of the last one ("Restored", "Backed up", "… failed",
  date and duration);
- **the markers**: "This PC", Secure Boot trusted ("trusts FOG"), network
  boot profile;
- **its backups**: the five most recent with date, type (Windows + boot,
  + data, Windows only, smaller disk) and size, and a dot per FOG server
  (green: stored, blue: copy in progress, struck through: in the trash). A
  click opens the backup's details;
- **"Restore this PC from another…"**: opens Restore another PC already set
  to this PC.

An operation in progress names the server running it. A PC is recognised by
its network card (MAC address) on every server: when it carries different
names on different servers, its card says "Also named …". The screen
updates by itself. A backup is linked to a PC by its name, or because a task
of that PC used it. Those that belong to no PC are listed in a "Not linked
to a PC" card: the total at the top counts everything.

## Backup list, copies and trash

**Backups** lists the backups with their type ("Windows + boot", "Windows
only", "Smaller disk") and **one column per FOG server** of the settings:
Stored, **+ Copy here** (copy to that server), copy in progress, Copy
failed, In trash. "target" marks the selected server, where new backups go.
Filter at the top: **All**, **By PC**, **This PC**.

![Backups screen: the backups and where each one is stored](screenshots/backups.png)

A click on a backup opens its **details** in a separate window, next to
FogBackup: one card per server, with Restore…, Copy here and **Move to
trash…**. The details follow the backup selected and close when the screen
changes.

**Copy here** copies a backup to another FOG server (from the selected
server if it has it, otherwise from the first one that has it). The
receiving server copies the files itself and reads every one back to
compare it with the original before the copy can be restored; nothing is
ever overwritten, and the original is never changed. Count a few minutes
per 10 GB.

**Activity** shows everything that runs on the servers: backups, restores
and copies in progress (with Cancel), failed copies (Retry or Discard) and
the latest operations. The badge of the menu counts the operations in
progress.

**Deleting a backup**: in its details, **Move to trash…** on one server. It
goes to the **trash of that server only** and stays there 30 days; the
other servers keep their copy. Refused if the backup is protected in FOG
or in use (backup, restore or copy in progress). For the most recent backup
of a PC, a second confirmation is asked. The **Trash** screen (button at
the top of Backups) puts it back (**Put back**) or deletes it at once
(**Delete now…**, cannot be undone). Keep at least the latest backup that
has been **restored successfully** once.

Never delete a folder of the image storage by hand.

## Check that a restore really replaced drive C

The Windows log is on C:, hence in the backup:

```powershell
Get-WinEvent -FilterHashtable @{LogName='System'; ProviderName='Microsoft-Windows-Kernel-General'; Id=12,13; StartTime=(Get-Date).AddDays(-1)} | Sort-Object TimeCreated | Format-Table TimeCreated, Id -AutoSize
```

The last shutdown (13) must be the one from **before the backup**, directly
followed by the start (12) after the restore. Simpler: put a marker file on
C: after the backup; it must be gone.

## Notifications

Optional. If the notification relay is installed (see
[notify/README.md](../notify/README.md)), the start (⏳), end (✅) and failure
(❌) of backups, restores and reduced copies are sent to the chosen
notification service (phone, messaging…). Nothing to set per PC.

## If something gets stuck

When a PC does not reach FOG, follow its path: which step of this
sequence fails tells where to look (cable and firmware, DHCP, TFTP, task).

![Network boot: how a PC reaches FOG](img/network-boot.svg)

| Symptom | What to do |
| --- | --- |
| "Back up now" greyed out | a red line on Home: fix it |
| The PC restarts into Windows without backing up | Home: yellow "waiting" banner → **Restart and do it now**; otherwise check UEFI IPv4 network boot in the BIOS |
| The PC does not start from the network (F12) | cable? UEFI network boot enabled? choose **IPv4**, not IPv6 |
| "udhcpc: no lease", then "Failed to get an IP via DHCP!" on screen (FOS) | the PC has lost the network: nothing was written, the task is still waiting. Turn the PC off (mains unplugged for 10 s), start again. If even the network boot no longer gets through, with the link lights on: restart the network **switch** (already seen with a small desk switch that no longer forwarded the PC's port). If the server has the 10-second boot delay (see [INSTALL.md](INSTALL.md)), "Sleeping 10 seconds…" on screen is normal |
| "Verification failed: Security Policy Violation" on screen | Secure Boot on and FOG not trusted: **Trust FOG** |
| "this disk does not match the backup" on screen | other disk or Windows reinstalled: nothing was written. Start again with **The disk was replaced or wiped** |
| "disk too small" on screen | smaller disk: reduced copy |
| "this PC has N internal disks and nothing says which one holds Windows" | PC with several disks backed up without FogBackup 0.5.3 or later: run the operation again from FogBackup on the PC. Nothing was read or written |
| "the Windows disk of this PC (fogx_disk=…) is not here" | Windows disk missing, replaced by an already used disk, or reformatted: wipe it (it will be taken as the only blank disk), or run FogBackup again on the PC. Nothing was written |
| "several disks carry the id…" | two cloned disks carry the same identifier: unplug the clone for the duration of the operation |
| Black screen after the download (ASUS X201EP…) | firmware that rejects the recent iPXE: see "Special PCs" in [INSTALL.md](INSTALL.md#11-special-pcs-and-firmware-pitfalls) |
| After a restore to a new disk, the PC does not find Windows | rare: fogx recreates the boot entry; otherwise F12 → Windows Boot Manager, or a rescue tool on a USB stick able to start an installed Windows |
| A prepared restore must no longer take place | **Cancel the prepared restore** (Restore another PC), or **Cancel it** on the PC's Home |
| FogBackup rejects the key | key copied incompletely, or disabled in FOG: issue a new one, see [INSTALL.md §9.1](INSTALL.md#91-fog-account-for-fogbackup) |

## What not to do

- Tick "The disk was replaced or wiped" for a PC whose D: you want to keep:
  the whole disk is wiped.
- Restore the factory Secure Boot keys in the BIOS.
- Enable the PXE options of the network's DHCP server (Internet box, NAS,
  router), or add a second DHCP server: the FOG server's proxy DHCP serves
  the network boot.
- Delete folders of the image storage by hand.
- Change the arguments of a host in FOG (`fogx=os`, `fogx_pxe=`…) without
  knowing what they do: FogBackup manages them.

## Appendix: without FogBackup, from the FOG interface

For a case FogBackup does not cover, everything can still be done in the FOG
web interface (`https://192.0.2.10/fog/management`):

1. **Hosts**: the PC (registered by FogBackup, or by "Quick Registration" in
   the FOG menu). Its **Host Kernel Arguments** drive fogx: `fogx=os`
   (Windows + boot backup), `fogx_wipe=1` (wipe the disk at the next restore,
   removed automatically afterwards), `fogx_data=<GUID>` (add this data
   partition to the next backup) and `fogx_restore_data=1` (put it back at
   the next restore), both removed automatically afterwards, `fogx_disk=<id>`
   (Windows disk, permanent, set by FogBackup: `Get-Disk | select Number,
   Guid` in Windows, lowercase without braces), `fogx_force=1` (accept
   different GUIDs, cloned disk), `fogx_pxe=secureboot` (signed network
   boot).
2. **Images** → Create New Image: type **Multiple Partition Image - Single
   Disk (Not Resizable)**, partitions **Everything** (fogx), or **Partition N
   only** (C: only, native FOG). Never "Resizable" on a PC that has a data
   partition: FOS would shrink it.
3. Host page → **Host Image** = the image → **Update** (wait for the green
   notification) → **Basic Tasks** → Capture or Deploy.
4. Start the PC from the network (F12 → IPv4). Follow-up: Tasks → Active
   Tasks.

**Debug mode** (tick "Schedule as debug task" when creating the task): FOS
stops at a command prompt. `lsblk -o NAME,SIZE,FSTYPE,LABEL` shows the
disks, `fog` runs the task step by step, `reboot` gives up.
