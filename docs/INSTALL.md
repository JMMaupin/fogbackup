# Installation

This page installs a FOG 1.6.1 server on Debian 13, adds fogx and its server
scripts, and publishes FogBackup for the PCs of the local network. Using it
afterwards: [GUIDE.md](GUIDE.md) ([français](GUIDE.fr.md)).

Addresses in this page are documentation examples (RFC 5737): `192.0.2.10`
for the FOG server, `192.0.2.20` for a NAS. Replace them with yours, here and
in `site.conf`.

Points marked **(to be checked)** come from general knowledge or from the
reference installation's notes, but have not been verified step by step for
this procedure. Please report what you find.

## In short

![Installation, step by step](img/install-steps.svg)

| # | Where | What | Section |
| --- | --- | --- | --- |
| 1 | hypervisor | a Debian 13 VM with a static address, and the image storage (a large disk, or a NAS share) | [3](#3-variant-a-hyper-v-on-windows-11-pro-images-on-a-local-disk), [4](#4-variant-b-a-nas-as-storage-node-nfs) |
| 2 | VM | FOG 1.6.1 with its official installer, then a few FOG settings | [5](#5-install-fog-161) |
| 3 | VM | copy this repository, fill in `site.conf`, run `install.sh` | [6](#6-install-fogx-installsh) |
| 4 | LAN | network boot through the VM's proxy DHCP; one test PC reaches the FOG menu | [7](#7-network-boot-pxe) |
| 5 | FOG web interface | the `FogBackup` role, the API-only account and its access key | [9.1](#91-fog-account-for-fogbackup) |
| 6 | development PC | build FogBackup and publish it on the VM (`publish-vm.sh`) | [9.3](#93-publish-fogbackup-on-the-fog-server) |
| 7 | each PC | `Get-FogBackup.bat`, paste the key, back up | [9.4](#94-on-the-pcs), [GUIDE.md](GUIDE.md) |

## Contents

1. [Overview](#1-overview)
2. [Network requirements](#2-network-requirements)
3. [Variant A: Hyper-V on Windows 11 Pro, images on a local disk](#3-variant-a-hyper-v-on-windows-11-pro-images-on-a-local-disk)
4. [Variant B: a NAS as storage node (NFS)](#4-variant-b-a-nas-as-storage-node-nfs)
5. [Install FOG 1.6.1](#5-install-fog-161)
6. [Install fogx (`install.sh`)](#6-install-fogx-installsh)
7. [Network boot (PXE)](#7-network-boot-pxe)
8. [Secure Boot](#8-secure-boot)
9. [FogBackup](#9-fogbackup)
10. [Notifications (optional)](#10-notifications-optional)
11. [Special PCs and firmware pitfalls](#11-special-pcs-and-firmware-pitfalls)
12. [Backing up the FOG server](#12-backing-up-the-fog-server)
13. [Sources](#13-sources)

## 1. Overview

| Element | Choice |
| --- | --- |
| FOG server | **FOG 1.6.1** in a **Debian 13** virtual machine |
| Hypervisor | Hyper-V on an always-on Windows 11 Pro PC (variant A), or the hypervisor of a NAS (variant B). Not on a PC you want to back up: a host cannot back itself up through its own FOG VM |
| Image storage | `STORAGE=local`: a large disk of the VM mounted on `/images`, FOG's own storage node (variant A). `STORAGE=nfs`: a NAS share declared as FOG's master storage node; PCs write to it directly over NFS and the VM stays light (variant B) |
| Network boot | **proxy DHCP** (dnsmasq) on the FOG server: the existing DHCP server of the LAN hands out addresses, the FOG server only tells PXE clients which boot file to load |
| PCs | UEFI, wired Ethernet, BitLocker off, Windows Boot Manager first in the boot order (see the guide) |
| Windows application | **FogBackup**, published by the FOG server on the LAN |

Sizing of the reference VM: 2 vCPU, 4 GB of RAM, 32 GB system disk (FOG
itself used about 4 GB of it). A Windows backup without data partitions was
13 GB compressed on a test PC.

## 2. Network requirements

![Network boot: how a PC reaches FOG](img/network-boot.svg)

- **A single DHCP server on the LAN.** If both the Internet box and another
  device (NAS, router) serve DHCP, turn one off. With two servers, a PC may
  take its address from the "wrong" one: in the reference installation, a
  PC served by the box did not see FOG.
- **No network boot options in that DHCP server** (for example, the PXE tab
  of the DHCP Server of Synology DSM stays **disabled**). The FOG server's
  proxy DHCP answers the PXE part.
- The FOG server needs a **static address outside every DHCP range**
  (`FOG_SERVER_IP`), on the same network segment as the PCs (a proxy DHCP
  answers broadcasts, it does not cross routers).
- Network boot is **local network only**: PCs on a VPN or elsewhere cannot
  use FOG.
- **One FOG server per LAN.** Each fogx installation runs a proxy DHCP; with
  two of them, a PC takes the boot file of whichever answers first. To try
  a second installation on a network that already has one, stop the other
  one's proxy (`sudo systemctl stop dnsmasq` on it, `start` afterwards), or
  shut its VM down cleanly, or test on a separate switch. Its address must
  also differ.
- The FOG server is directly on the LAN, not behind the firewall of its host
  (bridged traffic): expose nothing of it beyond the LAN. The reference
  installation also disabled IPv6 on the server (see
  [section 5](#5-install-fog-161)).

## 3. Variant A: Hyper-V on Windows 11 Pro, images on a local disk

This is the main case: no NAS, the images live on a large disk of the
Windows PC that hosts the FOG VM.

The reference installation ran on a NAS hypervisor (variant B); the Hyper-V
commands below are standard Hyper-V, **(to be checked)** end to end with
FOG.

### 3.1 Host prerequisites

- **Windows 11 Pro** or higher (Enterprise, Education): Hyper-V is not
  available on Windows 11 Home. Hardware virtualisation enabled in the BIOS
  (Intel VT-x / AMD-V).
- A **wired Ethernet adapter**. The Hyper-V switch must be bridged to it: not
  the Wi-Fi adapter, not the "Default Switch" (NAT), neither of which lets
  PCs boot from the VM.
- The host is **always on**: no sleep, no hibernation, and the VM **starts
  automatically** with Windows. If the host is off or asleep, no PC can be
  backed up or restored.
- A **large SSD or HDD** for the images, separate from the system disk if
  possible.
- **Limitation:** the host itself cannot be backed up by this FOG server. To
  back it up, the host would have to boot from the network while its own VM
  is off.

Enable Hyper-V (PowerShell as administrator, then restart):

```powershell
Enable-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V -All
```

Keep the host awake on mains power:

```powershell
powercfg /change standby-timeout-ac 0
powercfg /change hibernate-timeout-ac 0
powercfg /hibernate off
```

Windows Update still restarts the host from time to time: set its active
hours so that restarts do not happen during backups. The VM shuts down with
the host and starts again with it (settings below).

### 3.2 External virtual switch

```powershell
Get-NetAdapter                       # note the name of the Ethernet adapter
New-VMSwitch -Name "LAN" -NetAdapterName "Ethernet" -AllowManagementOS $true
```

`-AllowManagementOS $true` keeps the host on the network through the same
adapter. Same thing in Hyper-V Manager: Virtual Switch Manager → New virtual
network switch → **External** → the Ethernet adapter → "Allow management
operating system to share this network adapter".

### 3.3 Generation 2 VM with Secure Boot

```powershell
$vm = "fog"
New-VM -Name $vm -Generation 2 -MemoryStartupBytes 4GB -SwitchName "LAN" `
    -NewVHDPath "C:\Hyper-V\fog\fog-system.vhdx" -NewVHDSizeBytes 32GB
Set-VM -Name $vm -ProcessorCount 2 -StaticMemory `
    -AutomaticStartAction Start -AutomaticStopAction ShutDown -CheckpointType Disabled
# Debian is signed through the Microsoft third-party UEFI authority
Set-VMFirmware -VMName $vm -EnableSecureBoot On -SecureBootTemplate MicrosoftUEFICertificateAuthority
Add-VMDvdDrive -VMName $vm -Path "C:\ISO\debian-13-amd64-netinst.iso"
Set-VMFirmware -VMName $vm -FirstBootDevice (Get-VMDvdDrive -VMName $vm)
```

- The Secure Boot template must be **"Microsoft UEFI Certificate
  Authority"**: with the default "Microsoft Windows" template, Debian's shim
  is refused.
- Automatic start action "Always start this virtual machine automatically",
  automatic stop action "Shut down the guest operating system".
- Checkpoints are disabled: a checkpoint of a VM with a large image disk
  keeps growing differencing files.

### 3.4 Image storage disk

Either a **VHDX** on the large disk (simple, the disk stays usable by the
host for other files):

```powershell
New-VHD -Path "E:\FOG\fog-images.vhdx" -SizeBytes 2TB -Dynamic
Add-VMHardDiskDrive -VMName $vm -Path "E:\FOG\fog-images.vhdx"
```

Or a **physical disk in pass-through**, dedicated to the VM. The disk must be
offline on the host:

```powershell
Get-Disk                                   # note the disk number
Set-Disk -Number 2 -IsOffline $true
Add-VMHardDiskDrive -VMName $vm -DiskNumber 2
```

Size: count one backup per PC and per date you want to keep, plus room for
`fogx-shrink`, which works in a sparse file on the image storage.

### 3.5 Debian 13

Install Debian 13 from the netinst ISO: no desktop, with "SSH server" and
"standard system utilities". Then:

- give the VM its **static address** (`FOG_SERVER_IP`) outside the DHCP
  ranges, with the LAN's gateway and DNS;
- create an administration account with `sudo` (for example `fogadmin`) and
  put your SSH public key in its `~/.ssh/authorized_keys`: `publish-vm.sh`
  uses it from the development PC (`FOG_SSH`, `FOG_SSH_KEY` in `site.conf`).
  `publish-vm.sh` runs `sudo` over a non-interactive SSH session, so this
  account needs **passwordless sudo** (as in the reference installation),
  at least while you publish.

Mount the image disk on `/images` **before** installing FOG, so that the
FOG installer creates its folders on it:

```sh
lsblk                                   # find the image disk, e.g. /dev/sdb
sudo mkfs.ext4 -L fog-images /dev/sdb
sudo mkdir -p /images
echo 'LABEL=fog-images /images ext4 defaults 0 2' | sudo tee -a /etc/fstab
sudo mount /images
```

Then [install FOG](#5-install-fog-161). In `site.conf`:

```sh
STORAGE=local
IMAGES_DIR=/images
NFS_EXPORT=
```

## 4. Variant B: a NAS as storage node (NFS)

The images are on a NAS share; the NAS is declared as FOG's **master storage
node**, and PCs read and write the images there directly over NFS. The FOG
server (a VM on the NAS's hypervisor, on Hyper-V, or any Debian machine)
stays small. This is how the reference installation runs, with a Synology NAS
under DSM 7; the menu names below are DSM's. On **TrueNAS**, see
[section 4.4](#44-on-truenas-community-edition-scale).

Why not mount the NAS share in the FOG server and re-export it: the Linux
NFS server handles an export of an NFS mount point badly.

### 4.1 NAS settings

1. **A shared folder** for the images, for example `fog-images`, with the
   **recycle bin disabled**.
2. **A dedicated NAS account**, for example `fogproject`, with an
   **alphanumeric password**: `$` and `/` break FOG. Permissions on the share:
   administrators and this account read/write, nothing else.
3. **Folder tree** to create on the share (from a PC over SMB, for example):
   - an empty `.mntcheck` at the root and in `dev/` (FOS refuses to work
     without them: "Could not verify mount point");
   - `dev/postinitscripts/` (fogx's loader goes there: a capture mounts only
     `dev/`, a restore mounts the root, and FOS also looks in
     `dev/postinitscripts`);
   - `postdownloadscripts/fog.postdownload`, empty (optional, but avoids an
     error when FOS starts).
4. **SFTP**: Control Panel → File Services → FTP → SFTP → enable, port 22.
   Restrict the SFTP application privilege to the FOG account (and the
   administrators). FOG 1.6 uses SFTP at the end of a capture to rename
   `dev/<MAC>` to `<image>` (FOG 1.5 used FTP).
5. **NFS**: File Services → NFS → enable (NFSv3 included). NFS rule on the
   share:
   - client: the LAN subnet;
   - read/write;
   - squash: **"Map all users to admin"**;
   - asynchronous;
   - allow connections from non-privileged ports;
   - **"Allow users to access mounted subfolders" ticked** (PCs mount
     `…/<share>/dev`).

   About squash: FOG tutorials use "No mapping" (root). The reference
   installation maps to admin (no root on the NAS, in line with FOG's
   security advisory that moves to `all_squash`). If a capture fails at the
   final move, go back to "No mapping".
6. **FTP**: not needed with FOG 1.6 and a single storage node (FTP is only
   used for replication). Enable it only if a test asks for it.

Repeated login failures of the FOG account can get the FOG server's address
banned by the NAS's automatic blocking (DSM: Auto Block): type the password
carefully.

### 4.2 Tests from the FOG server, before the first capture

```sh
showmount -e 192.0.2.20
sudo mount -t nfs 192.0.2.20:/path/to/fog-images/dev /mnt && ls -a /mnt   # must show .mntcheck
sudo umount /mnt
sftp fogproject@192.0.2.20         # then: ls /fog-images/dev
```

On Synology, the NFS path is the share's full path on the volume
(`/volumeN/<share>`), while SFTP shows the shares at its root
(`/<share>`). On TrueNAS, both use the real path
(`/mnt/<pool>/fog-images`).

To check that the NAS maps every client to the FOG account, write a test
file on the mounted share: `ls -ln` must show the FOG account's uid, not
root's (0) or `nobody`.

### 4.3 FOG storage node

After [installing FOG](#5-install-fog-161): FOG web interface → menu
**Storage Nodes** → **Create New Storage Node**:

- Storage Node Name: for example the NAS's name; Storage Group: `default`;
- Storage Node IP: the **NAS's** address (not the FOG server's);
- **Storage Node Master**: ticked;
- Network Interface: the FOG server's network interface (for example
  `ens3`, see `ip -br link` on the server);
- Storage Node Image Path: the share's full NFS path (Synology:
  `/volumeN/<share>`). FOG stores it without a trailing `/`, whether you
  type one or not;
- Storage Node FTP Path: the share as SFTP sees it (Synology: `/<share>`);
  in FOG 1.6 it is used as the SFTP path;
- **Node Service Account** and its password: the NAS's FOG account. The
  greyed `fog` shown in the empty field is only a hint, not a value: type
  the account name;
- **Create**. Leave the other fields as they are.

FOG server's own node (`DefaultMember`): FOG removes its Master flag by
itself as soon as the NAS node is Master in the same group. Open it
(Storage Nodes → List All Storage Nodes), set **Storage Node Max Clients**
to 0, untick **Storage Node Enabled**, then **Update**: the replication
service then never copies the images back to the server.

Expected and harmless: the dashboard shows errors for the disk space and
bandwidth of the NAS node (the NAS does not have FOG's `status/*.php` pages).

In `site.conf`:

```sh
STORAGE=nfs
IMAGES_DIR=/mnt/fogx-images            # where the server scripts mount the share
NFS_EXPORT=192.0.2.20:/path/to/fog-images
```

### 4.4 On TrueNAS Community Edition (SCALE)

The same variant B, with both the FOG VM and the images on one TrueNAS
machine. Checked end to end on **TrueNAS Community Edition 25.10.8**
(formerly TrueNAS SCALE); menu names and labels below are that version's.
Do it from a PC on the LAN, signed in to the TrueNAS web interface with a
**Full Admin** account: with a more limited role (Sharing Admin, for
example), the **Add** buttons of the steps below are locked.

1. **Network bridge, first.** A VM attached directly to the NAS's network
   card usually cannot reach the NAS itself, so it could not mount the
   image share. A bridge also puts the VM on the LAN as a machine of its
   own, which the proxy DHCP needs. System → **Network** → card
   Interfaces → **Add**:
   - Type **Bridge**. The proposed name (`br1`) can stay; `br0` below;
   - Bridge Members: the physical interface;
   - IP address: the NAS's address and netmask, as a **static address**
     on the bridge. TrueNAS removes the address from the physical
     interface by itself.
   - **Save**. A **Set Gateway and DNS** window follows: the gateway is
     required (the LAN's router), DNS as on the LAN. **Register**.
   - **Test Changes** (the delay is adjustable, 60 s by default),
     reconnect to the web interface at the same address, then **Save
     Changes**. TrueNAS undoes the change by itself if it is not confirmed
     in time.

   The bridge has **its own MAC address**, different from the physical
   card's. A NAS that took its address from DHCP gets another one on the
   bridge (possibly one that belongs to another device): give the bridge
   a static address, and take that address out of the DHCP range or
   reserve it in the DHCP server.
2. **Dataset for the images**: Datasets → the pool → **Add Dataset**, for
   example `fog-images`, preset **Generic** (the default). Its path is
   `/mnt/<pool>/fog-images`.
3. **FOG account**: Credentials → Users → **Add**:
   - Username `fogproject`. **Do not name it `fog`**: that is the name of
     FOG's own web administrator ([section 5](#5-install-fog-161)), and
     two accounts with the same name and different passwords are easily
     mixed up;
   - an **alphanumeric password** (`$` and `/` break FOG);
   - Allow Access: untick **SMB** (ticked by default), tick **SSH Access**
     (it also ticks Shell Access), and tick **Allow SSH Login with Password
     (not recommended)**: FOG uses SFTP, which runs over SSH with this
     password;
   - Shell: `bash`; Primary Group: the proposed **new `fogproject`
     group**;
   - **Home Directory**: required for SSH login (with `/var/empty`, the
     form answers "Cannot be enabled without a valid home path and login
     shell"). Choose for example `/mnt/<pool>/home` and tick **Create Home
     Directory**.
4. **Dataset permissions**: Datasets → `fog-images` → Permissions →
   **Edit** (Unix Permissions Editor): User and Group `fogproject`, tick
   **Apply User** and **Apply Group**, read/write/execute for the owner
   and the group (775). Save.
5. **Folder tree**, the same as on any NAS (`.mntcheck` at the root and in
   `dev/`, `dev/postinitscripts/`, `postdownloadscripts/fog.postdownload`).
   From the TrueNAS shell (System → Shell, or SSH with the admin account):

   ```sh
   cd /mnt/<pool>/fog-images
   sudo mkdir -p dev/postinitscripts postdownloadscripts
   sudo touch .mntcheck dev/.mntcheck postdownloadscripts/fog.postdownload
   sudo chown -R fogproject:fogproject .
   ```

6. **NFS share**: Shares → UNIX (NFS) Shares → **Add**:
   - Path: `/mnt/<pool>/fog-images`;
   - Networks: the LAN, for example `192.0.2.0/24`;
   - **Advanced Options**: **Mapall User** `fogproject`, **Mapall Group**
     `fogproject`. Every client then writes as the FOG account: the
     equivalent of Synology's "Map all users to admin", without root;
   - **Save**. A **Start NFS Service** window follows, with "Enable this
     service to start automatically" already ticked: **Start**.

   Then System → Services → **NFS** (edit): Enabled Protocols shows NFSv3
   and NFSv4 (keep NFSv3), tick **Allow non-root mount** (the equivalent of
   Synology's "non-privileged ports"), **Save**.

   PCs mount the `dev/` subfolder of the share: Linux NFS servers allow it
   without an option. Check it with the tests of
   [section 4.2](#42-tests-from-the-fog-server-before-the-first-capture).
7. **SFTP**: System → Services → **SSH** is usually already running and
   started automatically; nothing else to set. The account's "Allow SSH
   Login with Password" (step 3) allows password login for this account
   only, the rest of the NAS keeps key-only login (no Password Login
   Groups needed). TrueNAS does not lock SFTP users into a folder: SFTP
   sees the real path, `/mnt/<pool>/fog-images`.
8. **The VM**: Virtual Machines → **Add**. The wizard has seven pages:
   - **Operating System**: Guest OS **Linux**, name `fog`, Boot Method
     **UEFI**, Secure Boot not needed for the server itself, **Start on
     Boot** (ticked by default). **Enable Display**: TrueNAS 25.10 has no
     web console any more, the display is **VNC**, read with a separate
     VNC client at `<NAS address>:5900`. Bind: the NAS's address; a
     display **password is required, 8 characters at most**;
   - **CPU And Memory**: 2 virtual CPUs, 4 GiB;
   - **Disks**: create a new zvol of 32 GiB; the disk type is **AHCI by
     default: choose VirtIO**;
   - **Network Interface**: VirtIO (the default), attached to **`br0`**;
   - **Installation Media**: the Debian 13 netinst ISO. **Upload New Image
     File** first asks for an ISO save location: a dataset, for example
     `<pool>/isos` (create it first). An ISO already copied to a dataset
     (over SSH, for example) can be chosen in the tree instead;
   - **GPU**: nothing; **Confirm Options**: **Save**, then start the VM.

   Then install Debian as in [section 3.5](#35-debian-13), without the
   image disk part (the images are on the NFS share). The Debian 13.8
   netinst ISO starts normally on TrueNAS 25.10.8.

   - **After the installation, the VM starts the installer again**: the
     virtual CD-ROM comes before the disk in the boot order. Power the VM
     off, VM → **Devices** → delete the CD-ROM, start the VM again.
   - The VNC console may fill with `AF_VSOCK` kernel messages: harmless.
     To keep the console readable:
     `echo 'kernel.printk = 3 4 1 3' | sudo tee /etc/sysctl.d/20-quiet-console.conf && sudo sysctl --system`.
   - If the host name proposed by DHCP or IPv6 is not the one you want
     (for example a name built from the IPv6 address), fix it with
     `sudo hostnamectl set-hostname fog`.
9. **FOG storage node and `site.conf`**: as in
   [section 4.3](#43-fog-storage-node), with TrueNAS's paths:
   - Storage Node Image Path: `/mnt/<pool>/fog-images`;
   - Storage Node FTP Path: `/mnt/<pool>/fog-images` (the same path, SFTP
     is not chrooted);
   - Node Service Account: `fogproject`;
   - `NFS_EXPORT=192.0.2.20:/mnt/<pool>/fog-images`.

## 5. Install FOG 1.6.1

On the Debian 13 server, as root.

1. **Static address** (if not set during the Debian installation), outside
   the DHCP ranges.
2. **IPv6** (optional): the reference installation disabled it, the server
   not being behind any firewall:

   ```sh
   printf 'net.ipv6.conf.all.disable_ipv6 = 1\nnet.ipv6.conf.default.disable_ipv6 = 1\n' \
       > /etc/sysctl.d/90-disable-ipv6.conf
   sysctl --system
   ```

   These are the exact two lines of the reference installation.
   With IPv6 disabled, the TFTP server must listen on IPv4 only (step 5).
3. **FOG 1.6.1** from the official repository, `stable` channel:

   ```sh
   apt install -y git
   git clone https://github.com/FOGProject/fogproject.git /root/fogproject
   cd /root/fogproject/bin
   ./installfog.sh -Y --channel stable
   ```

   The reference installation used exactly `installfog.sh -Y --channel
   stable` from a clone in `/root/fogproject` (FOG 1.6.1, `stable` branch).
   In 1.6 the installer is `bin/installfog.sh`; `--help` lists the options
   (`-Y` accepts the defaults, `--channel` records the update channel used by
   `bin/updatefog.sh`, `--boot-delay` is described below). Answers wanted: **no DHCP
   service** on the FOG server and no proxy DHCP of its own (fogx sets up
   the proxy DHCP; `install.sh` warns if FOG's `ltsp.conf` exists), HTTPS for
   the web interface, HTTP for the network boot. Add `--boot-delay 10` to
   keep the 10-second boot delay of [section 7](#7-network-boot-pxe) across
   reinstallations. If the installer asks you to open the web interface to
   install or update the database schema, do so, then continue.
4. **Web interface** `https://192.0.2.10/fog/management` (the certificate
   warning of the browser is expected: FOG signs with its own authority).
   The installer creates the administrator **`fog`** with the password
   **`password`**: sign in with them, then change that password (the user
   menu at the top right, or User Administration → Users → `fog`). This
   `fog` exists only in FOG's database; it is not the NAS's FOG account of
   [section 4](#4-variant-b-a-nas-as-storage-node-nfs).
5. **TFTP** (`tftpd-hpa`): with IPv6 disabled, in `/etc/default/tftpd-hpa`,
   set `TFTP_ADDRESS="0.0.0.0:69"` (with `":69"` alone, the first request
   failed). Optional: add `-vvv` to `TFTP_OPTIONS` for a detailed log. Then
   `systemctl restart tftpd-hpa`.
6. **FOG settings** (FOG Configuration → FOG Settings). The page lists the
   sections on the left and has no Save button: each value is saved as
   soon as you leave its field, or tick a box, and a "Settings Update
   Success" message confirms it.
   - `FOG_CHANGE_HOSTNAME_EARLY` = **0**: otherwise FOS renames Windows to
     the FOG host name at every restore. The FOG host name can then differ
     from the Windows name. It is in the **General Settings** section of
     FOG Settings (the reference installation changed it in the database,
     table `globalSettings`, which has the same effect).
   - `FOG_PXE_MENU_TIMEOUT` = 15: time to choose a FOG menu entry (for
     example to enrol the Secure Boot key). It is in the **FOG Boot
     Settings** section. Check it in the menu FOG serves:
     `curl -s 'http://127.0.0.1/fog/service/ipxe/boot.php?mac=00:00:00:00:00:01' | grep timeout`
     shows `--timeout 15000` (milliseconds).
   - `FOG_KERNEL_ARGS` = **nomodeset** (**General Settings** section): the
     FOS kernel keeps the display set up by the firmware instead of loading
     its own graphics driver. Without it, on a PC with HDMI and DisplayPort
     outputs, the driver switched the HDMI off: no picture for the whole
     backup, although the BIOS and Windows showed on it. If you change it in
     the database rather than in the web interface, FOG keeps serving the
     old value from its settings cache for up to 5 minutes; run
     `touch /opt/fog/cache/.settings_cache_flush` to make it reread. Check:
     the same `curl` piped to `grep -c nomodeset` gives a non-zero count.
7. **Check the image storage tree**. Variant A: the FOG installer should
   have created `/images` with `.mntcheck`, `dev/.mntcheck`,
   `dev/postinitscripts/` and `postdownloadscripts/` (the 1.6.1 installer
   does, with an empty `dev/postinitscripts/fog.postinit` and
   `postdownloadscripts/fog.postdownload`; `install.sh` keeps that original
   `fog.postinit` as `fog.postinit.before-fogx`):

   ```sh
   ls -a /images /images/dev /images/dev/postinitscripts /images/postdownloadscripts
   ```

   Create what is missing, as listed in [section 4.1](#41-nas-settings).
   Variant B: the tree is the one created on the share
   ([section 4.1](#41-nas-settings) or [4.4](#44-on-truenas-community-edition-scale));
   create the NAS storage node ([section 4.3](#43-fog-storage-node)).

## 6. Install fogx (`install.sh`)

### 6.1 Copy the repository to the FOG server

Any folder will do; `~/fogbackup` below, in the home folder of the
administration account (here `fogadmin`). Two ways:

- **From the Git hosting**, on the FOG server:

  ```sh
  sudo apt install -y git
  git clone <repository URL> ~/fogbackup
  ```

- **From a Windows PC that has the repository** (Git Bash, SSH access to
  the server), without installing git on the server: `git archive` sends
  exactly the committed files, nothing private (`site.conf`, `*.cer`,
  builds) can leave by mistake:

  ```sh
  cd /path/to/the/repository
  git archive --format=tar HEAD | ssh fogadmin@192.0.2.10 'mkdir -p ~/fogbackup && tar -x -C ~/fogbackup'
  ```

### 6.2 Fill in `site.conf`

On the server:

```sh
cd ~/fogbackup
cp site.conf.example site.conf
nano site.conf
```

`install.sh` uses only the **network** and **image storage** values:

| Value | Example | Meaning |
| --- | --- | --- |
| `FOG_SERVER_IP` | `192.0.2.10` | static address of this server; must be one of its addresses |
| `LAN_NETMASK` | `255.255.255.0` | netmask of the LAN, for the proxy DHCP |
| `STORAGE` | `local` or `nfs` | images on a disk of the server, or on a NAS share |
| `IMAGES_DIR` | `/images` | where FOG's images are, seen from the server |
| `NFS_EXPORT` | `192.0.2.20:/volume/fog` | `nfs` only: the NAS export |

The other values (`FOG_SSH…`, `FOG_ROOT_CA`, `NOTIFY_URL`) are read on the
development PC by `publish-vm.sh` and by the notification relay. Keep the
same `site.conf` in both places (copy it with `scp`): it is never
committed.

### 6.3 Run `install.sh`

```sh
cd ~/fogbackup
sudo ./fos-extension/server/install.sh ./site.conf
```

`install.sh` downloads nothing. It first checks `site.conf`, that FOG is
installed, that `FOG_SERVER_IP` is an address of this server (its interface
becomes the proxy DHCP's interface), and that the commands it needs are
there; otherwise it stops and names the packages to install, for example:

```sh
sudo apt install dnsmasq mariadb-client python3 xz-utils cpio cron nfs-common
```

(`nfs-common` is required for `STORAGE=nfs`: `install.sh`, `fogx-shrink` and
`fogx-trash` mount the NAS share. With `STORAGE=local` it is still needed
to receive copies of backups from another FOG server, which `fogx-copy`
reads over NFS: `install.sh` only warns without it.) Right after FOG 1.6.1 on Debian 13, only `dnsmasq` was
missing; the others came with FOG or with Debian. Installing the `dnsmasq`
package starts it with Debian's default configuration, which serves no
DHCP; the proxy DHCP starts only when `install.sh` writes its
configuration. **From then on the LAN has one more proxy DHCP**: see "One
FOG server per LAN" in [section 2](#2-network-requirements) before running
`install.sh` on a network that already has a FOG server.

Then it installs:

| Installed | Role |
| --- | --- |
| `/etc/fogx/fogx.conf` | the values of `site.conf` used on the server (same names, shell syntax), read by the server scripts |
| `$IMAGES_DIR/dev/postinitscripts/fog.postinit`, `fogx.sh` | fogx itself, loaded by FOS at the start of every task. FOG's original `fog.postinit` (a template that does nothing), if there is one, is kept once as `fog.postinit.before-fogx`; a tree created by hand on a NAS has none. With `STORAGE=nfs`, the NAS share is mounted on `IMAGES_DIR` for the copy, then unmounted |
| `/etc/dnsmasq.d/fog-proxy.conf` | the proxy DHCP, rendered from `fos-extension/server/fog-proxy.conf.in` (`FOG_SERVER_IP`, `LAN_NETMASK`, interface), checked with `dnsmasq --test`; dnsmasq enabled and restarted when it changed |
| `/usr/local/sbin/fogx-pxe-sync`, `fogx-pxe-sync.timer` (10 s) | boot file per PC (`fogx_pxe=` profiles): list in `/etc/fogx/pxe-hosts`, state in `https://<server>/fogx-status/pxe.json`, which FogBackup waits for before restarting a PC |
| `/usr/local/sbin/fogx-clear-wipe`, `/etc/cron.d/fogx-clear-wipe` (every minute) | removes one-shot host arguments (`fogx_wipe`, `sbmokpw`, `fogx_data`, `fogx_restore_data`) from every host without a task in progress |
| `/usr/local/sbin/fogx-events`, `fogx-events.timer` (15 s) | FOG events in `https://<server>/fogx-status/events.json`, for the optional notifications |
| `/usr/local/sbin/fogx-shrink` | reduced copy of an image for a smaller disk, run on demand: `sudo fogx-shrink <image>` |
| `/usr/local/sbin/fogx-copy`, `fogx-copy.timer` (15 s) | copies to this server a backup of another FOG server, when FogBackup asks for it (**Copy here**): reads the source's storage over read-only NFS, reads every file back and compares its SHA-256, never overwrites anything; progress in `fogx-status/copy-<id>.json`, log `/var/log/fogx-copy.log` |
| `/usr/local/sbin/fogx-trash`, `fogx-trash.timer` (15 s) | trash of the backups: a backup deleted in FogBackup (**Move to trash**) is kept 30 days in `<storage>/.fogx-trash/<key>`, then deleted for good; runs the **Put back** and **Delete now** requests of FogBackup (request records `[fogx-untrash] <key>`, `[fogx-purge] <key>`); with `STORAGE=nfs` it mounts the share read-write under `/run/fogx-trash` only while moving; state in `fogx-status/trash.json`, log `/var/log/fogx-trash.log` |
| `/var/www/html/fogx-status/` | state files read by FogBackup |

If FOG's installer set up its own proxy DHCP (`/etc/dnsmasq.d/ltsp.conf`),
`install.sh` warns: remove that file, two proxies would conflict. It also
warns when FOG was installed with another address than `FOG_SERVER_IP`.

`install.sh` is idempotent: run it again after changing `site.conf` or
updating the repository; unchanged files are left alone. fogx is used from
the next task on, nothing to restart. A FOS task shows "fogx loaded" at its
start when the loader ran; if it did not (files missing, NFS mount failed),
FOS does its own "Everything" capture, data partitions included: slow, but
nothing is destroyed. Details of each component:
[fos-extension/README.md](../fos-extension/README.md).

### 6.4 Check

```sh
systemctl is-active dnsmasq fogx-pxe-sync.timer fogx-events.timer fogx-copy.timer fogx-trash.timer   # active ×5
ls /images/dev/postinitscripts/     # IMAGES_DIR: fog.postinit, fogx.sh (STORAGE=nfs: mount the share first)
curl -sk https://192.0.2.10/fogx-status/pxe.json                    # JSON, written every 10 s
```

Then start one PC from the network (F12 → IPv4): it must show the FOG menu
([section 7](#7-network-boot-pxe)).

**Copies between FOG servers.** With several FOG servers in FogBackup's
settings, a backup can be copied from one to another (**Copy here**). The
receiving server's `fogx-copy` mounts the **source's** master storage
read-only over NFS, at the address and path of the source's master storage
node. That export must therefore accept NFS reads from the receiving
server: FOG's own `/images` export (`STORAGE=local`) accepts every address
by default; a NAS export (`STORAGE=nfs`) must list the receiving server's
address. Check from the receiving server:

```sh
showmount -e <source storage address>      # the export and who may mount it
```

The FogBackup role needs no extra right for copies or for the trash: both
work by creating and deleting image records (`image.create`,
`image.delete`); the files are moved by `fogx-copy` and `fogx-trash` on the
server.

### 6.5 Update fogx later

Bring the new version the same way (`git pull` in `~/fogbackup`, or the
`git archive` command again: it overwrites the files and keeps
`site.conf`), then run `install.sh` again. It shows each file as
`installed` or `unchanged` and restarts only what changed.

## 7. Network boot (PXE)

The proxy DHCP (dnsmasq, from the FOG 1.6 "Proxy DHCP" documentation) does
no DNS (`port=0`) and listens on ports 67 and 4011 of the LAN interface. It
sends:

| Client | File |
| --- | --- |
| Legacy BIOS | `undionly.kkpxe` |
| UEFI x64 | `snponly.efi` (FOG 1.6 iPXE), or the file of the PC's profile |
| UEFI 32-bit | `i386-efi/snponly.efi` |

Profiles, set per PC by the FOG host argument `fogx_pxe=<profile>`
(FogBackup sets it from its analysis of the PC; for a special case, write it
by hand in FOG):

| Profile | File | Use |
| --- | --- | --- |
| none | `snponly.efi` | general case |
| `secureboot` | `secureboot/snponly-shimx64.efi` | Secure Boot on: Microsoft-signed shim (UEFI CA 2011 and 2023), signed iPXE, FOS kernel signed by FOG's key |
| `secureboot-ipxe` | `secureboot/ipxe-shimx64.efi` | same, with iPXE's own network drivers (if the firmware's network does not come up) |
| `ipxe-1.5.9` | `old-1.5.9/snponly.efi` | older iPXE for firmware that hangs with the recent one ([section 11](#11-special-pcs-and-firmware-pitfalls)) |

Optional: links `<file>.0` in `/tftpboot`, in case a client asks for that
name.

**10-second delay before iPXE's DHCP request** (recommended). With some
Realtek network cards behind a small switch, iPXE sent its DHCP request
before the link was really up; the server never received it and the PC went
back to Windows. The delay is the `FOG-BOOT-DELAY` block of
`/tftpboot/autoexec.ipxe`: uncomment its two lines `echo Sleeping…` and
`sleep 10`.

- That file is **hard-linked** in 5 folders (`/`, `i386-efi/`, `arm64-efi/`,
  `secureboot/`, `secureboot/arm64-efi/`): the delay applies to every EFI
  boot, signed chain included, and every network boot takes 10 s longer.
- Edit it **in place** (`cat new > autoexec.ipxe`), never with `sed -i`,
  which would break the links. Keep a copy of the original.
- **A FOG reinstallation rewrites this block.** To keep the delay, run
  `installfog.sh --boot-delay 10`, which also applies it to legacy BIOS PCs.

Log of the proxy: `journalctl -u dnsmasq` (`log-dhcp` is on); log of
`fogx-pxe-sync`: `/var/log/fogx-pxe-sync.log` (changes only).

## 8. Secure Boot

FOG 1.6.1 ships the signed chain in `/tftpboot/secureboot/`: Microsoft-signed
shim, signed iPXE, and a FOS kernel signed by the "FOG Secure Boot CA" key
(issued by "FOG Server CA", generated by your installation). Nothing to add
on the server.

- A PC with Secure Boot on gets the `secureboot` profile (FogBackup sets it).
- It must **enrol FOG's key once** (MOK). Without it, the firmware refuses
  the FOS kernel: "Verification failed: Security Policy Violation".
- FOG's own "Enroll Secure Boot" task does **not** work with Secure Boot on
  (it starts FOS, which is signed by the key to enrol). The working way is
  FogBackup's **Trust FOG**: `secureboot` profile, network boot, FOG menu →
  **Enroll Secure Boot Key (MOK attended setup)** → blue MokManager screen
  (a key within 10 s) → Enroll key from disk → "iPXE" volume → `MOK.der` →
  Continue → Yes → Reboot. FOG records `mok-pending`; the user's confirmation
  in FogBackup sets the host to `mok` (API, field `sbenrollvia`). Step by
  step: [GUIDE.md](GUIDE.md#secure-boot-have-fog-trusted-once-per-pc).
- Never use "Reset Secure Boot keys to factory defaults" in a PC's BIOS: it
  removes the Microsoft 2023 certificates added by Windows Update.

## 9. FogBackup

### 9.1 FOG account for FogBackup

FogBackup talks to FOG through FOG's REST API. It does not use a person's
login: it presents an **access key**, a *Bearer token* issued by FOG to a
dedicated **service account**. That account can do only what its **role**
allows, and it can never sign in to the web interface. This is done once
per FOG server, in about ten minutes, in the FOG web interface
(`https://192.0.2.10/fog/management`, signed in as the FOG administrator
created during the installation).

![FogBackup's access key: role, user, token, paste per PC](img/access-key.svg)

The three objects, and why:

| Object | Name used here | What it is for |
| --- | --- | --- |
| Role | `FogBackup` | the list of what FogBackup may do, and nothing more: a stolen key cannot change the server, the users or the storage |
| User | `fogbackup` | the service account that holds the role and the key; "API Only", so no password and no web sign-in |
| API token | `FogBackup PCs` | the access key itself, pasted once on each PC in FogBackup's Settings |

#### Step 1: check that the API is enabled

FOG Configuration → **FOG Settings** → section **API System** →
`FOG_API_ENABLED` must be ticked. It is on by default in FOG 1.6.1.

#### Step 2: create the role `FogBackup`

None of the built-in roles fits: Technician cannot create images,
Administrator gives everything.

1. Menu **User Administration** → **Roles** → **Create New Role**.
2. **Role Name**: `FogBackup`. **Role Description**: for example "Service
   account of FogBackup". **Allowed Networks**: empty, or your local network
   (for example `192.0.2.0/24`) to accept the key from the LAN only. Create.
   "Role Create Success" appears and the form is emptied again.
3. Open the role: **Roles** → **List All Roles** → `FogBackup`, tab
   **Permissions**. It is a grid: one row per area
   (Hosts, Images, Tasks…), one column per action (View, Create, Edit,
   Delete, Task, Export). Leave **Administrator (full access)** unticked
   and tick exactly these boxes:

   | Area (row) | View | Create | Edit | Delete | Task |
   | --- | :---: | :---: | :---: | :---: | :---: |
   | Hosts | ✔ | ✔ | ✔ | | ✔ |
   | Images | ✔ | ✔ | | ✔ | ✔ |
   | Storage Groups | ✔ | | | | |
   | Tasks | ✔ | | | | ✔ |

   In FOG's own notation: `host.view`, `host.create`, `host.edit`,
   `host.task`, `image.view`, `image.create`, `image.delete`, `image.task`,
   `storagegroup.view`, `task.view`, `task.task`. **Update**.

   What each one is for:
   - *Hosts*: find the PC by its MAC address (the API's
     `macaddressassociation` lookup falls under Hosts → View), register it,
     write the host arguments that drive fogx (`fogx=os`, `fogx_disk=`…),
     start and cancel its tasks;
   - *Images*: list the backups and create the dated image of a new backup.
     *Delete* is only used for the image that FogBackup has just created
     and that stayed **empty** (backup cancelled before it started): FOG's
     API removes the record, never the image files, and FogBackup checks
     first that the image has no data and no capture;
   - *Storage Groups*: attach a new image to the storage;
   - *Tasks*: follow the running tasks and their progress.

4. Tab **Task Types**: tick **Capture** and **Deploy**, the only two types
   FogBackup starts. Leave "All task types, including types added later"
   unticked. **Update**. FOG accepts a task only if the role allows its type
   here *and* gives the Task permission of the previous step.

#### Step 3: create the service account `fogbackup`

1. Menu **User Administration** → **Users** → **Create New User**.
2. **User Name**: `fogbackup`. Tick **API Only Account** ("a service
   account: it may hold API tokens and can never sign in to this
   interface"): the password fields disappear, FOG gives the account an
   unusable random password. Leave **User API Enable** unticked (the legacy
   API access, not needed for access keys). Create; the form is emptied
   again.
3. Open the user (**Users** → **List All Users** → `fogbackup`), tab
   **Roles**: click the `FogBackup` row to select it, then **Add
   selected**; its **Associated** box is then ticked. No other role,
   Administrator above all.

#### Step 4: issue the access key

1. Still on the user `fogbackup`: tab **API**, card **Bearer API Tokens** →
   **Issue Token**. The upper card of the same tab ("User API Enable",
   "User API Token") is FOG's legacy API access: leave it alone.
2. **Name** ("what this token is for"): for example `FogBackup PCs`. It is
   required and unique for this account. **Expires**: empty for no expiry,
   or a date if your policy asks for one (FogBackup then needs a new key
   after that date). **Issue Token**.
3. The window **Copy this token now** shows the key: a long string that
   starts with `fog_`. **It is shown only this once**: FOG keeps a hash of
   it, not the key itself. Copy it into your password manager, then
   **Done**.

The tokens of every account can also be seen in FOG Configuration →
**API Tokens**.

#### Step 5: give the key to FogBackup, PC by PC

On each PC, the first time: FogBackup → **Settings** → **Access key** →
paste → **Test connection** → **Save** (screenshot in the [user
guide](GUIDE.md#start-fogbackup)). Windows encrypts the key for that PC only
(DPAPI): it is pasted again on every PC. One key can serve all PCs; issue
one per group of PCs if you want to be able to cut off one group without
the others.

#### Lost, leaked or replaced key

The key is never shown again, and that is not a problem: issue a new one
(step 4), paste it on the PCs (step 5), then, in the token list of the user
`fogbackup`, tick the old one → **Disable selected** (can be undone) or
**Delete selected** (final). The **Last Used** column tells whether a key is
still in use before you disable it. A PC whose key no longer works says
"The access key was refused by the FOG server" (Home, line "FOG server
reachable", and **Test connection** in Settings).

Never put a key in the repository, in `site.conf`, in a script or in a
screenshot.

### 9.2 FOG's root certificate

FogBackup trusts only the FOG server's own certificate authority. Download it
from `https://192.0.2.10/fog/management/other/ca.cert.der` and save it at the
repository root as `fog-root-ca.cer` (the `FOG_ROOT_CA` value of `site.conf`;
`*.cer` files are never committed). The chain is: server certificate →
"FOG Web CA" → "FOG Server CA". FOG publishes no revocation list, so
FogBackup does not check revocation.

Every FOG installation creates its **own** authority: a FogBackup.exe built
for one server (section 9.3) does not trust another one. To point a PC at
another FOG server without rebuilding, use FogBackup's **Settings**: FOG
server address, **Server certificate authority** → **Choose file…**, and
the access key of that server. Settings are kept per PC and take
precedence over the values built into the exe; **Use built-in** goes back
to the authority built into the exe. To get the file on the PC, open the
URL above in a browser: it saves `ca.cert.der`, and Windows Explorer, which
hides known extensions, shows it as `ca.cert`. The file dialog of
FogBackup 0.7.0 lists only `*.cer`, `*.crt` and `*.pem`: type the full name
`ca.cert.der` in its File name box. Renaming it in Explorer only works with
the extensions shown (View → Show → File name extensions): otherwise
"ca.cer" becomes `ca.cer.der`, still hidden from the dialog.

### 9.3 Publish FogBackup on the FOG server

On a development PC with the **.NET 10 SDK**, **Git Bash** and SSH access to
the FOG server (`FOG_SSH`, `FOG_SSH_KEY`, optional `FOG_SSH_HOSTKEY_ALIAS` in
`site.conf`):

```sh
fogbackup/tools/publish-vm.sh
```

It reads `site.conf` at the repository root (no arguments), builds a
self-contained `FogBackup.exe` (`dotnet publish -c Release`) with the server
address (`https://$FOG_SERVER_IP/fog`) and the root authority
(`FOG_ROOT_CA`) embedded, and puts on the server, in
`/var/www/html/fogbackup/`:

- `FogBackup.exe`, written to a temporary file then renamed (a download in
  progress never sees a half-written file), after checking its SHA-256;
- `version.json` (version, SHA-256, size, date, commit);
- `Get-FogBackup.bat`, with the server address filled in (the repository's
  copy holds a `@FOG_SERVER_IP@` marker and is not usable as is).

A local copy goes to `fogbackup/publish/FogBackup.exe`. Without the `FogServer` and `FogRootCa`
properties, FogBackup still builds: the server address is empty and there
is no embedded authority; both are then entered in Settings.

Run it again after every FogBackup version change (`<Version>` in
`fogbackup/src/FogBackup.csproj`). Since FogBackup 0.9.0, publishing a
version **delivers it to every PC**: FogBackup reads `version.json` from
its selected server (over HTTPS, checked against that server's authority)
at start and when the server changes, and installs any newer version by
itself. With several FOG servers, publish the same version on each one.

### 9.4 On the PCs

PCs get FogBackup with **`Get-FogBackup.bat`**
(`http://192.0.2.10/fogbackup/Get-FogBackup.bat`): it downloads
`FogBackup.exe` to the Desktop and checks its hash against `version.json`.
Browsers block `.exe` downloads; the .bat does not. At its first start,
FogBackup (0.9.0 and later) installs itself in
`C:\Program Files\FogBackup\` (Start menu and Desktop shortcuts, entry in
Windows Settings → Apps), restarts from there and deletes the downloaded
copy; it then keeps itself up to date from the FOG server. The rest is in the
[guide](GUIDE.md#start-fogbackup). Component details:
[fogbackup/README.md](../fogbackup/README.md).

## 10. Notifications (optional)

To be told when a backup, a restore or a reduced copy starts, ends or fails:

- on the FOG server, `fogx-events` (installed by `install.sh`) writes the
  last 50 events to `https://<server>/fogx-status/events.json` (host and
  image names, times, durations: nothing secret);
- `notify/fog_notify.py` reads that file every 15 s and relays new events
  to an HTTP endpoint (`NOTIFY_URL` in `site.conf`; empty: disabled). It can
  run in a container (`notify/compose.yaml`) on any machine of the LAN.

Details and the endpoint's contract: [notify/README.md](../notify/README.md).

## 11. Special PCs and firmware pitfalls

- **ASUS X201EP** (AMI BIOS of 2014, UEFI only, no CSM): black screen, iPXE
  hangs at once with **every** iPXE of FOG 1.6 (`snponly`, `ipxe`, `snp`,
  `realtek`). It works with the iPXE of **FOG 1.5.9** (iPXE 1.20.1, 2020):
  profile `fogx_pxe=ipxe-1.5.9`, file `/tftpboot/old-1.5.9/snponly.efi`,
  extracted from the FOG repository:

  ```sh
  mkdir -p /tftpboot/old-1.5.9
  git -C /root/fogproject show 1.5.9:packages/tftp/snponly.efi > /tftpboot/old-1.5.9/snponly.efi
  ```

  `install.sh` does not provide this file. With this
  iPXE, the FOG menu cursor is invisible and "Boot from hard disk" does not
  hand over: Windows Boot Manager must stay first in the boot order, and the
  network boot goes through the firmware's Boot Override. Other old
  firmware with the same symptom: try the same profile.
- **HP ProDesk 400 G3**: also boots in legacy BIOS PXE (`undionly.kkpxe`)
  unless set to UEFI: Advanced → Option ROM Launch Policy → **All UEFI**.
- **Realtek network cards**: see the 10-second boot delay
  ([section 7](#7-network-boot-pxe)).
- **First start after a restore with wipe**: the firmware's "Windows Boot
  Manager" entry may point to the old EFI partition. fogx checks it with
  `efibootmgr` and creates the entry if needed ("fogx: creating the UEFI boot
  entry for Windows"). Otherwise, Windows recreates it at its first start
  (from F12 → Windows Boot Manager, or a rescue tool able to start an
  installed Windows).
- **Smaller disk with a moved Recovery partition**: WinRE may end up
  disabled (`reagentc /info`); `reagentc /disable` then `reagentc /enable`
  turns it back on.
- **Secure Boot keys**: never reset them to factory defaults (see
  [section 8](#8-secure-boot)).
- **BitLocker / device encryption**: must be off before a backup.
- **Wi-Fi**: no network boot; laptops need a PXE-capable USB Ethernet
  adapter.

## 12. Backing up the FOG server

FOG's MariaDB database is a register (hosts, images, tasks, storage nodes);
the images themselves are files on the storage. Back it up with FOG
Configuration → **Configuration Save**, or `mysqldump fog`, and keep the
dump on the image storage. Keep `/etc/fogx/fogx.conf` and your `site.conf`
too.

## 13. Sources

- FOG 1.6 installation: <https://docs.fogproject.org/en/latest/1.6/installation/server/install-fog-server>
- FOG 1.6 storage node (SFTP): <https://docs.fogproject.org/en/latest/1.6/management/web/storage-node>
- FOG 1.6 proxy DHCP: <https://docs.fogproject.org/en/latest/1.6/installation/network-setup/proxy-dhcp>
- Synology as FOG master node (forum, FOG 1.5.4): <https://forums.fogproject.org/topic/12168/fog-1-5-4-how-to-setup-nas-synology-diskstation-as-master-node>
- Synology DHCP Server and remote PXE: <https://kb.synology.com/en-global/DSM/help/DhcpServer/connection_network_dhcp_server?version=7>
