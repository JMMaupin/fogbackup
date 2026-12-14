using System.IO;
using System.Management;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using FogBackup.Models;

namespace FogBackup.Services;

// Drive offered by "Copy to drive…". Refusal: why it does not fit (null: it
// fits), shown greyed out in the list.
public sealed record DriveTarget(char Letter, string Label, string FileSystem, long Free, long Size,
                                 string Disk, string Bus, string? Refusal)
{
    public string Root => $"{Letter}:\\";
    public string DisplayName => $"{(string.IsNullOrWhiteSpace(Label) ? "Drive" : Label.Trim())} ({Letter}:)";
    public string Folder => Path.Combine(Root, DriveCopy.FolderName);
}

public enum DriveCopyState { Running, Done, Failed, Cancelled }

// One copy to a drive: the chosen backup, plus its "-small" copy if the
// server has it (same PC, smaller disk). Followed in Activity and in the
// details window; kept in memory only (nothing written on the PC outside the
// chosen drive).
public sealed class DriveCopyJob
{
    public required string Name { get; init; }
    public required IReadOnlyList<int> ImageIds { get; init; }
    public required IReadOnlyList<string> Names { get; init; }
    public required ServerProfile Server { get; init; }
    public required DriveTarget Drive { get; init; }
    public DriveCopyState State { get; internal set; } = DriveCopyState.Running;
    public string Step { get; internal set; } = "Starting";
    public string Message { get; internal set; } = "";
    public long BytesTotal { get; internal set; }
    public long BytesCopied { get; internal set; }
    public long BytesChecked { get; internal set; }
    public DateTime Started { get; init; } = DateTime.Now;
    public DateTime? Finished { get; internal set; }
    public double BytesPerSecond { get; internal set; }
    internal CancellationTokenSource Cts { get; } = new();

    public bool IsRunning => State == DriveCopyState.Running;

    // Copy, then read back: each byte counts twice
    public int Percent => BytesTotal <= 0 ? 0 : (int)Math.Min(100, (BytesCopied + BytesChecked) * 100 / (2 * BytesTotal));

    public int? EtaSeconds => BytesPerSecond <= 0 || BytesTotal <= 0 ? null
        : (int)((2 * BytesTotal - BytesCopied - BytesChecked) / BytesPerSecond);

    public string Where => $"{Drive.DisplayName} · {DriveCopy.FolderName}\\{Name}";
}

// Copy error, with a message fit for the UI
public sealed class DriveCopyException(string message) : Exception(message);

// "Copy to drive…" (0.12.0): copies a backup from a FOG server to a USB SSD or
// another disk of the PC, to restore it without a server (FogBackup Rescue,
// started from the Medicat stick). The files come from fogx-export (HTTPS,
// access key of the server). On the drive:
//   FogBackups\<name>.partial\  during the copy (d1.fogx last: Rescue does
//                                not see an incomplete backup)
//   FogBackups\<name>\          once everything is copied and read back
//   fogbackup-copy.json         name, server, date, size and SHA-256 of each file
// Each file is hashed while it downloads, then read back from the drive
// without the Windows cache and compared. Nothing is ever overwritten; an
// interrupted copy goes on where it stopped (files already checked are kept).
public sealed class DriveCopy
{
    public const string FolderName = "FogBackups";
    const string ManifestName = "fogbackup-copy.json";
    const int Retries = 5;
    static readonly TimeSpan Stall = TimeSpan.FromSeconds(60);

    public DriveCopyJob? Current { get; private set; }
    // Copies finished since FogBackup started (Activity, "Recent")
    public List<DriveCopyJob> Recent { get; } = [];
    public bool Busy => Current is { IsRunning: true };

    public event Action? Changed;
    DateTime lastReport = DateTime.MinValue;

    // ------------------------------------------------------------ drives

