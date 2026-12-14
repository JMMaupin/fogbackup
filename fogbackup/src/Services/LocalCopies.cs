using System.IO;

namespace FogBackup.Services;

// Copies of the backups on the drives of this PC (0.12.2), for the "Local"
// column of the Backups screen. Found the way FogBackup Rescue finds them: a
// d1.fogx at the root of a drive or up to 3 folder levels down, with
// d1.partitions and the image of every included partition, whatever the
// folder names. Tied to a backup by their d1.fogx, identical byte for byte to
// the server's (it dates the capture).
//
// Disks and network only when needed: one search when the Backups screen
// opens, on Refresh and at the end of a copy to a drive; never in the
// background. The d1.fogx of a backup is asked from the server only when a
// local copy looks like it (same folder or manifest name, or a capture within
// 12 hours), then kept in memory: a backup never changes.
public sealed class LocalCopies
{
    // A folder that holds a complete backup
    sealed record Candidate(string Folder, byte[] Marker, DateTime? Captured, string? ManifestName);

    readonly AppState state;
    // d1.fogx read on the servers: (server address, image id, name) → content
    readonly Dictionary<(string, int, string), byte[]> markers = [];
    Dictionary<string, List<string>> found = new(StringComparer.OrdinalIgnoreCase);
    int version;
    bool scanning, again;

    public LocalCopies(AppState state)
    {
        this.state = state;
        // Copy to a drive finished: the column shows it at once
        var wasBusy = false;
        state.DriveCopy.Changed += () =>
        {
            var busy = state.DriveCopy.Busy;
            if (wasBusy && !busy && Scanned) Scan();
            wasBusy = busy;
        };
    }

    public event Action? Changed;

    // Changes with every result: render key of the Backups screen
    public int Version => version;
    public bool Scanning => scanning;
    public bool Scanned { get; private set; }

    // Folders of the copies of a backup on this PC (empty: none)
    public IReadOnlyList<string> Of(string backupName) =>
        found.TryGetValue(backupName, out var l) ? l : [];

    // Starts a search (one at a time; a request during a search starts another
    // one at its end, on the backups known by then)
    public async void Scan()
    {
        if (scanning) { again = true; return; }
        scanning = true;
        Changed?.Invoke();
        try
        {
            do
            {
                again = false;
                var entries = state.Catalog.Entries.ToList();
                var result = Demo.On ? Demo.LocalCopies(entries) : await FindAsync(entries);
                found = result;
                Scanned = true;
                version++;
            } while (again);
        }
        finally
        {
            scanning = false;
            Changed?.Invoke();
        }
    }

    async Task<Dictionary<string, List<string>>> FindAsync(IReadOnlyList<BackupEntry> entries)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var candidates = await Task.Run(SearchDrives);
        foreach (var c in candidates)
        {
            // Backups to compare, the most likely first: folder or manifest
            // name, then a capture within 12 hours
            var name = Path.GetFileName(c.Folder);
            var likely = entries
                .Where(e => e.StoredSomewhere)
                .Select(e => (e, score: e.Name.Equals(c.ManifestName, StringComparison.OrdinalIgnoreCase) ? 0
                                       : e.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ? 1
                                       : c.Captured is { } t && e.Created is { } d && Math.Abs((t - d).TotalHours) < 12 ? 2 : 3))
                .Where(x => x.score < 3)
                .OrderBy(x => x.score).ThenByDescending(x => x.e.Created)
                .Select(x => x.e);
            foreach (var e in likely)
            {
                var marker = await MarkerAsync(e);
                if (marker == null || !marker.AsSpan().SequenceEqual(c.Marker)) continue;
                if (!result.TryGetValue(e.Name, out var list)) result[e.Name] = list = [];
                list.Add(c.Folder);
                break;
            }
        }
        foreach (var l in result.Values) l.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    // d1.fogx of a backup, read on a reachable server that has it and serves
    // fogx-export; null when none can provide it
    async Task<byte[]?> MarkerAsync(BackupEntry e)
    {
        foreach (var s in state.Catalog.Servers.Where(s => s.Online && s.HasExportService))
        {
            if (e.On(s.Profile) is not { State: Presence.Stored, Image: { } img }) continue;
            var key = (s.Profile.Url, img.Id, e.Name);
            if (markers.TryGetValue(key, out var known)) return known;
            try
            {
                using var fog = AppState.ClientFor(s.Profile);
                using var resp = await fog.OpenExportFileAsync(img.Id, "d1.fogx", 0, CancellationToken.None);
                var bytes = await resp.Content.ReadAsByteArrayAsync();
                markers[key] = bytes;
                return bytes;
            }
            catch (Exception ex) when (ex is FogApiException or System.Net.Http.HttpRequestException or TaskCanceledException or IOException) { }
        }
        return null;
    }

    // ------------------------------------------------------------ drives

    // Same depth as FogBackup Rescue (find -maxdepth 4 -name d1.fogx)
    const int SearchDepth = 3;
    // Safety net per drive: a data disk with a very deep tree is not walked entirely
    const int SearchMaxFolders = 20000;

    static List<Candidate> SearchDrives()
    {
        var list = new List<Candidate>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady) continue;
            }
            catch (IOException) { continue; }
            SearchDrive(drive.RootDirectory.FullName, list);
        }
        return list;
    }

    static void SearchDrive(string root, List<Candidate> list)
    {
        var options = new System.IO.EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
            RecurseSubdirectories = false,
        };
        var level = new List<string> { root };
        var seen = 0;
        for (var depth = 0; depth <= SearchDepth && level.Count > 0; depth++)
        {
            var next = new List<string>();
            foreach (var dir in level)
            {
                if (Read(dir) is { } c) list.Add(c);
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
    }

    // A complete backup in this folder? Same rule as FogBackup Rescue: d1.fogx,
    // d1.partitions and d1p<N>.img for every included partition
    static Candidate? Read(string dir)
    {
        try
        {
            var meta = Path.Combine(dir, "d1.fogx");
            if (!File.Exists(meta) || !File.Exists(Path.Combine(dir, "d1.partitions"))) return null;
            var info = new FileInfo(meta);
            if (info.Length > 65536) return null;
            var bytes = File.ReadAllBytes(meta);
            var values = System.Text.Encoding.UTF8.GetString(bytes).Split('\n')
                .Select(l => l.Trim().Split('=', 2)).Where(p => p.Length == 2)
                .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1]);
            var included = values.GetValueOrDefault("included", "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (included.Length == 0 || included.Any(n => !File.Exists(Path.Combine(dir, $"d1p{n}.img")))) return null;
            DateTime? captured = DateTime.TryParse(values.GetValueOrDefault("captured"), System.Globalization.CultureInfo.InvariantCulture,
                                                   System.Globalization.DateTimeStyles.None, out var t) ? t : null;
            return new Candidate(dir, bytes, captured, ManifestName(dir));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // Name of the backup from fogbackup-copy.json (copy made by FogBackup)
    static string? ManifestName(string dir)
    {
        try
        {
            var file = Path.Combine(dir, "fogbackup-copy.json");
            if (!File.Exists(file)) return null;
            return System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))?["backup"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
