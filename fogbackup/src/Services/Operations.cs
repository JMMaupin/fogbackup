using System.Diagnostics;
using Microsoft.Win32;

namespace FogBackup.Services;

// Backup and restore: prepare FOG, schedule a one-time network boot, restart.
// No partition is touched by FogBackup: FOS (with fogx) is what reads or writes
// the disk after the restart.
public sealed class Operations(AppState state)
{
    public const string FogxArgs = "fogx=os";

    public sealed record Prepared(int HostId, string ImageName);

    // Host known from the first step: allows cancelling even after a failure along the way
    public int? HostId { get; private set; }
    // Image created by the backup being prepared (removed if cancelled before the capture)
    public int? ImageId { get; private set; }

    // Asks the user whether to cancel the task found on another server (dialog
    // set by MainWindow); when nobody can answer: no
    public static Func<TaskElsewhere, bool>? AskCancelElsewhere { get; set; }

    // Guard before any task (0.8.0): if this PC already has a task on another
    // server, both proxies would answer it and the first one would win. We offer
    // to cancel it there; otherwise nothing is prepared here.
    // macs: addresses of the target PC (by default, those of this PC)
    async Task EnsureNoTaskElsewhereAsync(IReadOnlyCollection<string>? macs = null)
    {
        var t = await state.FindTaskElsewhereAsync(macs);
        if (t == null) return;
        var what = t.Entry.Reason == "secure-boot-enrolment" ? "a Secure Boot step" : "a backup or restore";
        if (AskCancelElsewhere?.Invoke(t) != true)
            throw new FogApiException($"{t.Entry.Host} already has {what} waiting on the server {t.Profile.DisplayName}: cancel it there first");
        await AppState.CancelElsewhereAsync(t);
    }

    // This PC's addresses registered on its FOG host, before any task.
    // 1. The network start adapter (often a USB adapter) must belong to this host:
    //    the server recognises the PC by it at the network start. When another
    //    host has it (a lent adapter, or two adapters with the same address),
    //    the task would go to the other PC: refused, before preparing anything.
    // 2. Its built-in adapters, Ethernet (0.8.0) and Wi-Fi (0.12.4): the PC is
    //    still recognised without a cable, or plugged in through another adapter.
    //    An address another host already has is left; a failure blocks nothing.
    async Task RegisterMacsAsync(FogClient fog, FogHost host)
    {
        if (Demo.On) return;
        var mine = (await fog.HostMacsAsync(host.Id)).ToHashSet();
        if (state.BootMac is { } boot && !mine.Contains(boot))
        {
            if (await fog.FindHostByMacAsync(boot) is { } other && other.Id != host.Id)
                throw new FogApiException(
                    $"The network card used for the network start ({boot}) is registered to {other.Name} in FOG: "
                    + "use another card or adapter for this PC");
            await fog.AddHostMacAsync(host.Id, boot, "Network start card (FogBackup)");
            mine.Add(boot);
        }
        try
        {
            foreach (var nic in await Task.Run(SystemInspector.BuiltInNics))
            {
                if (mine.Contains(nic.Mac)) continue;
                if (await fog.FindHostByMacAsync(nic.Mac) != null) continue;
                await fog.AddHostMacAsync(host.Id, nic.Mac, $"{nic.Name} ({(nic.IsWifi ? "Wi-Fi, identity only" : "built-in")}, FogBackup)");
            }
        }
        catch (FogApiException) { }
    }