    // Drives of the PC, with the reason for a refusal. WMI: call it off the UI thread.
    public static IReadOnlyList<DriveTarget> ListDrives()
    {
        if (Demo.On) return Demo.Drives();
        var list = new List<DriveTarget>();
        var seen = new HashSet<char>();
        var bitlocker = BitLockerLetters();
        foreach (var disk in SystemInspector.ReadDisks())
        {
            var windowsDisk = disk.HoldsWindows || disk.Partitions.Any(p => p.IsSystem);
            var ventoy = disk.Partitions.Any(p => string.Equals(p.Label?.Trim(), "VTOYEFI", StringComparison.OrdinalIgnoreCase));
            foreach (var p in disk.Partitions.Where(p => p.DriveLetter is char))
            {
                var letter = p.DriveLetter!.Value;
                seen.Add(letter);
                var fs = p.FileSystem ?? "";
                string? why =
                    windowsDisk ? "On the disk of Windows: a copy there is lost with that disk. Use a USB drive or another disk"
                    : ventoy ? "The Ventoy (Medicat) stick: the restore system cannot read backups on the stick it starts from"
                    : disk.BusType == "Storage Spaces" ? "Storage Spaces: FogBackup Rescue cannot read it"
                    : bitlocker.Contains(letter) ? "Encrypted with BitLocker: FogBackup Rescue cannot read it"
                    : FsRefusal(fs);
                var (free, size) = Space(letter, p);
                list.Add(new DriveTarget(letter, p.Label ?? "", fs, free, size, disk.FriendlyName, disk.BusType, why));
            }
        }
        // Letters outside a plain partition: dynamic disk, Storage Spaces volume…
        foreach (var d in DriveInfo.GetDrives())
        {
            var letter = char.ToUpperInvariant(d.Name[0]);
            if (seen.Contains(letter) || d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady) continue;
            list.Add(new DriveTarget(letter, SafeLabel(d), d.DriveFormat, d.AvailableFreeSpace, d.TotalSize, "", "",
                "Not a plain partition (dynamic disk or Storage Spaces): FogBackup Rescue cannot read it"));
        }
        return list.OrderBy(t => t.Refusal != null).ThenBy(t => t.Letter).ToList();
    }

    static string? FsRefusal(string fs) => fs.ToUpperInvariant() switch
    {
        "NTFS" or "EXFAT" => null,
        "FAT32" or "FAT" => "FAT32 cannot hold files over 4 GB: format the drive as exFAT or NTFS",
        "REFS" => "ReFS cannot be read by FogBackup Rescue: use NTFS or exFAT",
        "" => "No file system",
        _ => $"{fs} cannot be read by FogBackup Rescue: use NTFS or exFAT",
    };

    static (long Free, long Size) Space(char letter, PartitionInfo p)
    {
        try
        {
            var d = new DriveInfo(letter.ToString());
            if (d.IsReady) return (d.AvailableFreeSpace, d.TotalSize);
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }
        return (p.FreeBytes ?? 0, p.Size);
    }

    static string SafeLabel(DriveInfo d)
    {
        try { return d.VolumeLabel; } catch (IOException) { return ""; }
    }

    // Volumes encrypted with BitLocker (even while encryption runs); empty if
    // this edition of Windows has no BitLocker
    static HashSet<char> BitLockerLetters()
    {
        var set = new HashSet<char>();
        try
        {
            using var s = new ManagementObjectSearcher(@"root\CIMV2\Security\MicrosoftVolumeEncryption",
                "SELECT DriveLetter, ConversionStatus FROM Win32_EncryptableVolume");
            foreach (ManagementObject v in s.Get())
                if (v["DriveLetter"] is string l && l.Length > 0 && Convert.ToInt32(v["ConversionStatus"] ?? 0) != 0)
                    set.Add(char.ToUpperInvariant(l[0]));
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or COMException) { }
        return set;
    }

    // ------------------------------------------------------------ start

