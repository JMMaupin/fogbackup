using System.Diagnostics;
using System.IO;
using System.Management;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FogBackup.Models;

namespace FogBackup.Services;

// "Repair startup…" (0.11.7): Windows starts from the EFI partition of another
// disk (installed with several disks plugged in). The Windows disk is given
// its own boot partition:
//   1. room: an unused EFI partition on the Windows disk, otherwise free
//      space (at least 200 MB), otherwise C: shrunk by 300 MB;
//   2. a FAT32 EFI partition (unless one is reused);
//   3. bcdboot, then the boot manager of the CURRENT EFI partition copied
//      over it if its signature differs: bcdboot copies the one from
//      C:\Windows, sometimes signed by a Microsoft certificate the firmware
//      does not know yet (silently refused under Secure Boot, seen on a test
//      PC); the current partition's one is accepted, since the PC has just
//      started from it;
//   4. the firmware's "Windows Boot Manager" entry pointed at the new
//      partition, first in the boot order (bcdboot alone did not do it on
//      the test PC).
// The other disk's files stay in place: if anything fails, the PC starts as
// before. Deliberate exception to the rule "FogBackup never changes the disk":
// only on a click, after confirmation, with progress shown.
public static class StartupRepair
{
    public enum Way { Reuse, FreeSpace, ShrinkWindows }

    public sealed record Plan(
        DiskInfo WindowsDisk,
        DiskInfo SourceDisk,
        Way Way,
        int? ReusePartition,
        long SizeMb,
        char WindowsLetter);

    const long MiB = 1024 * 1024;
    const long NewSizeMb = 300;
    const long MinFreeMb = 200;

    // What will be done, or why it is not possible (refusal)
    public static Plan? MakePlan(PcInfo pc, out string? refusal)
    {
        refusal = null;
        if (pc.WindowsDisk is not { } win || pc.SystemDisk is not { } sys || sys.Number == win.Number)
        {
            refusal = "Windows already starts from its own disk.";
            return null;
        }
        if (pc.Firmware != "UEFI")
        {
            refusal = "This PC starts in legacy BIOS mode: Repair startup only works with UEFI.";
            return null;
        }
        if (win.PartitionStyle != "GPT")
        {
            refusal = "The Windows disk is not a GPT disk: Repair startup cannot add a startup partition to it.";
            return null;
        }
        if (pc.Checks.FirstOrDefault(c => c.Id == "bitlocker") is { State: CheckState.Failed })
        {
            refusal = "BitLocker is on: turn it off first, or Windows will ask for its recovery key at the next start.";
            return null;
        }
        var winPart = win.Partitions.FirstOrDefault(p => p.Role == PartitionRole.Windows);
        if (winPart?.DriveLetter is not char letter)
        {
            refusal = "The Windows partition was not found.";
            return null;
        }
        // 1. EFI partition already on the Windows disk, but unused
        if (win.Partitions.FirstOrDefault(p => p.Role == PartitionRole.Efi && !p.IsSystem) is { } stale)
            return new(win, sys, Way.Reuse, stale.Number, stale.Size / MiB, letter);
        // 2. Free space
        if (FreeGap(win) is { } gap && gap.Size >= MinFreeMb * MiB)
            return new(win, sys, Way.FreeSpace, null, Math.Min(NewSizeMb, gap.Size / MiB), letter);
        // 3. C: shrunk
        if ((winPart.FreeBytes ?? 0) < 2_000_000_000)
        {
            refusal = "C: has less than 2 GB free: free some space first.";
            return null;
        }
        return new(win, sys, Way.ShrinkWindows, null, NewSizeMb, letter);
    }

    // Steps shown (id, text)
    public static IReadOnlyList<(string Id, string Text)> StepsFor(Plan plan)
    {
        var d = plan.WindowsDisk.Number;
        return
        [
            ("space", plan.Way switch
            {
                Way.Reuse => $"Use the unused startup partition already on Disk {d} ({plan.SizeMb} MB)",
                Way.FreeSpace => $"Use {plan.SizeMb} MB of free space on Disk {d}",
                _ => $"Shrink {plan.WindowsLetter}: by {plan.SizeMb} MB to make room on Disk {d}",
            }),
            ("partition", plan.Way == Way.Reuse
                ? "Open the startup partition"
                : $"Create a {plan.SizeMb} MB startup partition on Disk {d}"),
            ("files", "Copy the Windows startup files, in the version this PC's firmware accepts"),
            ("firmware", $"Make the firmware start Windows from Disk {d}"),
        ];
    }

