# FogBackup

Windows application that backs up and restores **Windows and its boot**
(EFI, MSR, C:, Recovery) with FOG and the fogx extension. Data partitions
(D: and others) are neither read nor written, except on request: a data
partition ticked in Back up (image `-osdata-`, `fogx_data=`), put back only if
asked for at restore time (`fogx_restore_data=1`). User guide:
[../docs/GUIDE.md](../docs/GUIDE.md) (with a screenshot of every screen);
how it fits in the whole: [../docs/ARCHITECTURE.md](../docs/ARCHITECTURE.md);
server side: [../fos-extension/README.md](../fos-extension/README.md).

## Technical choices

| Point | Choice |
| --- | --- |
| Language | C# + WPF, .NET 10, Windows 11 Fluent theme |
| Delivery | a single self-contained `FogBackup.exe` (`dotnet publish -c Release`), nothing to install; **served by the FOG server** on the local network: `http://<FOG server>/fogbackup/FogBackup.exe` and `version.json` (version, SHA-256, size, date, commit), uploaded by [tools/publish-vm.sh](tools/publish-vm.sh) (run after each delivered commit) |
| Rights | administrator (manifest, in Release only) |
| Server | FOG 1.6 REST API, `https://<FOG server>/fog`; schema: [docs/fog-openapi-1.6.1.json](docs/fog-openapi-1.6.1.json) |
| HTTPS | chain checked against FOG's root authority (embedded at build time, or a `.cer` file chosen in Settings), the only authority accepted; no revocation check (FOG publishes none) |
| Access | Bearer token `fog_…` of the FOG user `fogbackup` (role `FogBackup`), typed in the **Settings** screen (masked field) and **encrypted by Windows** (DPAPI, machine scope): it can only be decrypted on this PC, is never shown again nor logged |
| Settings | Settings screen: server address, root authority (embedded or `.cer` file), access key; saved in `%ProgramData%\FogBackup\settings.json`, a folder restricted to administrators and SYSTEM (in Debug: `%LOCALAPPDATA%\FogBackup-dev`) |
| Language of the code | English throughout: interface, identifiers, comments |
| Version | `x.y.z`, `<Version>` tag of `src/FogBackup.csproj` (currently 0.7.0), shown in the title and at the bottom of the menu ("FogBackup 0.7.0"): `z` for a fix, `y` for a new feature; to change before each exe delivered to a PC |

## Building for your FOG server

The values specific to an installation are not in the sources. They are
given to the build as MSBuild properties:

| Property | Effect | Without it |
| --- | --- | --- |
| `FogServer` | default server address, e.g. `https://192.0.2.10/fog` | empty: to type in Settings |
| `FogRootCa` | path of FOG's root authority (`.cer`), embedded in the exe so that it trusts this server only | no embedded authority: a `.cer` file to choose in Settings |

```text
dotnet publish src/FogBackup.csproj -c Release -o build/publish -p:FogServer=https://192.0.2.10/fog -p:FogRootCa=C:/path/to/fog-root-ca.cer
```

FOG's root authority is downloaded from
`https://<FOG server>/fog/management/other/ca.cert.der`.

**Normal route: [tools/publish-vm.sh](tools/publish-vm.sh)**, from Git Bash
on the development PC. It reads `site.conf` at the repository root (copy of
`site.conf.example`): `FOG_SERVER_IP` gives `FogServer`, `FOG_ROOT_CA`
(relative to the repository root, or absolute) gives `FogRootCa`, and
`FOG_SSH`, `FOG_SSH_KEY`, `FOG_SSH_HOSTKEY_ALIAS` the SSH access to the FOG
server (account with `sudo`). The script then:

1. builds in `build/publish-stage` (a running `publish/FogBackup.exe` is
   locked by Windows);
2. uploads the exe to `/var/www/html/fogbackup/` on the FOG server under a
   temporary name, checks its SHA-256 there, then renames it: a download in
   progress never sees a half-written exe;
3. writes `version.json` (version, SHA-256, size, date, git commit of the
   repository, `+modified` if `fogbackup/src` has uncommitted changes,
   `unknown` outside a git repository);
4. uploads [tools/Get-FogBackup.bat](tools/Get-FogBackup.bat), with the
   `@FOG_SERVER_IP@` marker replaced by the server's address;
5. copies the exe to `publish/` if that file is not in use.

`site.conf`, `*.cer`, `build/`, `bin/`, `obj/` and `publish/` are never
committed.

## Getting FogBackup on a PC

`Get-FogBackup.bat`, taken from `http://<FOG server>/fogbackup/Get-FogBackup.bat`:
double-click, it downloads `FogBackup.exe`, checks its hash against
`version.json` and puts it on the Desktop. Browsers block `.exe` downloads;
the .bat does not go through them. No administrator rights needed for the
download; FogBackup itself asks for them when started.

## Using FogBackup with another FOG server

The exe is not tied to one server. In the **Settings** screen: the server
address, its root authority ("Choose file…", `.cer` file taken from the FOG
server) and an access key created on that server. An old plain-text
`fogbackup.token` file next to the exe is offered for import, then deleted.