    // What the copy will need on the drive, before it starts (drive choice window)
    public static async Task<IReadOnlyList<ExportList>> PlanAsync(FogClient fog, IEnumerable<int> imageIds, CancellationToken ct = default)
    {
        var lists = new List<ExportList>();
        foreach (var id in imageIds)
        {
            var l = await fog.GetExportListAsync(id, ct);
            if (l.Files.Count == 0) throw new DriveCopyException($"The server has no files for {l.Name}");
            if (!l.Files.Any(f => f.Name == "d1.fogx") || !l.Files.Any(f => f.Name == "d1.partitions"))
                throw new DriveCopyException($"{l.Name} is not a FogBackup backup (no d1.fogx or d1.partitions): FogBackup Rescue could not restore it");
            lists.Add(l);
        }
        return lists;
    }

    // Room still to write on the drive (files already checked by an interrupted copy do not count)
    public static long BytesStillNeeded(DriveTarget d, IEnumerable<ExportList> lists) =>
        lists.Sum(l =>
        {
            var done = ReadManifest(Path.Combine(d.Folder, l.Name + ".partial"));
            return l.Files.Where(f => !(done.TryGetValue(f.Name, out var v) && v.Bytes == f.Bytes)).Sum(f => f.Bytes);
        });

    // Already on this drive? (final folder present)
    public static bool AlreadyThere(DriveTarget d, string name) => Directory.Exists(Path.Combine(d.Folder, name));

    // d1.fogx of each backup, read on the server (a few hundred bytes): it
    // identifies a capture (date, disk), whatever the name of the folder a copy
    // was put in
    public static async Task<IReadOnlyDictionary<int, byte[]>> MarkersAsync(FogClient fog, IEnumerable<ExportList> lists, CancellationToken ct = default)
    {
        var markers = new Dictionary<int, byte[]>();
        if (Demo.On) return markers;
        foreach (var l in lists)
        {
            using var resp = await fog.OpenExportFileAsync(l.ImageId, "d1.fogx", 0, ct);
            markers[l.ImageId] = await resp.Content.ReadAsByteArrayAsync(ct);
        }
        return markers;
    }

    // Depth of the search, the same as FogBackup Rescue (find -maxdepth 4
    // -name d1.fogx): a d1.fogx at the root or up to 3 folder levels down
    const int SearchDepth = 3;
    // Safety net: a data drive with a very deep tree is not walked entirely
    const int SearchMaxFolders = 20000;