    public sealed class RepairException(string message) : Exception(message);

    // Runs the plan. done(id) after each step, info(text) for the detail.
    // Any error throws RepairException: what is already done stays (partition
    // created, files copied), but the PC starts as before as long as the
    // "firmware" step has not succeeded.
    public static void Run(Plan plan, Action<string> done, Action<string> info)
    {
        if (Demo.On)
        {
            // Demo mode: nothing changes on this PC
            foreach (var (id, _) in StepsFor(plan))
            {
                Thread.Sleep(900);
                done(id);
            }
            info("Demo mode: nothing was changed on this PC.");
            return;
        }
        var disk = plan.WindowsDisk.Number;
        char? letter = null;
        try
        {
            // 1. Room
            if (plan.Way == Way.ShrinkWindows)
            {
                info($"Shrinking {plan.WindowsLetter}:…");
                DiskPart($"select volume {plan.WindowsLetter}", $"shrink desired={plan.SizeMb} minimum={plan.SizeMb}");
                if (WaitFor(() => FreeGap(ReadDisk(disk)) is { } g && g.Size >= plan.SizeMb * MiB) == false)
                    throw new RepairException($"{plan.WindowsLetter}: was not shrunk: no free space appeared on Disk {disk}.");
            }
            done("space");

            // 2. Partition
            letter = FreeLetter();
            if (plan.Way == Way.Reuse)
            {
                info("Opening the startup partition…");
                DiskPart($"select disk {disk}", $"select partition {plan.ReusePartition}", $"assign letter={letter}");
            }
            else
            {
                var gap = FreeGap(ReadDisk(disk)) ?? throw new RepairException($"No free space found on Disk {disk}.");
                var size = Math.Min(plan.SizeMb, gap.Size / MiB);
                info($"Creating the startup partition ({size} MB)…");
                DiskPart($"select disk {disk}", $"create partition efi size={size} offset={gap.Offset / 1024}",
                    "format quick fs=fat32 label=System", $"assign letter={letter}");
            }
            var root = $"{letter}:\\";
            if (WaitFor(() => Directory.Exists(root)) == false)
                throw new RepairException("The startup partition could not be opened.");
            var fs = new DriveInfo(root).DriveFormat;
            if (!fs.StartsWith("FAT", StringComparison.OrdinalIgnoreCase))
                throw new RepairException($"The startup partition is {fs}, not FAT32: it was left as it is.");
            if (new DriveInfo(root).AvailableFreeSpace < 40 * MiB)
                throw new RepairException("The startup partition is almost full: it was left as it is.");
            done("partition");

            // 3. Boot files
            info("Copying the startup files…");
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Run("bcdboot.exe", $"\"{windows}\" /s {letter}: /f UEFI");
            var bootmgr = Path.Combine(root, @"EFI\Microsoft\Boot\bootmgfw.efi");
            var fallback = Path.Combine(root, @"EFI\Boot\bootx64.efi");
            if (!File.Exists(bootmgr) || !File.Exists(Path.Combine(root, @"EFI\Microsoft\Boot\BCD")))
                throw new RepairException("bcdboot did not create the startup files.");
            var current = CurrentBootManager()
                ?? throw new RepairException($"The current startup files on Disk {plan.SourceDisk.Number} could not be read, "
                                             + "so the version this PC's firmware accepts is unknown.");
            var currentIssuer = Issuer(current);
            if (currentIssuer == null)
                throw new RepairException("The current startup program is not signed.");
            if (currentIssuer != Issuer(bootmgr))
            {
                File.Copy(current, bootmgr, overwrite: true);
                File.Copy(current, fallback, overwrite: true);
                var want = Hash(current);
                if (Hash(bootmgr) != want || Hash(fallback) != want)
                    throw new RepairException("The startup program copy does not match the original.");
                info($"Startup program taken from Disk {plan.SourceDisk.Number} (signed by {Cn(currentIssuer)}), the one the firmware accepts.");
            }
            done("files");

            // 4. Firmware entry
            info("Updating the firmware start entry…");
            Run("bcdedit.exe", $"/set {{bootmgr}} device partition={letter}:");
            Run("bcdedit.exe", "/set {fwbootmgr} displayorder {bootmgr} /addfirst");
            var check = Output("bcdedit.exe", "/enum {bootmgr}");
            if (!check.Contains($"partition={letter}:", StringComparison.OrdinalIgnoreCase))
                throw new RepairException("The firmware start entry still points to the other disk.");
            done("firmware");
            info("Done. Restart the PC to finish.");
        }
        finally
        {
            // Temporary letter removed in every case
            if (letter is char l && Directory.Exists($"{l}:\\"))
                try { DiskPart($"select volume {l}", $"remove letter={l}"); } catch (RepairException) { }
        }
    }