Server side: FOG 1.6 with the API enabled, a user with the `FogBackup` role
(below), and the fogx extension installed on its storage
(`dev/postinitscripts/fog.postinit` and `fogx.sh`, see
[../fos-extension/README.md](../fos-extension/README.md)); `fogx-shrink`
only for smaller disks.

FOG role `FogBackup` (permissions): `host.view`, `host.create`,
`host.edit`, `host.task`, `image.view`, `image.create`, `image.delete`,
`image.task`, `storagegroup.view`, `task.view`, `task.task`; task types
Capture and Deploy. The MAC address lookup (`macaddressassociation`) falls
under `host.view`; `image.delete` only removes the still-empty image of a
cancelled backup. Step by step, token included:
[../docs/INSTALL.md §9.1](../docs/INSTALL.md#91-fog-account-for-fogbackup).

## Screens

Screenshots of every screen: [../docs/screenshots/](../docs/screenshots/),
shown in context in the [user guide](../docs/GUIDE.md).

| Screen | Purpose |
| --- | --- |
| Home | readiness of the PC (UEFI, Secure Boot, BitLocker, fast startup, network cable, UEFI IPv4 network boot, FOG server, access key), last backup, outcome of the last operation for 24 h ("Restart and do it now", "Cancel it"), the Windows disk with one box per partition (used and free space, backed up or never touched) |
| Back up | backup of this PC, with "Include system partitions", optional data partitions (unticked by default) and a note |
| Restore | restore of this PC from a dated backup, with before / after comparison and confirmation |
| Restore another PC | restore prepared from any working PC: same disk, replaced or wiped disk, smaller disk (reduced copy made on the server by `fogx-shrink`), live progress |
| Backups | the backups of this PC and their type |
| PCs | every PC known to FOG: operation in progress with live progress, outcome of the last one, Secure Boot trust, network boot profile, five most recent backups |
| Settings | server address, root authority, access key, connection test |
| Trust FOG | one-time enrolment of FOG's Secure Boot key on a PC with Secure Boot on (MOK, `sbmokpw=`) |

## What a backup does

1. Reads the PC (read only): Windows disk, partition roles, BitLocker, fast
   startup, network cable, UEFI IPv4 network boot entry.
2. In FOG: finds the host by the MAC address of the Ethernet adapter (or
   creates it), creates the dated image `<host>-os-YYYY-MM-DD-HHMM`, sets the
   host to that image with `fogx=os` and the Windows disk identifier
   (`fogx_disk`), queues a capture task. With "Include system partitions"
   unticked: image `<host>-win-…` of type "Partition N only", without fogx
   (can only be restored to the same disk).
3. No countdown: the screen waits for an explicit "Restart now" click.
   Only then, in Windows: fast startup turned off if it is on, hibernation
   turned off for good (`powercfg /hibernate off`: Windows deletes
   `hiberfil.sys`, so it is not in the image; FOS never writes to the disk),
   one-time network boot scheduled (`bcdedit /set {fwbootmgr} bootsequence`), restart.
4. "Cancel", leaving the screen or closing FogBackup removes the FOG task and
   the image created in step 2 if it is still empty: a FogBackup name, no
   bytes on the server, no capture finished or running. FOG's API only
   deletes the image record, never files. A Windows restart without the
   click comes back to Windows.

A restore of the same PC follows the same path with a deploy task; the
button is a red "Restart and restore", under a red banner that names the
backup date and what is lost. fogx refuses to write if the disk no longer
matches.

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

## Tool modes (testing)

```text
FogBackup.exe --inspect file.json          state of the PC as JSON
FogBackup.exe --check-server file.txt      connection test to FOG
FogBackup.exe --snapshot home|backup|backups|restore|restoreother|pcs|settings file.png
FogBackup.exe --demo                       demo mode (below)
FogBackup.exe --screenshots <folder>       every screen of the guide, in demo mode
```

## Demo mode and screenshots

`--demo` starts FogBackup on a made-up PC ("OFFICE-PC", one 1 TB NVMe disk
with Windows and a data partition) talking to a made-up FOG server
([src/Services/Demo.cs](src/Services/Demo.cs)): FOG's REST API is answered
in memory by an `HttpMessageHandler`, with a few PCs, backups and a capture
in progress. Addresses are documentation values (RFC 5737 IP, RFC 7042
MAC). **Nothing is changed on the PC**: no restart, no `bcdedit`, no
`powercfg`, no settings saved. Useful to try the interface or to show it
without a FOG server.

`--screenshots <folder>` runs the demo off-screen and saves the 20 PNG
files of [../docs/screenshots/](../docs/screenshots/) (scenes and clicks in
[src/DemoScreenshots.cs](src/DemoScreenshots.cs)), then exits. Run it after
a change to a screen, from a **Debug** build (the Release build asks for
administrator rights):

```text
dotnet build src/FogBackup.csproj -c Debug -o build/debug
build/debug/FogBackup.exe --screenshots ../docs/screenshots
```