    // Copies of these backups already on the drive, wherever they were put and
    // whatever their folder names, as FogBackup Rescue finds them: a folder with
    // the same d1.fogx as the server and every file of the backup at the right
    // size. Key: image id, value: folder of the copy. Read only; system folders,
    // links and unfinished copies (.partial) are skipped.
    public static IReadOnlyDictionary<int, string> FindCopies(DriveTarget d, IReadOnlyList<ExportList> lists,
                                                              IReadOnlyDictionary<int, byte[]> markers)
    {
        var found = new Dictionary<int, string>();
        if (Demo.On || markers.Count == 0) return found;
        var options = new System.IO.EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
            RecurseSubdirectories = false,
        };
        var level = new List<string> { d.Root };
        var seen = 0;
        for (var depth = 0; depth <= SearchDepth && level.Count > 0 && found.Count < lists.Count; depth++)
        {
            var next = new List<string>();
            foreach (var dir in level)
            {
                Match(dir);
                if (depth == SearchDepth || seen >= SearchMaxFolders) continue;
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir, "*", options))
                    {
                        var name = Path.GetFileName(sub);
                        if (name.StartsWith('$') || name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)) continue;
                        next.Add(sub);
                        if (++seen >= SearchMaxFolders) break;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            level = next;
        }
        return found;

        void Match(string dir)
        {
            var meta = Path.Combine(dir, "d1.fogx");
            FileInfo info;
            try
            {
                info = new FileInfo(meta);
                if (!info.Exists) return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            foreach (var l in lists)
            {
                if (found.ContainsKey(l.ImageId) || !markers.TryGetValue(l.ImageId, out var marker) || info.Length != marker.Length) continue;
                try
                {
                    if (!File.ReadAllBytes(meta).AsSpan().SequenceEqual(marker)) continue;
                    if (l.Files.All(f => new FileInfo(Path.Combine(dir, f.Name)) is { Exists: true } fi && fi.Length == f.Bytes))
                        found[l.ImageId] = dir;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }


    public DriveCopyJob Start(BackupEntry e, ServerProfile server, DriveTarget drive, IReadOnlyList<ExportList> lists)
    {
        if (Busy) throw new DriveCopyException("A copy to a drive is already running: one at a time");
        var job = new DriveCopyJob
        {
            Name = e.Name,
            ImageIds = lists.Select(l => l.ImageId).ToList(),
            Names = lists.Select(l => l.Name).ToList(),
            Server = server,
            Drive = drive,
            BytesTotal = lists.Sum(l => l.Bytes),
        };
        Current = job;
        KeepAwake(true);
        Report(force: true);
        _ = Task.Run(() => RunAsync(job, lists));
        return job;
    }

    // Guide screenshots: a copy shown as running, without copying anything
    internal void ShowForDemo(DriveCopyJob job)
    {
        Current = job;
        Report(force: true);
    }

    public void Cancel()
    {
        if (Current is { IsRunning: true } j) j.Cts.Cancel();
    }

    // ------------------------------------------------------------ copy

    async Task RunAsync(DriveCopyJob job, IReadOnlyList<ExportList> lists)
    {
        var ct = job.Cts.Token;
        try
        {
            using var fog = AppState.ClientFor(job.Server);
            foreach (var l in lists)
                await CopyBackupAsync(fog, job, l, ct);
            job.State = DriveCopyState.Done;
            job.Step = "Done";
            job.Message = lists.Count > 1
                ? $"{string.Join(" and ", job.Names)} copied to {job.Drive.DisplayName} and checked"
                : $"Copied to {job.Drive.DisplayName} and checked";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            job.State = DriveCopyState.Cancelled;
            job.Message = $"Cancelled. What was copied stays in {FolderName}\\{job.Name}.partial on {job.Drive.DisplayName} and is reused next time";
        }
        catch (Exception ex) when (ex is DriveCopyException or FogApiException or IOException or HttpRequestException
                                     or UnauthorizedAccessException or OperationCanceledException)
        {
            job.State = DriveCopyState.Failed;
            job.Message = ex switch
            {
                UnauthorizedAccessException => $"{job.Drive.DisplayName} refused the write: {ex.Message}",
                IOException => $"Could not write to {job.Drive.DisplayName} (drive removed or full?): {ex.Message}",
                _ => ex.Message,
            } + ". What was already checked is kept for a retry";
        }
        catch (Exception ex)
        {
            // Unexpected: the copy must never stay "running" while doing nothing
            job.State = DriveCopyState.Failed;
            job.Message = $"Unexpected error: {ex.Message}. What was already checked is kept for a retry";
        }
        finally
        {
            job.Finished = DateTime.Now;
            job.BytesPerSecond = 0;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                KeepAwake(false);
                Recent.Insert(0, job);
                if (Recent.Count > 10) Recent.RemoveAt(Recent.Count - 1);
                Report(force: true);
            });
        }
    }

    async Task CopyBackupAsync(FogClient fog, DriveCopyJob job, ExportList list, CancellationToken ct)
    {
        var final = Path.Combine(job.Drive.Folder, list.Name);
        var partial = final + ".partial";
        if (Directory.Exists(final))
            throw new DriveCopyException($"{FolderName}\\{list.Name} already exists on {job.Drive.DisplayName}: nothing is ever overwritten");
        Directory.CreateDirectory(partial);
        var done = ReadManifest(partial);
        var need = list.Files.Where(f => !(done.TryGetValue(f.Name, out var v) && v.Bytes == f.Bytes)).Sum(f => f.Bytes);
        var free = new DriveInfo(job.Drive.Letter.ToString()).AvailableFreeSpace;
        if (free < need + (64L << 20))
            throw new DriveCopyException($"Not enough room on {job.Drive.DisplayName}: {DiskBarGb(need)} needed, {DiskBarGb(free)} free");

        // d1.fogx last: without it, FogBackup Rescue ignores the folder
        foreach (var f in list.Files.OrderBy(f => f.Name.EndsWith(".fogx", StringComparison.Ordinal)).ThenBy(f => f.Name, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.Combine(partial, f.Name);
            if (done.TryGetValue(f.Name, out var v) && v.Bytes == f.Bytes && File.Exists(path) && new FileInfo(path).Length == f.Bytes)
            {
                job.BytesCopied += f.Bytes;
                job.BytesChecked += f.Bytes;
                Report();
                continue;
            }
            done.Remove(f.Name);
            var sum = await DownloadAsync(fog, job, list, f, path, ct);
            job.Step = $"Checking {f.Name} on {job.Drive.DisplayName}";
            Report(force: true);
            var check = await Task.Run(() => HashFromDisk(path, job, ct), ct);
            if (!CryptographicOperations.FixedTimeEquals(sum, check))
                throw new DriveCopyException($"{f.Name} reads back different from what was received: {job.Drive.DisplayName} may be faulty");
            done[f.Name] = (f.Bytes, Convert.ToHexString(sum).ToLowerInvariant());
            WriteManifest(partial, job, list, done, complete: false);
        }
        WriteManifest(partial, job, list, done, complete: true);
        Directory.Move(partial, final);
        job.Step = $"{list.Name} ready on {job.Drive.DisplayName}";
        Report(force: true);
    }

    static string DiskBarGb(long b) => FogBackup.Views.DiskBar.Gb(b);

    // Downloads one file, hashed on the fly. Network cut: resumes at the exact
    // byte (Range), 5 tries; a stream silent for 60 s counts as a cut.
    async Task<byte[]> DownloadAsync(FogClient fog, DriveCopyJob job, ExportList list, ExportFile f, string path, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[1 << 20];
        long pos = 0;
        var tries = 0;
        var startCopied = job.BytesCopied;
        await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.SequentialScan);
        while (pos < f.Bytes || f.Bytes == 0)
        {
            job.Step = $"Copying {f.Name}" + (list.Files.Count > 0 && job.Names.Count > 1 ? $" of {list.Name}" : "");
            Report(force: true);
            try
            {
                using var resp = await fog.OpenExportFileAsync(list.ImageId, f.Name, pos, ct);
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
                while (true)
                {
                    quiet.CancelAfter(Stall);
                    int n;
                    try { n = await stream.ReadAsync(buf, quiet.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new HttpRequestException($"no data for {Stall.TotalSeconds:0} seconds");
                    }
                    if (n == 0) break;
                    if (pos + n > f.Bytes)
                        throw new DriveCopyException($"{f.Name} grew on the server during the copy: is a backup being written?");
                    try { await fs.WriteAsync(buf.AsMemory(0, n), ct); }
                    catch (IOException e) { throw new DriveWriteException(e.Message); }
                    sha.AppendData(buf, 0, n);
                    pos += n;
                    job.BytesCopied = startCopied + pos;
                    Speed(job);
                    Report();
                }
                if (pos < f.Bytes) throw new HttpRequestException("the connection closed early");
                if (f.Bytes == 0) break;
            }
            catch (Exception e) when (e is HttpRequestException or IOException && e is not DriveWriteException && !ct.IsCancellationRequested)
            {
                if (++tries > Retries)
                    throw new DriveCopyException($"Lost the connection to {job.Server.DisplayName} {Retries} times during {f.Name} ({e.Message})");
                job.Step = $"Connection lost during {f.Name}, trying again ({tries}/{Retries})…";
                job.BytesPerSecond = 0;
                Report(force: true);
                await Task.Delay(TimeSpan.FromSeconds(5 * tries), ct);
            }
        }
        try { fs.Flush(flushToDisk: true); }
        catch (IOException e) { throw new DriveWriteException(e.Message); }
        return sha.GetHashAndReset();
    }

    sealed class DriveWriteException(string message) : IOException(message);

    // Reads the file back from the drive, without the Windows cache
    // (FILE_FLAG_NO_BUFFERING): it really is the disk that is read
    static byte[] HashFromDisk(string path, DriveCopyJob job, CancellationToken ct)
    {
        const int size = 4 << 20;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var raw = GC.AllocateArray<byte>(size + 4096, pinned: true);
        var addr = Marshal.UnsafeAddrOfPinnedArrayElement(raw, 0).ToInt64();
        var buf = raw.AsMemory((int)((4096 - addr % 4096) % 4096), size);
        Microsoft.Win32.SafeHandles.SafeFileHandle handle;
        try
        {
            handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, (FileOptions)0x20000000);
        }
        catch (IOException)
        {
            // Drive that refuses direct reads: ordinary read
            handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
        }
        using (handle)
        {
            long off = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var n = RandomAccess.Read(handle, buf.Span, off);
                if (n == 0) break;
                sha.AppendData(buf.Span[..n]);
                off += n;
                job.BytesChecked += n;
                if (n < size) break;
            }
        }
        return sha.GetHashAndReset();
    }

    static void Speed(DriveCopyJob job)
    {
        var secs = (DateTime.Now - job.Started).TotalSeconds;
        if (secs > 2) job.BytesPerSecond = (job.BytesCopied + job.BytesChecked) / secs;
    }

    // ------------------------------------------------------------ manifest

    // Files already checked in a folder (interrupted copy): name → (size, SHA-256)
    static Dictionary<string, (long Bytes, string Sha)> ReadManifest(string dir)
    {
        var map = new Dictionary<string, (long, string)>(StringComparer.Ordinal);
        try
        {
            var o = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, ManifestName)));
            foreach (var f in o?["files"]?.AsArray().OfType<JsonNode>() ?? [])
                if (f["name"]?.ToString() is { Length: > 0 } n && long.TryParse(f["bytes"]?.ToString(), out var b))
                    map[n] = (b, f["sha256"]?.ToString() ?? "");
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { }
        return map;
    }

    // Written only after each checked file; replaced in one go (temporary file)
    static void WriteManifest(string dir, DriveCopyJob job, ExportList list, Dictionary<string, (long Bytes, string Sha)> done, bool complete)
    {
        var o = new JsonObject
        {
            ["backup"] = list.Name,
            ["server"] = job.Server.DisplayName,
            ["fog_image_id"] = list.ImageId,
            ["copied"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            ["complete"] = complete,
            ["note"] = "Copied by FogBackup (Copy to drive). Restore it with FogBackup Rescue, without a FOG server.",
            ["files"] = new JsonArray(list.Files.Where(f => done.ContainsKey(f.Name)).Select(f => (JsonNode)new JsonObject
            {
                ["name"] = f.Name, ["bytes"] = f.Bytes, ["sha256"] = done[f.Name].Sha,
            }).ToArray()),
        };
        var tmp = Path.Combine(dir, ManifestName + ".tmp");
        File.WriteAllText(tmp, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, Path.Combine(dir, ManifestName), overwrite: true);
    }

    // ------------------------------------------------------------ progress

    // At most twice a second to the UI
    void Report(bool force = false)
    {
        var now = DateTime.Now;
        if (!force && now - lastReport < TimeSpan.FromMilliseconds(500)) return;
        lastReport = now;
        Application.Current?.Dispatcher.BeginInvoke(() => Changed?.Invoke());
    }

    // No PC sleep during the copy (the screen may turn off). The state belongs
    // to the thread that set it: always the UI thread.
    static void KeepAwake(bool on) =>
        SetThreadExecutionState(on ? EsContinuous | EsSystemRequired : EsContinuous);

    const uint EsContinuous = 0x80000000, EsSystemRequired = 0x00000001;

    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);
}