    // ------------------------------------------------------------ disk

    // Largest free space on the disk, aligned on 1 MiB (1 MiB kept at the
    // start, 1 MiB at the end for the backup GPT)
    public static (long Offset, long Size)? FreeGap(DiskInfo d)
    {
        (long, long)? best = null;
        var cursor = MiB;
        foreach (var p in d.Partitions.OrderBy(p => p.Offset).Append(null))
        {
            var end = p?.Offset ?? d.Size - MiB;
            var size = end - cursor;
            if (size > 0 && (best == null || size > best.Value.Item2)) best = (cursor, size);
            if (p != null) cursor = Math.Max(cursor, (p.Offset + p.Size + MiB - 1) / MiB * MiB);
        }
        return best;
    }

    static DiskInfo ReadDisk(int number) =>
        SystemInspector.ReadDisks().FirstOrDefault(d => d.Number == number)
        ?? throw new RepairException($"Disk {number} is no longer found.");

    // The storage service sometimes takes a few seconds to see a change
    static bool WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 10; i++)
        {
            if (condition()) return true;
            Thread.Sleep(1000);
        }
        return false;
    }

    static char FreeLetter()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        for (var c = 'S'; c <= 'Z'; c++)
            if (!used.Contains(c)) return c;
        for (var c = 'R'; c >= 'G'; c--)
            if (!used.Contains(c)) return c;
        throw new RepairException("No free drive letter for the startup partition.");
    }

    // Boot manager of the current EFI partition (the one Windows started
    // from), read through its volume path: it has no letter
    static string? CurrentBootManager()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                "SELECT AccessPaths FROM MSFT_Partition WHERE IsSystem = TRUE");
            foreach (ManagementObject p in s.Get())
                foreach (var path in p["AccessPaths"] as string[] ?? [])
                {
                    if (!path.StartsWith(@"\\?\Volume", StringComparison.OrdinalIgnoreCase)) continue;
                    var file = Path.Combine(path, @"EFI\Microsoft\Boot\bootmgfw.efi");
                    if (File.Exists(file)) return file;
                }
        }
        catch (Exception e) when (e is ManagementException or IOException or UnauthorizedAccessException) { }
        return null;
    }

    static string? Issuer(string file)
    {
        try
        {
#pragma warning disable SYSLIB0057
            return X509Certificate.CreateFromSignedFile(file).Issuer;
#pragma warning restore SYSLIB0057
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static string Cn(string dn) =>
        dn.Split(',').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("CN="))?[3..] ?? dn;

    static string Hash(string file)
    {
        using var f = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(f));
    }

    // ------------------------------------------------------------ tools

    static void DiskPart(params string[] lines)
    {
        var script = Path.Combine(Path.GetTempPath(), $"fogbackup-repair-{Environment.ProcessId}.txt");
        File.WriteAllLines(script, lines);
        try
        {
            var (code, output) = Exec("diskpart.exe", $"/s \"{script}\"", 120);
            if (code != 0)
                throw new RepairException("diskpart failed: " + LastLines(output));
        }
        finally
        {
            try { File.Delete(script); } catch (IOException) { }
        }
    }

    static void Run(string exe, string args)
    {
        var (code, output) = Exec(exe, args, 60);
        if (code != 0) throw new RepairException($"{exe} failed: {LastLines(output)}");
    }

    static string Output(string exe, string args) => Exec(exe, args, 30).Output;

    static (int Code, string Output) Exec(string exe, string args, int seconds)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        }) ?? throw new RepairException($"{exe} could not be started.");
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(seconds * 1000))
        {
            try { p.Kill(); } catch (InvalidOperationException) { }
            throw new RepairException($"{exe} did not finish in time.");
        }
        return (p.ExitCode, output + err.Result);
    }

    static string LastLines(string text) =>
        string.Join(" ", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(3));
}
