using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using FogBackup.Models;
using Microsoft.Win32;

namespace FogBackup.Services;

// Read-only view of the PC's state: nothing is modified here (project rule:
// the backup never touches the PC's disk).
public static class SystemInspector
{
    // GPT partition types (same GUIDs as fogx)
    static readonly Guid GptEfi = new("c12a7328-f81f-11d2-ba4b-00a0c93ec93b");
    static readonly Guid GptMsr = new("e3c9e316-0b5c-4db8-817d-f92df00215ae");
    static readonly Guid GptRecovery = new("de94bba4-06d1-4d40-a16a-bfd50179d6ac");
    static readonly Guid GptBasicData = new("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7");

    const string StorageNs = @"root\Microsoft\Windows\Storage";

    public static PcInfo Inspect()
    {
        var (manufacturer, model) = ReadComputer();
        var disks = ReadDisks();
        // Secure Boot: checked by AppState, which knows whether FOG is already
        // trusted by this PC (state of the host in FOG)
        var checks = new List<ReadinessCheck>
        {
            CheckFirmware(),
            CheckStartDisk(disks),
            CheckBitLocker(),
            CheckFastStartup(),
            CheckHibernation(),
            CheckNetworkCable(),
            CheckNetworkBootEntry(),
            CheckBootOrder(),
            DisplayInspector.Check(),
        };
        // Offline disks (clone): reported only when there are some
        checks.AddRange(CheckOfflineDisks(disks));
        return new PcInfo(
            Environment.MachineName,
            manufacturer,
            model,
            ReadOsName(),
            IsUefi() ? "UEFI" : "BIOS",
            disks,
            checks,
            IsSecureBootOn());
    }