    // FOG host name: 15 characters at most, letters, digits, hyphens
    public static string FogHostName(string computerName)
    {
        var n = new string(computerName.ToLowerInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').ToArray());
        return n.Length > 15 ? n[..15] : n;
    }

    // "-os-": Windows + system partitions (fogx); "-osdata-": same with data
    // partitions (rare case); "-win-": C: only (native FOG)
    public static string NewImageName(string hostName, DateTime when, bool withSystem, bool withData = false) =>
        $"{hostName}-{(!withSystem ? "win" : withData ? "osdata" : "os")}-{when:yyyy-MM-dd-HHmm}";

    // Backup that also contains data partitions (fogx_data)
    public static bool HasData(FogImage image) => image.Name.Contains("-osdata-", StringComparison.OrdinalIgnoreCase);

    // Data partitions of a backup, as the description names them ("NVME (F:)"),
    // or "data partitions" if the description was changed
    public static string DataSummary(FogImage image)
    {
        const string start = "+ data: ", end = " (fogx)";
        var i = image.Description.IndexOf(start, StringComparison.Ordinal);
        var j = i < 0 ? -1 : image.Description.IndexOf(end, i, StringComparison.Ordinal);
        return j > i ? image.Description[(i + start.Length)..j] : "data partitions";
    }

    // Whole-disk image (Windows + system partitions) according to its FOG type,
    // not its name: images made by hand have other names
    public static bool IsSystemImage(FogImage image) => image.PartitionTypeId == FogClient.PartitionEverything;

    // Shrunk copy made on the server (fogx-shrink): derived from a backup, it is
    // not one more backup
    public static bool IsReducedCopy(FogImage image) => image.Name.EndsWith("-small", StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------ backup

    // data: data partitions added to this backup (rare; fogx finds them by their
    // GPT partition GUID)
    public async Task<Prepared> PrepareBackupAsync(string note, bool includeSystem,
        IReadOnlyList<Models.PartitionInfo> data, Action<string> step)
    {
        var fog = state.Fog ?? throw new InvalidOperationException("Not connected to FOG");
        var pc = state.Pc ?? throw new InvalidOperationException("PC not read");
        var mac = state.PrimaryMac ?? throw new FogApiException("No wired network card found");
        var disk = pc.WindowsDisk ?? throw new FogApiException("Windows disk not found");
        var winPart = disk.Partitions.First(p => p.Role == Models.PartitionRole.Windows);

        await EnsureNoTaskElsewhereAsync();
        var host = state.Host ?? await fog.FindHostByMacAsync(mac);
        var hostName = host?.Name ?? FogHostName(pc.ComputerName);
        if (!includeSystem) data = [];
        if (data.Any(p => p.PartitionGuid == null))
            throw new FogApiException("A data partition can only be added on a GPT disk");
        var imageName = NewImageName(hostName, DateTime.Now, includeSystem, data.Count > 0);
        var desc = (string.IsNullOrWhiteSpace(note) ? "" : note.Trim() + ". ")
                   + (!includeSystem ? $"Windows partition {winPart.Number} only"
                      : data.Count > 0 ? $"Windows + system partitions + data: {string.Join(", ", data.Select(p => p.DisplayName))} (fogx)"
                      : "Windows + system partitions (fogx), data excluded")
                   + $"; {pc.ComputerName}, {DateTime.Now:yyyy-MM-dd HH:mm}; disk {disk.Size / 1_000_000_000} GB {disk.PartitionStyle}";
        // fogx only for the whole image; "Partition N only" is FOG's native mode.
        // The host's other arguments (network boot profile…) are kept.
        var args = HostArgs.Set(HostArgs.ClearOneShot(host?.KernelArgs ?? ""), HostArgs.Fogx, includeSystem ? "os" : null);
        args = WithDiskId(WithPxeProfile(args, pc), pc);
        var partType = includeSystem ? FogClient.PartitionEverything : FogClient.PartitionOnlyType(winPart.Number);

        // 1. host
        host ??= await fog.CreateHostAsync(hostName, mac, null, args);
        HostId = host.Id;
        await RegisterMacsAsync(fog, host);
        step("registered");

        // 2. dated image, then the host points to it
        var image = await fog.CreateImageAsync(imageName, desc, state.Server.StorageGroupId, partType);
        ImageId = image.Id;
        await fog.UpdateHostAsync(host.Id, image.Id, args);
        step("image");

        // 3. capture task, then the requested data partitions (after the task:
        //    the FOG server's safeguard removes fogx_data from any host without a
        //    running task). On failure, the empty image created just before is removed.
        try
        {
            await fog.QueueTaskAsync(host.Id, FogClient.TaskCapture, $"FogBackup {imageName}");
            if (data.Count > 0)
                await SetAfterTaskAsync(host.Id, image.Id,
                    HostArgs.Set(args, HostArgs.Data, string.Join(',', data.Select(p => p.PartitionGuid!.Value.ToString("D")))));
        }
        catch (FogApiException)
        {
            try { await fog.DeleteImageAsync(image.Id); ImageId = null; } catch (FogApiException) { }
            throw;
        }
        step("task");

        // 4. Wait for the right boot file to be in service on the VM. Nothing is
        //    changed in Windows here: fast startup off and the one-time network
        //    boot are only set by the confirmation click (RestartToNetwork).
        //    Without that click, a Windows restart comes back to Windows.
        await WaitPxeProfileAsync(mac, HostArgs.Get(args, HostArgs.Pxe));

        return new Prepared(host.Id, imageName);
    }

    // ------------------------------------------------------------ restore (same PC)

    // restoreData: also restore the backup's data partitions (only for an
    // "-osdata-" backup, on explicit request)
    public async Task<Prepared> PrepareRestoreAsync(FogImage image, bool restoreData, Action<string> step)
    {
        var fog = state.Fog ?? throw new InvalidOperationException("Not connected to FOG");
        var host = state.Host ?? throw new FogApiException("This PC is not known to the FOG server");
        var pc = state.Pc ?? throw new InvalidOperationException("PC not read");
        var imageName = image.Name;
        await EnsureNoTaskElsewhereAsync();
        HostId = host.Id;
        await RegisterMacsAsync(fog, host);
        step("registered");
        var args = HostArgs.Set(HostArgs.ClearOneShot(host.KernelArgs), HostArgs.Fogx, IsSystemImage(image) ? "os" : null);
        args = WithDiskId(WithPxeProfile(args, pc), pc);
        await fog.UpdateHostAsync(host.Id, image.Id, args);
        step("image");
        await fog.QueueTaskAsync(host.Id, FogClient.TaskDeploy, $"FogBackup restore {imageName}");
        // After the task, like fogx_wipe: the FOG server's safeguard removes this
        // argument from any host without a running task
        if (restoreData && HasData(image))
            await SetAfterTaskAsync(host.Id, image.Id, HostArgs.Set(args, HostArgs.RestoreData, "1"));
        step("task");
        if ((state.BootMac ?? state.PrimaryMac) is { } bootMac)
            await WaitPxeProfileAsync(bootMac, HostArgs.Get(args, HostArgs.Pxe));
        // No network boot scheduled here: it is only set by the confirmation
        // click (RestartToNetwork). Without that click, a Windows restart
        // (update, wrong click) comes back to Windows and the restore does not
        // happen.
        return new Prepared(host.Id, imageName);
    }

    // ------------------------------------------------------------ restore of another PC

    public const string WipeArg = "fogx_wipe=1";

    // Prepares the restore of a PC that no longer starts or whose disk was
    // replaced: the host points to the image, wipe if requested, task queued. The
    // PC then boots from the network (F12): nothing is done here on this PC.
    public async Task PrepareRestoreOtherAsync(FogHost host, FogImage image, bool wipe, bool restoreData)
    {
        var fog = state.Fog ?? throw new InvalidOperationException("Not connected to FOG");
        // Network boot profile of the other PC kept as is (set when FogBackup
        // analysed it, on that PC)
        var args = HostArgs.Set(HostArgs.ClearOneShot(host.KernelArgs), HostArgs.Fogx, IsSystemImage(image) ? "os" : null);
        if (wipe && !IsSystemImage(image))
            throw new FogApiException("A Windows-only backup cannot rebuild a new disk: choose a backup with system partitions");
        await EnsureNoTaskElsewhereAsync(await fog.HostMacsAsync(host.Id));

        // Intended order: host image (FOG freezes it in the task), then task,
        // then only the wipe. The FOG server's safeguard (fogx-clear-wipe, every
        // minute) removes fogx_wipe from any host without a running task: set
        // before the task, it could be removed between the two calls.
        await fog.UpdateHostAsync(host.Id, image.Id, args);
        await fog.QueueTaskAsync(host.Id, FogClient.TaskDeploy, $"FogBackup restore {image.Name}");
        restoreData = restoreData && HasData(image);
        if (!wipe && !restoreData) return;
        if (wipe) args = HostArgs.Set(args, HostArgs.Wipe, "1");
        if (restoreData) args = HostArgs.Set(args, HostArgs.RestoreData, "1");
        await SetAfterTaskAsync(host.Id, image.Id, args);
    }

    // Sets one-shot arguments once the task is queued; on failure, the task is
    // cancelled (without them, it would not do what was requested: new disk not
    // wiped, data not restored)
    async Task SetAfterTaskAsync(int hostId, int imageId, string args)
    {
        var fog = state.Fog ?? throw new InvalidOperationException("Not connected to FOG");
        try
        {
            await fog.UpdateHostAsync(hostId, imageId, args);
        }
        catch (FogApiException)
        {
            await fog.CancelHostTaskAsync(hostId);
            throw;
        }
    }

    // fogx_wipe must never stay on a host without a running task: a later
    // network boot would wipe the disk again. Returns the cleaned hosts.
    public async Task<IReadOnlyList<string>> ClearStaleWipeAsync(IReadOnlyList<FogHost> hosts)
    {
        var fog = state.Fog ?? throw new InvalidOperationException("Not connected to FOG");
        var cleaned = new List<string>();
        var pending = hosts.Where(h => h.KernelArgs.Contains(WipeArg, StringComparison.Ordinal)).ToList();
        if (pending.Count == 0) return cleaned;
        var active = (await fog.ActiveTasksAsync()).Select(t => t.HostId).ToHashSet();
        foreach (var h in pending.Where(h => !active.Contains(h.Id)))
        {
            var args = string.Join(' ', h.KernelArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(a => a != WipeArg));
            await fog.UpdateHostAsync(h.Id, h.ImageId, args);
            cleaned.Add(h.Name);
        }
        return cleaned;
    }

    // ------------------------------------------------------------ Secure Boot

    // Have this PC trust FOG (Secure Boot on), once and for all.
    // The FOG task "Enroll Secure Boot" does not fit here: it boots FOS, whose
    // kernel is signed by the very key to be enrolled, and the firmware refuses
    // it ("Security Policy Violation", tested on 2026-12-01 on an HP ProDesk).
    // So FOG's menu is used instead: PC set to the signed chain, network boot,
    // entry "Enroll Secure Boot Key (MOK attended setup)", which opens the blue
    // MokManager screen with FOG's key (MOK.der) in memory. FOG then records
    // "mok-pending"; the user confirms afterwards in FogBackup.
    public async Task<int> PrepareTrustAsync(Action<string> step)
    {
        var fog = state.Fog ?? throw new InvalidOperationException("Not connected to FOG");
        var pc = state.Pc ?? throw new InvalidOperationException("PC not read");
        var mac = state.PrimaryMac ?? throw new FogApiException("No wired network card found");

        await EnsureNoTaskElsewhereAsync();
        var host = state.Host ?? await fog.FindHostByMacAsync(mac);
        var args = HostArgs.Set(host?.KernelArgs ?? "", HostArgs.Pxe, HostArgs.PxeSecureBoot);
        args = HostArgs.Set(HostArgs.ClearOneShot(args), HostArgs.MokPassword, null);
        host ??= await fog.CreateHostAsync(FogHostName(pc.ComputerName), mac, null, args);
        HostId = host.Id;
        await RegisterMacsAsync(fog, host);
        step("registered");
        // A pending task would run before the menu: there must be none
        if ((await fog.ActiveTasksAsync()).Any(t => t.HostId == host.Id))
            throw new FogApiException("A backup or restore is waiting for this PC: cancel it first (Home page)");
        await fog.UpdateHostAsync(host.Id, host.ImageId, args);
        step("image");

        await WaitPxeProfileAsync(state.BootMac ?? mac, HostArgs.PxeSecureBoot);
        step("task");
        DisableFastStartup();
        ScheduleNetworkBoot(state.BootMac);
        step("netboot");
        return host.Id;
    }

    // Windows disk designated to fogx by its identifier (it follows the disk
    // even if the SSDs are moved to other slots). Without a readable identifier,
    // the old value is removed rather than left wrong.
    static string WithDiskId(string args, Models.PcInfo pc) =>
        HostArgs.Set(args, HostArgs.Disk, pc.WindowsDisk?.DiskId);

    // Secure Boot on: network boot through the signed chain
    static string WithPxeProfile(string args, Models.PcInfo pc) =>
        pc.SecureBootOn ? HostArgs.Set(args, HostArgs.Pxe, HostArgs.PxeSecureBoot) : args;

    // Waits until the FOG server serves this PC the boot file of its profile
    // (fogx-pxe-sync, every 10 s) before restarting it from the network
    async Task WaitPxeProfileAsync(string mac, string? profile)
    {
        if (profile == null || state.Fog == null) return;
        var until = DateTime.Now.AddSeconds(45);
        while (true)
        {
            var list = await state.Fog.GetPxeProfilesAsync();
            if (list.Any(e => e.Mac == mac.ToLowerInvariant() && e.Profile == profile)) return;
            if (DateTime.Now > until)
                throw new FogApiException($"The FOG server did not switch this PC to the “{profile}” network start in time (fogx-pxe-sync on the FOG server)");
            await Task.Delay(2000);
        }
    }

    // ------------------------------------------------------------ cancel and restart

    // Cancels the pending task and the scheduled network boot. A backup
    // cancelled before the capture leaves an empty image: it is removed from FOG.
    // Returns the name of the removed image, or null.
    public async Task<string?> CancelAsync(int hostId)
    {
        var fog = state.Fog;
        var captureImage = ImageId;
        if (fog != null)
        {
            // Pending backup of this PC (cancelled from the Home screen): its image
            try
            {
                captureImage ??= (await fog.ActiveTasksAsync())
                    .FirstOrDefault(t => t.HostId == hostId && t.TypeId == FogClient.TaskCapture)?.ImageId;
            }
            catch (FogApiException) { }
            await fog.CancelHostTaskAsync(hostId);
        }
        Run("bcdedit.exe", "/deletevalue {fwbootmgr} bootsequence", ignoreExit: true);
        return fog != null && captureImage is int id and > 0 ? await DeleteIfEmptyAsync(fog, id) : null;
    }

    // Name of a backup created by FogBackup (see NewImageName); "-small"
    // reduced copies and hand-made images do not match it
    static readonly System.Text.RegularExpressions.Regex OwnImageName =
        new(@"-(os|osdata|win)-\d{4}-\d{2}-\d{2}-\d{4}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // Removes the image only if it stayed empty, all three conditions met:
    // FogBackup name, no bytes on the server, no capture finished or running.
    // When in doubt, the image stays (nothing is lost).
    async Task<string?> DeleteIfEmptyAsync(FogClient fog, int imageId)
    {
        try
        {
            var image = (await fog.ListImagesAsync()).FirstOrDefault(i => i.Id == imageId);
            if (image == null || image.ServerBytes > 0 || !OwnImageName.IsMatch(image.Name)) return null;
            var captures = (await fog.ImageTasksAsync(imageId)).Where(t => t.TypeId == FogClient.TaskCapture);
            if (captures.Any(t => t.StateId == FogTask.Complete || t.IsActive)) return null;
            await fog.DeleteImageAsync(imageId);
            if (ImageId == imageId) ImageId = null;
            return image.Name;
        }
        catch (FogApiException) { return null; }
    }

    public static void RestartNow()
    {
        if (Demo.On) return;   // demo mode: this PC is never restarted
        Run("shutdown.exe", "/r /t 0 /c \"FogBackup\"");
    }

    // Confirmation click, or task still pending (Windows restarted without going
    // through the network): schedule the one-time network boot and restart.
    // forBackup: hibernation turned off for good (Windows deletes hiberfil.sys,
    // which is therefore not in the image)
    public static void RestartToNetwork(bool forBackup = false, string? bootMac = null)
    {
        if (Demo.On) throw new InvalidOperationException("Demo mode: this PC is not restarted");
        DisableFastStartup();
        if (forBackup) DisableHibernation();
        ScheduleNetworkBoot(bootMac);
        RestartNow();
    }

    // A failure does not stop the backup: hiberfil.sys would be in it, nothing more
    static void DisableHibernation() => Run("powercfg.exe", "/hibernate off", ignoreExit: true);

    // ------------------------------------------------------------ Windows

    static void ScheduleNetworkBoot(string? bootMac = null)
    {
        if (Demo.On) return;
        var id = SystemInspector.FindNetworkBootEntry(out var error, bootMac)
                 ?? throw new FogApiException(error ?? "No IPv4 network entry in the firmware");
        Run("bcdedit.exe", $"/set {{fwbootmgr}} bootsequence {id}");
    }

    static void DisableFastStartup()
    {
        if (Demo.On) return;
        const string key = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power";
        if (Registry.GetValue(key, "HiberbootEnabled", 0) is int v && v != 0)
            Registry.SetValue(key, "HiberbootEnabled", 0, RegistryValueKind.DWord);
    }

    static void Run(string exe, string args, bool ignoreExit = false)
    {
        if (Demo.On) return;
        using var p = Process.Start(new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var err = p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd();
        p.WaitForExit(15000);
        if (!ignoreExit && p.ExitCode != 0)
            throw new FogApiException($"{exe} failed: {err.Trim()}");
    }
}