    // Secure Boot on (registry, readable without special rights)
    public static bool IsSecureBootOn() =>
        IsUefi() && Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\SecureBoot\State",
            "UEFISecureBootEnabled", 0) is int v && v != 0;

    // ------------------------------------------------------------ machine

    static (string, string) ReadComputer()
    {
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem");
            foreach (ManagementObject o in s.Get())
                return ((o["Manufacturer"] as string ?? "").Trim(), (o["Model"] as string ?? "").Trim());
        }
        catch (ManagementException) { }
        return ("", "");
    }

    static string ReadOsName()
    {
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Caption FROM Win32_OperatingSystem");
            foreach (ManagementObject o in s.Get())
                return (o["Caption"] as string ?? "").Replace("Microsoft ", "").Trim();
        }
        catch (ManagementException) { }
        return "Windows";
    }

    [DllImport("kernel32.dll")]
    static extern bool GetFirmwareType(out uint firmwareType);

    static bool IsUefi() => GetFirmwareType(out var t) && t == 2;

    // ------------------------------------------------------------ disks

    internal static List<DiskInfo> ReadDisks()
    {
        var systemLetter = char.ToUpperInvariant(Path.GetPathRoot(Environment.SystemDirectory)![0]);
        var volumes = ReadVolumes();
        var disks = new List<DiskInfo>();
        using var ds = new ManagementObjectSearcher(StorageNs,
            "SELECT Number, FriendlyName, Size, PartitionStyle, BusType, Guid, Signature, IsOffline, OfflineReason FROM MSFT_Disk");
        foreach (ManagementObject d in ds.Get())
        {
            var number = Convert.ToInt32(d["Number"]);
            var parts = ReadPartitions(number, systemLetter, volumes);
            var style = Convert.ToUInt16(d["PartitionStyle"]);
            disks.Add(new DiskInfo(
                number,
                (d["FriendlyName"] as string ?? "").Trim(),
                Convert.ToInt64(d["Size"]),
                style switch { 1 => "MBR", 2 => "GPT", _ => "RAW" },
                BusName(Convert.ToUInt16(d["BusType"])),
                parts.Any(p => p.Role == PartitionRole.Windows),
                parts,
                DiskId(style, d["Guid"] as string, d["Signature"]),
                d["IsOffline"] is bool off && off,
                Convert.ToInt32(d["OfflineReason"] ?? 0)));
        }
        return disks.OrderBy(d => d.Number).ToList();
    }

    // Same notation as blkid (PTUUID): lower-case GUID with hyphens, or MBR
    // signature as 8 lower-case hexadecimal digits
    static string? DiskId(ushort style, string? guid, object? signature) => style switch
    {
        2 => ParseGuid(guid)?.ToString("D"),
        1 when signature != null && Convert.ToUInt32(signature) != 0 => Convert.ToUInt32(signature).ToString("x8"),
        _ => null,
    };

    sealed record VolumeInfo(string? Label, string? FileSystem, long Free, long Size);

    // Volumes found by their letter ("C") and by their path
    // ("\\?\Volume{…}\"): EFI and Recovery have no letter
    static Dictionary<string, VolumeInfo> ReadVolumes()
    {
        var map = new Dictionary<string, VolumeInfo>(StringComparer.OrdinalIgnoreCase);
        using var vs = new ManagementObjectSearcher(StorageNs,
            "SELECT DriveLetter, Path, FileSystemLabel, FileSystem, Size, SizeRemaining FROM MSFT_Volume");
        foreach (ManagementObject v in vs.Get())
        {
            var info = new VolumeInfo(
                v["FileSystemLabel"] as string,
                v["FileSystem"] as string,
                Convert.ToInt64(v["SizeRemaining"] ?? 0L),
                Convert.ToInt64(v["Size"] ?? 0L));
            if (v["DriveLetter"] is char c && c != '\0') map[char.ToUpperInvariant(c).ToString()] = info;
            if (v["Path"] is string path && path.Length > 0) map[path] = info;
        }
        return map;
    }

    static List<PartitionInfo> ReadPartitions(int disk, char systemLetter, Dictionary<string, VolumeInfo> volumes)
    {
        var list = new List<PartitionInfo>();
        using var ps = new ManagementObjectSearcher(StorageNs,
            $"SELECT PartitionNumber, Offset, Size, DriveLetter, AccessPaths, GptType, Guid, MbrType, IsSystem FROM MSFT_Partition WHERE DiskNumber = {disk}");
        foreach (ManagementObject p in ps.Get())
        {
            char? letter = p["DriveLetter"] is char c && c != '\0' ? char.ToUpperInvariant(c) : null;
            var gptType = ParseGuid(p["GptType"] as string);
            VolumeInfo? vol = null;
            if (letter is char l) volumes.TryGetValue(l.ToString(), out vol);
            if (vol == null && p["AccessPaths"] is string[] paths)
                foreach (var path in paths)
                    if (volumes.TryGetValue(path, out vol)) break;
            // No file system (MSR, raw partition): used space unknown
            long? used = vol != null && !string.IsNullOrEmpty(vol.FileSystem) && vol.Size > 0
                ? Math.Max(0, vol.Size - vol.Free) : null;
            list.Add(new PartitionInfo(
                Convert.ToInt32(p["PartitionNumber"]),
                Classify(gptType, Convert.ToUInt16(p["MbrType"] ?? (ushort)0), letter, systemLetter),
                Convert.ToInt64(p["Offset"]),
                Convert.ToInt64(p["Size"]),
                letter,
                vol?.Label,
                vol?.FileSystem,
                vol?.Free,
                gptType,
                ParseGuid(p["Guid"] as string),
                used,
                p["IsSystem"] is bool sys && sys));
        }
        return list.OrderBy(p => p.Offset).ToList();
    }

    static PartitionRole Classify(Guid? gptType, ushort mbrType, char? letter, char systemLetter)
    {
        if (letter == systemLetter) return PartitionRole.Windows;
        if (gptType == GptEfi || mbrType == 0xEF) return PartitionRole.Efi;
        if (gptType == GptMsr) return PartitionRole.Msr;
        if (gptType == GptRecovery || mbrType == 0x27) return PartitionRole.Recovery;
        if (gptType == GptBasicData || mbrType is 0x07 or 0x0C) return PartitionRole.Data;
        return PartitionRole.Other;
    }

    static Guid? ParseGuid(string? s) => Guid.TryParse(s, out var g) ? g : null;

    static string BusName(ushort bus) => bus switch
    {
        7 => "USB", 11 => "SATA", 17 => "NVMe", 8 => "RAID", 10 => "SAS", 3 => "ATA",
        16 => "Storage Spaces", 14 or 15 => "Virtual", 12 => "SD", _ => "Disk",
    };

    // ------------------------------------------------------------ checks

    static ReadinessCheck CheckFirmware() => IsUefi()
        ? new("firmware", "UEFI firmware", CheckState.Ok)
        : new("firmware", "UEFI firmware", CheckState.Warning, "Legacy BIOS: restoring to a new disk is not supported");

    // Windows starts from its own disk. Otherwise (Windows installed with several
    // disks plugged in), removing the other disk stops Windows from starting and
    // a full backup would not start on its own: warning, only C: can be backed
    // up, "Repair startup…" on the home screen.
    static ReadinessCheck CheckStartDisk(List<DiskInfo> disks)
    {
        const string title = "Windows starts from its own disk";
        var win = disks.FirstOrDefault(d => d.HoldsWindows);
        var sys = disks.FirstOrDefault(d => d.Partitions.Any(p => p.IsSystem));
        if (win == null || sys == null)
            return new("startdisk", title, CheckState.Unknown, "Could not tell which disk Windows starts from");
        if (sys.Number == win.Number)
            return new("startdisk", title, CheckState.Ok);
        return new("startdisk", title, CheckState.Warning,
            $"Starts from Disk {sys.Number} ({sys.FriendlyName}): see above");
    }

    // Offline disk: Windows puts a clone (same identifier as another disk)
    // offline ("Collision"); FOG would stop too, two disks carrying the same
    // identifier
    static IEnumerable<ReadinessCheck> CheckOfflineDisks(List<DiskInfo> disks)
    {
        foreach (var d in disks.Where(d => d.IsOffline))
            yield return d.OfflineReason == 4
                ? new($"offline{d.Number}", $"Disk {d.Number} is offline", CheckState.Warning,
                    $"{d.FriendlyName} has the same identifier as another disk (a copy of it): Windows ignores it, "
                    + "and a backup or restore would stop. In Disk Management, right-click it and choose Online (Windows gives it a new identifier), or unplug it")
                : new($"offline{d.Number}", $"Disk {d.Number} is offline", CheckState.Warning,
                    $"{d.FriendlyName} is offline in Windows: its partitions are not read");
    }

    // fogx cannot read an encrypted Windows
    static ReadinessCheck CheckBitLocker()
    {
        const string title = "BitLocker off";
        try
        {
            var scope = new ManagementScope(@"root\CIMV2\Security\MicrosoftVolumeEncryption");
            using var s = new ManagementObjectSearcher(scope, new ObjectQuery(
                "SELECT * FROM Win32_EncryptableVolume"));
            var sys = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
            foreach (ManagementObject v in s.Get())
            {
                if (!string.Equals(v["DriveLetter"] as string, sys, StringComparison.OrdinalIgnoreCase)) continue;
                var outp = v.InvokeMethod("GetConversionStatus", null, null);
                var conv = Convert.ToUInt32(outp["ConversionStatus"]);
                return conv == 0
                    ? new("bitlocker", title, CheckState.Ok)
                    : new("bitlocker", title, CheckState.Failed, "Windows is encrypted: turn BitLocker off before backing up");
            }
            return new("bitlocker", title, CheckState.Ok);
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or COMException)
        {
            return new("bitlocker", title, CheckState.Unknown, "Needs administrator rights");
        }
    }

    // Fast startup: Windows leaves its disk "hibernated", FOS cannot read it
    static ReadinessCheck CheckFastStartup()
    {
        var v = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power",
            "HiberbootEnabled", 0);
        return v is int i && i != 0
            ? new("faststartup", "Fast startup off", CheckState.Warning, "Will be turned off before the backup")
            : new("faststartup", "Fast startup off", CheckState.Ok);
    }

    // Hibernation: hiberfil.sys (often tens of GB) has no place in a backup.
    // FogBackup turns it off for good on the "Restart now" click
    // (powercfg /hibernate off): Windows then deletes the file itself. FOS never
    // touches the disk. Hibernation stays off afterwards, by design.
    static ReadinessCheck CheckHibernation()
    {
        var on = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power",
            "HibernateEnabled", 0) is int v && v != 0;
        long? size = null;
        try
        {
            var f = new FileInfo(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "hiberfil.sys"));
            if (f.Exists) size = f.Length;
        }
        catch (Exception) { }
        if (!on && size == null)
            return new("hibernation", "Hibernation off", CheckState.Ok, "hiberfil.sys is not in the backup");
        var gb = size is long s ? (s / 1e9).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " GB" : null;
        return new("hibernation", "Hibernation off", CheckState.Warning,
            "Will be turned off for good before the backup" + (gb != null ? $": hiberfil.sys ({gb}) is not backed up" : ""));
    }

    // Ethernet link present; AppState.NetworkCheck also checks the FOG server's network
    static ReadinessCheck CheckNetworkCable()
    {
        // Same sorting of the cards as AppState (Windows' internal layers left out)
        var up = AppState.WiredNics().Any();
        return up
            ? new("cable", "Network cable connected", CheckState.Ok)
            : new("cable", "Network cable connected", CheckState.Failed, "Network start needs a wired connection");
    }

    // "IPV4 Network" firmware entry: needed to restart from the network
    static ReadinessCheck CheckNetworkBootEntry()
    {
        const string title = "Network start available (UEFI IPv4)";
        var entry = FindNetworkBootEntry(out var error);
        if (error != null) return new("netboot", title, CheckState.Unknown, error);
        return entry != null
            ? new("netboot", title, CheckState.Ok)
            : new("netboot", title, CheckState.Failed, "No IPv4 network entry in the firmware: enable UEFI network boot in the BIOS");
    }

    // "IPV4" or "IP4" as a whole word; never "IPV6" or "IP6" (0.6.5)
    static readonly System.Text.RegularExpressions.Regex Ipv4Entry =
        new(@"\bIPV?4\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // "PXE" as a whole word, without IPv6: the Surface's single entry ("PXE Network")
    static readonly System.Text.RegularExpressions.Regex PxeEntry =
        new(@"\bPXE\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static readonly System.Text.RegularExpressions.Regex Ipv6Entry =
        new(@"\bIPV?6\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // Identifier of the firmware's IPv4 entry, or null. bootMac: the adapter that
    // must start; when the firmware has one entry per adapter with the address in
    // its name ("Network Boot-IPV4: <MAC>"), that adapter's entry is taken.
    public static string? FindNetworkBootEntry(out string? error, string? bootMac = null)
    {
        var entries = ReadFirmwareEntries(out error);
        if (entries == null) return null;
        // The IPv4 network entry has "IPV4" or "IP4" in its description
        // ("Network Boot-IPV4: <MAC>" on an Acer, "IPV4 Network" on an HP,
        // "UEFI: PXE IP4 Intel(R) Ethernet..." on an ASUS).
        var ipv4 = entries.Where(e => e.Lines.Any(l => Ipv4Entry.IsMatch(l))).ToList();
        var hex = bootMac?.Replace(":", "").ToUpperInvariant();
        if (hex is { Length: 12 }
            && ipv4.FirstOrDefault(e => e.Lines.Any(l => HexOnly(l).Contains(hex))) is { Id: not null } mine)
            return mine.Id;
        if (ipv4.Count > 0) return ipv4[0].Id;
        // Surface: a single "PXE Network" entry, IPv4 or IPv6 depending on its UEFI
        // (turn "Enable IPv6 for PXE Network Boot" off: FOG uses IPv4)
        return entries.FirstOrDefault(e => e.Id != "{fwbootmgr}"
            && e.Lines.Any(l => PxeEntry.IsMatch(l)) && !e.Lines.Any(l => Ipv6Entry.IsMatch(l))).Id;
    }

    // Does the firmware have a network start entry with this adapter's
    // address? ("Network Boot-IPV4: <MAC>", "PXE IP4 ... <MAC>") Without an
    // entry of its own, a USB adapter does not start on the network (Surface).
    public static bool FirmwareHasEntryFor(string mac)
    {
        var hex = mac.Replace(":", "").Replace("-", "").ToUpperInvariant();
        var entries = ReadFirmwareEntries(out _);
        return hex.Length == 12 && entries != null
            && entries.Any(e => e.Id != "{fwbootmgr}" && e.Lines.Any(l => NetworkEntry.IsMatch(l))
                               && e.Lines.Any(l => HexOnly(l).Contains(hex)));
    }

    static string HexOnly(string line) =>
        new(line.ToUpperInvariant().Where(Uri.IsHexDigit).ToArray());

    // Network start entry (IPv4 or IPv6, PXE)
    static readonly System.Text.RegularExpressions.Regex NetworkEntry =
        new(@"(IPV?[46]|PXE|Network)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // Firmware boot order: a network entry placed before Windows Boot Manager
    // makes the PC try the network at every start. With the PXE filter of the
    // proxy, a PC without a task is no longer served there: it waits 30 s to
    // 1 min before going on to Windows. Nothing blocking.
    static ReadinessCheck CheckBootOrder()
    {
        const string title = "Windows first in the boot order";
        var entries = ReadFirmwareEntries(out var error);
        if (entries == null) return new("bootorder", title, CheckState.Unknown, error);
        var order = DisplayOrder(entries);
        var windows = order.IndexOf("{bootmgr}");
        var network = order.FindIndex(id => entries.FirstOrDefault(e => e.Id == id).Lines?.Any(l => NetworkEntry.IsMatch(l)) == true);
        if (windows < 0 || network < 0 || windows < network)
            return new("bootorder", title, CheckState.Ok);
        return new("bootorder", title, CheckState.Warning,
            "The network start comes before Windows: each start waits up to a minute for the network. "
            + "Put Windows Boot Manager first in the BIOS boot order (backups do not need the network first)");
    }

    // displayorder identifiers of the firmware boot manager: first "{…}"
    // value of the {fwbootmgr} block, then the lines that hold only an
    // identifier. The keys are translated: they are not read.
    static List<string> DisplayOrder(List<(string Id, List<string> Lines)> entries)
    {
        var fw = entries.FirstOrDefault(e => e.Id == "{fwbootmgr}");
        var order = new List<string>();
        if (fw.Lines == null) return order;
        foreach (var line in fw.Lines)
        {
            var brace = line.IndexOf('{');
            if (order.Count == 0)
            {
                if (brace > 0) order.Add(line[brace..].Trim());
                continue;
            }
            if (brace == 0) order.Add(line.Trim());
            else break;
        }
        return order;
    }

    // Blocks of "bcdedit /enum firmware": identifier {…} and the lines that
    // follow. One block: title, line of dashes, then "key value". The keys are
    // translated ("identifier" in English, "identificateur" in French,
    // "Bezeichner" in German): they are not relied upon. The first line after
    // the dashes always holds the identifier. null if bcdedit fails.
    static List<(string Id, List<string> Lines)>? ReadFirmwareEntries(out string? error)
    {
        error = null;
        try
        {
            var psi = new ProcessStartInfo("bcdedit.exe", "/enum firmware")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi)!;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            if (p.ExitCode != 0)
            {
                error = "Needs administrator rights";
                return null;
            }
            var entries = new List<(string Id, List<string> Lines)>();
            var afterDashes = false;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length > 0 && line.All(c => c == '-'))
                {
                    afterDashes = true;
                    continue;
                }
                if (afterDashes && line.Length > 0)
                {
                    afterDashes = false;
                    var brace = line.IndexOf('{');
                    entries.Add((brace >= 0 ? line[brace..].Trim() : "", []));
                    continue;
                }
                if (entries.Count > 0 && line.Length > 0) entries[^1].Lines.Add(line);
            }
            return entries;
        }
        catch (Exception e)
        {
            error = e.Message;
            return null;
        }
    }

    // ------------------------------------------------------------ network adapters

    // Adapters built into the PC (PCI bus) that identify it to FOG, plugged in
    // or not: Ethernet first, then Wi-Fi (0.12.4). USB adapters (dock,
    // dongle) are left out: they move from one PC to another, and cheap
    // adapters leave the factory with the same address; FOG would then mistake
    // one PC for another. Wi-Fi only identifies the PC (a Surface has no
    // built-in Ethernet), it never starts on the network.
    // Permanent (burned-in) address: Windows can randomise the Wi-Fi address
    // used on a network.
    public static IReadOnlyList<IdentityNic> BuiltInNics()
    {
        var list = new List<IdentityNic>();
        try
        {
            using var s = new ManagementObjectSearcher(new ManagementScope(@"root\StandardCimv2"), new ObjectQuery(
                "SELECT PermanentAddress, InterfaceDescription, PnPDeviceID, NdisPhysicalMedium FROM MSFT_NetAdapter WHERE HardwareInterface = TRUE"));
            foreach (ManagementObject o in s.Get())
            {
                var raw = (o["PermanentAddress"] as string ?? "").Replace("-", "").Replace(":", "");
                var pnp = o["PnPDeviceID"] as string ?? "";
                var name = o["InterfaceDescription"] as string ?? "";
                if (raw.Length != 12 || !pnp.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)) continue;
                var mac = string.Join(":", Enumerable.Range(0, 6).Select(i => raw.Substring(2 * i, 2))).ToLowerInvariant();
                // NdisPhysicalMedium: 9 = Wi-Fi, 14 = Ethernet (802.3), 0 = unspecified
                var medium = Convert.ToUInt32(o["NdisPhysicalMedium"] ?? 0u);
                var wifi = medium == 9 || IsWifiName(name);
                if (!wifi && medium is not (14 or 0)) continue;
                list.Add(new IdentityNic(mac, name, wifi));
            }
        }
        catch (ManagementException) { }
        catch (UnauthorizedAccessException) { }
        return list.OrderBy(n => n.IsWifi).ToList();
    }

    public static bool IsWifiName(string name) =>
        name.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) || name.Contains("Wireless", StringComparison.OrdinalIgnoreCase)
        || name.Contains("WLAN", StringComparison.OrdinalIgnoreCase) || name.Contains("802.11", StringComparison.OrdinalIgnoreCase);
}

// Built-in adapter that identifies the PC (lower-case MAC address, aa:bb:...)
public sealed record IdentityNic(string Mac, string Name, bool IsWifi);
