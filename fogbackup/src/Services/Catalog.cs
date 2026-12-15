using System.Net;
using System.Net.Sockets;

namespace FogBackup.Services;

// State of a backup on a server (columns of Backups, dots of PCs)
public enum Presence { Stored, Missing, Copying, CopyFailed, InTrash, MovingToTrash, PuttingBack, Offline, Capturing }

// What a server knows about a backup
public sealed record ServerCell(ServerProfile Server, Presence State, FogImage? Image, CopyStatus? Copy, TrashItem? Trash)
{
    public string Label => State switch
    {
        Presence.Stored => "Stored",
        Presence.Missing => "Not on this server",
        Presence.Copying => Copy is { State: "running" } ? "Copying" : "Copy waiting",
        Presence.CopyFailed => "Copy failed",
        Presence.InTrash => "In trash",
        Presence.MovingToTrash => "Moving to trash…",
        Presence.PuttingBack => "Putting back…",
        Presence.Capturing => "Backing up…",
        _ => "Offline",
    };
}

// A PC, all servers together: recognised by its primary MAC address (0.11.2),
// not by its name. The same PC can carry a different name on each server
// (record created by hand on one, by FogBackup on the other).
public sealed class PcIdentity
{
    public required string Key { get; init; }          // MAC, or "name:<name>" for a record without a MAC
    public string Mac { get; init; } = "";
    public List<(ServerData Server, FogHost Host)> Hosts { get; } = [];
    public string Name { get; set; } = "";              // name on the selected server, otherwise the first one

    public IReadOnlyList<string> Names =>
        Hosts.Select(h => h.Host.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    // Other names that prefix its backups without being a host record name:
    // for this PC, its Windows name (same rule as the Restore screen, 0.11.5)
    public List<string> Aliases { get; } = [];

    public string? NameOn(ServerProfile p) => Hosts.FirstOrDefault(h => h.Server.Profile == p).Host?.Name;

    // "office-pc on Office · desk-pc on Travel" when the names differ
    public string? OtherNames => Names.Count < 2 ? null
        : string.Join(" · ", Hosts.Where(h => !h.Host.Name.Equals(Name, StringComparison.OrdinalIgnoreCase))
                                  .Select(h => $"{h.Host.Name} on {h.Server.Profile.DisplayName}"));
}

// A backup, all servers together (same image name = same backup: a copy keeps
// the name of the original)
public sealed class BackupEntry
{
    public required string Name { get; init; }
    public PcIdentity? Owner { get; set; }
    public string Pc => Owner?.Name ?? "";
    public string PcKey => Owner?.Key ?? "";
    public DateTime? Created { get; set; }
    public long Size { get; set; }
    public string Description { get; set; } = "";
    public FogImage? Image { get; set; }              // a live record, for the type
    public int PartitionTypeId { get; set; }
    public bool IsThisPc { get; set; }
    public List<ServerCell> Cells { get; } = [];

    public ServerCell? On(ServerProfile p) => Cells.FirstOrDefault(c => c.Server == p);
    public bool StoredSomewhere => Cells.Any(c => c.State == Presence.Stored);

    // User's note: start of the description, before the first full stop
    public string Note
    {
        get
        {
            var d = Description.StartsWith("Copied from ", StringComparison.Ordinal) && Description.IndexOf(". ", StringComparison.Ordinal) is var k and > 0
                ? Description[(k + 2)..] : Description;
            var i = d.IndexOf(". ", StringComparison.Ordinal);
            return i > 0 && !d.StartsWith("Windows", StringComparison.Ordinal) && !d.StartsWith("Shrunk", StringComparison.Ordinal)
                ? d[..i] : "";
        }
    }

    public string Kind =>
        Name.EndsWith("-small", StringComparison.OrdinalIgnoreCase) ? "Smaller disk"
        : Name.Contains("-osdata-", StringComparison.OrdinalIgnoreCase) ? "Windows + boot + data"
        : Name.Contains("-win-", StringComparison.OrdinalIgnoreCase) ? "Windows only"
        : PartitionTypeId == FogClient.PartitionEverything ? "Windows + boot" : "Other";
}

// What a server of the settings publishes, read by the catalog
public sealed class ServerData(ServerProfile profile)
{
    public ServerProfile Profile { get; } = profile;
    public bool Online { get; set; }
    public string Error { get; set; } = "Not checked yet";
    public IReadOnlyList<FogImage> Images { get; set; } = [];          // copies included, requests left out
    public IReadOnlyList<FogHost> Hosts { get; set; } = [];
    public IReadOnlyList<FogTask> Active { get; set; } = [];
    public IReadOnlyList<FogTask> Tasks { get; set; } = [];            // history
    public Dictionary<int, CopyStatus?> Copies { get; set; } = [];
    public TrashStatus Trash { get; set; } = TrashStatus.None;
    public IReadOnlyList<FogEvent> Events { get; set; } = [];
    public bool HasCopyService { get; set; }
    public bool HasExportService { get; set; }      // fogx-export: Copy to drive (0.12.0)
    public DateTime FullAt { get; set; } = DateTime.MinValue;

    public const string NoKey = "No access key";
    // Why this server is not read: no key on this PC, or unreachable
    public string Why => Error == NoKey ? "no access key on this PC" : "unreachable";
    public string Short => Error == NoKey ? "no key" : "offline";
}

// View of all backups on all servers (0.11.0): Backups, PCs, Activity, Trash
// and the details window share it. Read again every 4 s while one of those
// screens is open, every 60 s otherwise (Activity badge). Each server is read
// in parallel; an unreachable server blocks nothing.
public sealed class Catalog : IDisposable
{
    readonly AppState state;
    readonly Dictionary<ServerProfile, FogClient> clients = [];
    Settings? clientsFor;
    int watchers;
    CancellationTokenSource? loop;
    bool loading;

    // Operations started here, waiting for their effect on the server (record
    // deleted, not yet in the trash; put back requested)
    readonly Dictionary<(ServerProfile, string), (Presence State, DateTime Since)> pending = [];
    // Requests to fogx-trash whose outcome is awaited: (server, record id) → text
    readonly Dictionary<(ServerProfile, int), (string What, string Name)> requests = [];

    public IReadOnlyList<ServerData> Servers { get; private set; } = [];
    public IReadOnlyList<BackupEntry> Entries { get; private set; } = [];
    public IReadOnlyList<PcIdentity> Pcs { get; private set; } = [];
    public DateTime LoadedAt { get; private set; } = DateTime.MinValue;

    public event Action? Changed;
    // Outcome message of an action (text, success) for the status line of the screens
    public event Action<string, bool>? Notice;

    public Catalog(AppState state) => this.state = state;

    // ------------------------------------------------------------ reading

    public void Start()
    {
        if (loop != null) return;
        loop = new CancellationTokenSource();
        _ = LoopAsync(loop.Token);
    }

    // A screen that shows the catalog: fast reading while it is open
    public IDisposable Watch()
    {
        watchers++;
        Start();
        _ = RefreshAsync(full: DateTime.Now - LoadedAt > TimeSpan.FromSeconds(20));
        return new Unwatch(this);
    }

    sealed class Unwatch(Catalog c) : IDisposable
    {
        bool done;
        public void Dispose()
        {
            if (done) return;
            done = true;
            c.watchers--;
        }
    }

    async Task LoopAsync(CancellationToken ct)
    {
        var tick = 0;
        while (!ct.IsCancellationRequested)
        {
            if (watchers > 0 || tick % 15 == 0)
                await RefreshAsync(full: watchers == 0 || tick % 5 == 0);
            tick++;
            try { await Task.Delay(4000, ct); } catch (TaskCanceledException) { return; }
        }
    }

    FogClient Client(ServerProfile p)
    {
        if (clientsFor != state.Settings)
        {
            foreach (var c in clients.Values) c.Dispose();
            clients.Clear();
            clientsFor = state.Settings;
        }
        if (!clients.TryGetValue(p, out var fog))
            clients[p] = fog = AppState.ClientFor(p);
        return fog;
    }

    // full: also the hosts, the task history, the events
    public async Task RefreshAsync(bool full = true)
    {
        if (loading) return;
        loading = true;
        try
        {
            var profiles = state.Settings.Servers.ToList();
            var old = Servers;
            var data = await Task.WhenAll(profiles.Select(p =>
            {
                var prev = old.FirstOrDefault(s => s.Profile == p);
                return LoadServerAsync(p, prev, full || prev == null || DateTime.Now - prev.FullAt > TimeSpan.FromSeconds(30));
            }));
            Servers = data;
            Entries = Merge(data);
            LoadedAt = DateTime.Now;
            CheckRequests();
            Changed?.Invoke();
        }
        finally
        {
            loading = false;
        }
    }

    async Task<ServerData> LoadServerAsync(ServerProfile p, ServerData? prev, bool full)
    {
        var d = new ServerData(p);
        if (prev != null && !full)
        {
            d.Hosts = prev.Hosts;
            d.Tasks = prev.Tasks;
            d.Events = prev.Events;
            d.HasCopyService = prev.HasCopyService;
            d.HasExportService = prev.HasExportService;
            d.FullAt = prev.FullAt;
        }
        if (!Demo.On && (!p.HasToken || !p.HasRootCa))
        {
            d.Error = ServerData.NoKey;
            return d;
        }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var fog = Client(p);
            var images = fog.ListImagesAsync(cts.Token, withCopies: true);
            var active = fog.ActiveTasksAsync(cts.Token);
            var trash = fog.GetTrashAsync(cts.Token);
            d.Images = await images;
            d.Active = await active;
            d.Trash = await trash;
            foreach (var c in d.Images.Where(i => i.IsInCopy))
                d.Copies[c.Id] = await fog.GetCopyStatusAsync(c.Id, cts.Token);
            if (full)
            {
                var hosts = fog.ListHostsAsync(cts.Token);
                var tasks = fog.ListTasksAsync(cts.Token);
                var events = fog.GetEventsAsync(cts.Token);
                var service = fog.HasCopyServiceAsync(cts.Token);
                var export = fog.HasExportServiceAsync(cts.Token);
                d.Hosts = await hosts;
                d.Tasks = await tasks;
                d.Events = await events;
                d.HasCopyService = await service;
                d.HasExportService = await export;
                d.FullAt = DateTime.Now;
            }
            d.Online = true;
            d.Error = "";
        }
        catch (Exception e) when (e is FogApiException or System.Net.Http.HttpRequestException or TaskCanceledException
                                    or InvalidOperationException or UriFormatException
                                    or System.Security.Cryptography.CryptographicException)
        {
            d.Online = false;
            d.Error = e is TaskCanceledException ? "The server did not answer in time" : e.Message;
        }
        return d;
    }

    // ------------------------------------------------------------ merge

    IReadOnlyList<BackupEntry> Merge(IReadOnlyList<ServerData> data)
    {
        var byName = new Dictionary<string, BackupEntry>(StringComparer.OrdinalIgnoreCase);
        BackupEntry Get(string name) => byName.TryGetValue(name, out var e) ? e : byName[name] = new BackupEntry { Name = name };

        foreach (var s in data)
        {
            foreach (var img in s.Images)
            {
                var e = Get(img.Name);
                // The record of a finished backup wins over that of a copy in progress
                if (e.Image == null || e.Image.IsInCopy && !img.IsInCopy)
                {
                    e.Image = img;
                    e.Created = img.Created;
                    e.PartitionTypeId = img.PartitionTypeId;
                    e.Description = img.IsInCopy ? img.Description.Split('\n', 2).ElementAtOrDefault(1) ?? "" : img.Description;
                }
                if (!img.IsInCopy) e.Size = Math.Max(e.Size, img.ServerBytes);
            }
            foreach (var t in s.Trash.Items)
            {
                var e = Get(t.Name);
                if (e.Image == null && e.Created == null)
                {
                    e.Created = t.Created;
                    e.Description = t.Description;
                    e.PartitionTypeId = t.PartitionTypeId;
                }
                if (e.Size == 0) e.Size = t.Size;
            }
        }

        // PC: one host record per server, grouped by MAC address
        var pcs = new Dictionary<string, PcIdentity>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in data)
            foreach (var h in s.Hosts)
            {
                var key = h.Mac.Length > 0 ? h.Mac : "name:" + h.Name.ToLowerInvariant();
                if (!pcs.TryGetValue(key, out var pc))
                    pcs[key] = pc = new PcIdentity { Key = key, Mac = h.Mac };
                pc.Hosts.Add((s, h));
            }
        foreach (var pc in pcs.Values)
            pc.Name = pc.NameOn(state.Server) ?? pc.Hosts[0].Host.Name;
        Pcs = pcs.Values.ToList();

        // This PC: its Windows name also designates its backups (made when its
        // record had that name, on a server missing from the settings, or by hand).
        // Recognised by its FOG record or by its built-in adapters (0.12.4)
        if (state.Pc is { } self)
            foreach (var mine in pcs.Values.Where(p => state.IsThisPcMac(p.Mac)))
            {
                var win = Operations.FogHostName(self.ComputerName);
                if (win.Length > 0 && !mine.Names.Contains(win, StringComparer.OrdinalIgnoreCase)) mine.Aliases.Add(win);
            }
        var thisNames = new[] { state.Host?.Name, state.Pc is { } me ? Operations.FogHostName(me.ComputerName) : null }
            .Where(n => !string.IsNullOrEmpty(n)).ToList();
        foreach (var e in byName.Values)
        {
            foreach (var s in data)
                e.Cells.Add(CellOf(e.Name, s));
            e.Owner = OwnerOf(e.Name, data, byName);
            e.IsThisPc = e.Owner is { } o
                         && (state.IsThisPcMac(o.Mac)
                             || o.Mac.Length == 0 && o.Names.Any(n => thisNames.Contains(n, StringComparer.OrdinalIgnoreCase)));
        }
        return byName.Values.OrderByDescending(e => e.Created ?? DateTime.MinValue).ThenBy(e => e.Name).ToList();
    }

    PcIdentity? PcOf(ServerProfile p, int hostId) =>
        Pcs.FirstOrDefault(pc => pc.Hosts.Any(h => h.Server.Profile == p && h.Host.Id == hostId));

    ServerCell CellOf(string name, ServerData s)
    {
        if (!s.Online) return new(s.Profile, Presence.Offline, null, null, null);
        var img = s.Images.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && !i.IsInCopy)
                  ?? s.Images.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var trash = s.Trash.Items.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var key = (s.Profile, name.ToLowerInvariant());
        if (pending.TryGetValue(key, out var p))
        {
            // Effect visible on the server, or waiting too long: waiting stops
            var reached = p.State == Presence.MovingToTrash ? img == null && trash != null
                        : img != null && !img.IsInCopy;
            if (reached || DateTime.Now - p.Since > TimeSpan.FromMinutes(2)) pending.Remove(key);
            else return new(s.Profile, p.State, img, null, trash);
        }
        if (img != null)
        {
            if (!img.IsInCopy)
                return new(s.Profile, s.Active.Any(t => t.ImageId == img.Id && t.TypeId == FogClient.TaskCapture)
                    ? Presence.Capturing : Presence.Stored, img, null, null);
            s.Copies.TryGetValue(img.Id, out var st);
            return new(s.Profile, img.CopyFailed ? Presence.CopyFailed : Presence.Copying, img, st, null);
        }
        return trash != null ? new(s.Profile, Presence.InTrash, null, null, trash)
                             : new(s.Profile, Presence.Missing, null, null, null);
    }

    // PC of a backup: the one with a name (on any server) that prefixes its
    // name, the longest one winning; otherwise the PC whose task used it; a
    // "-small" copy follows its original backup
    PcIdentity? OwnerOf(string name, IReadOnlyList<ServerData> data, Dictionary<string, BackupEntry> all)
    {
        var byPrefix = Pcs.SelectMany(pc => pc.Names.Concat(pc.Aliases).Select(n => (pc, n)))
            .Where(x => name.StartsWith(x.n + "-", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.n.Length).FirstOrDefault();
        if (byPrefix.pc != null) return byPrefix.pc;
        foreach (var s in data)
        {
            var img = s.Images.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (img == null) continue;
            var t = s.Tasks.FirstOrDefault(t => t.ImageId == img.Id);
            if (t != null && PcOf(s.Profile, t.HostId) is { } pc) return pc;
        }
        if (name.EndsWith("-small", StringComparison.OrdinalIgnoreCase)
            && all.ContainsKey(name[..^"-small".Length]))
            return OwnerOf(name[..^"-small".Length], data, all);
        return null;
    }

    // ------------------------------------------------------------ queries

    public ServerData? DataOf(ServerProfile p) => Servers.FirstOrDefault(s => s.Profile == p);

    public BackupEntry? Find(string name) =>
        Entries.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    // Number of operations in progress on all servers (Activity badge)
    public int InProgressCount =>
        Servers.Where(s => s.Online).Sum(s =>
            s.Active.Count(t => t.TypeId is FogClient.TaskCapture or FogClient.TaskDeploy)
            + s.Images.Count(i => i.CopyPending))
        + pending.Count
        + (state.DriveCopy.Busy ? 1 : 0);

    // Most recent backup of its PC on this server?
    public bool IsNewestOn(BackupEntry e, ServerProfile p) =>
        e.Owner != null && !Entries.Any(x => x != e && x.PcKey == e.PcKey
                                             && x.On(p)?.State == Presence.Stored
                                             && (x.Created ?? DateTime.MinValue) > (e.Created ?? DateTime.MinValue));

    public IReadOnlyList<string> StoredElsewhere(BackupEntry e, ServerProfile p) =>
        e.Cells.Where(c => c.Server != p && c.State == Presence.Stored).Select(c => c.Server.DisplayName).ToList();

    // Why this backup cannot go to the trash on this server (null: it can)
    public string? TrashBlocker(BackupEntry e, ServerProfile p)
    {
        var s = DataOf(p);
        var cell = e.On(p);
        if (s == null || !s.Online || cell?.Image is not { } img || cell.State != Presence.Stored) return "Not stored on this server";
        if (!s.Trash.Available) return $"{p.DisplayName} has no trash yet: update fogx on it (fogx-trash)";
        if (img.Protected) return "Protected in FOG: remove the protection first";
        if (s.Active.FirstOrDefault(t => t.ImageId == img.Id) is { } t)
            return t.TypeId == FogClient.TaskCapture ? "A backup is being written to it" : "A restore is using it";
        var copying = e.Cells.FirstOrDefault(c => c.State == Presence.Copying);
        if (copying != null) return $"A copy to {copying.Server.DisplayName} is reading it";
        return null;
    }

    // ------------------------------------------------------------ actions

    void Say(string text, bool ok) => Notice?.Invoke(text, ok);

    // Copy to "to" from the selected server if it has it, otherwise from the first one that has it
    public async Task CopyAsync(BackupEntry e, ServerProfile to)
    {
        var dst = DataOf(to);
        if (dst is not { Online: true }) throw new FogApiException($"{to.DisplayName} is not reachable");
        if (!dst.HasCopyService) throw new FogApiException($"{to.DisplayName} cannot receive copies: fogx-copy is not installed there");
        var cell = e.On(to);
        if (cell?.State == Presence.InTrash)
            throw new FogApiException($"This backup is in the trash of {to.DisplayName}: put it back instead");
        var sourceCell = e.On(state.Server) is { State: Presence.Stored } here ? here
                       : e.Cells.FirstOrDefault(c => c.State == Presence.Stored && c.Server != to)
                         ?? throw new FogApiException("No server has this backup to copy from");
        var src = sourceCell.Server;
        var f = Client(src);
        var t = Client(to);
        // Nothing is overwritten: name already taken on the receiving server → refused
        if ((await t.ListImagesAsync(withCopies: true)).Any(i => i.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase)))
            throw new FogApiException($"{to.DisplayName} already has a backup named {e.Name}: nothing was copied");
        await RequestCopyAsync(f, t, src, to, sourceCell.Image!);
        Say($"Copy of {e.Name} to {to.DisplayName} asked: it starts within 15 seconds (see Activity).", true);
        await RefreshAsync(full: false);
    }

    static async Task RequestCopyAsync(FogClient f, FogClient t, ServerProfile src, ServerProfile dst, FogImage s)
    {
        if (s.ServerBytes == 0) throw new FogApiException($"{s.Name} is empty on {src.DisplayName}: nothing to copy");
        // A backup still being written is not copied
        if ((await f.ImageTasksAsync(s.Id)).Any(x => x.TypeId == FogClient.TaskCapture && x.IsActive))
            throw new FogApiException($"{s.Name} is still being written on {src.DisplayName}: copy it once the backup is finished");
        // Where the source's files are: the master node of its storage group
        var node = await f.GetMasterNodeAsync(src.StorageGroupId)
                   ?? throw new FogApiException($"{src.DisplayName} does not say where its backups are stored (no master storage node)");
        var ip = IPAddress.TryParse(node.Ip, out var a) ? a
                 : (await Dns.GetHostAddressesAsync(node.Ip)).FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork)
                   ?? throw new FogApiException($"Cannot find the address of {src.DisplayName}'s storage ({node.Ip})");
        var raw = await f.GetImageJsonAsync(s.Id);
        var source = src.DisplayName.Replace('\n', ' ').Replace('\r', ' ');
        var desc = $"{FogImage.CopyMark}src={ip}:{node.Path} from={source}\n{s.Description}";
        await t.CreateImageCopyAsync(raw, desc, dst.StorageGroupId);
    }

    // Copy in progress or failed: once the record is deleted, fogx-copy stops and
    // removes what it copied (20 s at most; a minute for a failed copy)
    public async Task CancelCopyAsync(BackupEntry e, ServerProfile to)
    {
        if (e.On(to)?.Image is not { IsInCopy: true } rec) return;
        await Client(to).DeleteImageAsync(rec.Id);
        Say(rec.CopyFailed ? $"Failed copy of {e.Name} discarded: {to.DisplayName} removes what was copied within a minute."
                           : $"Copy of {e.Name} to {to.DisplayName} cancelled: what was copied is removed within 20 seconds.", true);
        await RefreshAsync(full: false);
    }

    // Retry: the failed record is replaced by a new request; the files already
    // verified are kept (state per image folder)
    public async Task RetryCopyAsync(BackupEntry e, ServerProfile to)
    {
        if (e.On(to)?.Image is not { CopyFailed: true } rec) return;
        var sourceCell = e.Cells.FirstOrDefault(c => c.State == Presence.Stored && c.Server != to)
                         ?? throw new FogApiException("No server has this backup to copy from");
        await Client(to).DeleteImageAsync(rec.Id);
        await RequestCopyAsync(Client(sourceCell.Server), Client(to), sourceCell.Server, to, sourceCell.Image!);
        Say($"Copy of {e.Name} to {to.DisplayName} restarted: the files already checked are kept.", true);
        await RefreshAsync(full: false);
    }

    // Trash: the record is deleted (the image.delete right is enough); fogx-trash
    // moves its files to the server's trash, for 30 days. The safeguards are
    // read again just before, on the server.
    public async Task MoveToTrashAsync(BackupEntry e, ServerProfile p)
    {
        await RefreshAsync(full: false);
        e = Find(e.Name) ?? throw new FogApiException("This backup is no longer listed");
        if (TrashBlocker(e, p) is { } why) throw new FogApiException(why);
        var img = e.On(p)!.Image!;
        await Client(p).DeleteImageAsync(img.Id);
        pending[(p, e.Name.ToLowerInvariant())] = (Presence.MovingToTrash, DateTime.Now);
        Say($"{e.Name} moved to the trash of {p.DisplayName}: kept 30 days, it can be put back until then.", true);
        await RefreshAsync(full: false);
    }

    public async Task PutBackAsync(ServerProfile p, TrashItem item)
    {
        var s = DataOf(p);
        if (s is not { Online: true }) throw new FogApiException($"{p.DisplayName} is not reachable");
        if (s.Images.Any(i => i.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase)))
            throw new FogApiException($"{p.DisplayName} already has a backup named {item.Name}");
        var id = await Client(p).RequestTrashAsync(FogImage.UntrashMark, item.Key, item.GroupId > 0 ? item.GroupId : p.StorageGroupId);
        requests[(p, id)] = ($"Put back of {item.Name} on {p.DisplayName}", item.Name);
        pending[(p, item.Name.ToLowerInvariant())] = (Presence.PuttingBack, DateTime.Now);
        Say($"Putting {item.Name} back on {p.DisplayName}…", true);
        await RefreshAsync(full: false);
    }

    public async Task PurgeAsync(ServerProfile p, TrashItem item)
    {
        var id = await Client(p).RequestTrashAsync(FogImage.PurgeMark, item.Key, item.GroupId > 0 ? item.GroupId : p.StorageGroupId);
        requests[(p, id)] = ($"Deletion of {item.Name} from {p.DisplayName}", item.Name);
        Say($"Deleting {item.Name} from {p.DisplayName} for good…", true);
        await RefreshAsync(full: false);
    }

    // Outcome of the requests to fogx-trash, read from trash.json
    void CheckRequests()
    {
        foreach (var ((p, id), (what, name)) in requests.ToList())
        {
            var r = DataOf(p)?.Trash.Results.FirstOrDefault(x => x.RequestId == id);
            if (r == null) continue;
            requests.Remove((p, id));
            if (r.State == "done") Say($"{what}: done.", true);
            else
            {
                Say($"{what} failed: {r.Message}", false);
                pending.Remove((p, name.ToLowerInvariant()));
            }
        }
    }

    // Cancels a backup or a restore in progress (FOG task of the host)
    public async Task CancelTaskAsync(ServerProfile p, FogTask t)
    {
        await Client(p).CancelHostTaskAsync(t.HostId);
        Say("Task cancelled.", true);
        await RefreshAsync(full: true);
    }

    public void Dispose()
    {
        loop?.Cancel();
        foreach (var c in clients.Values) c.Dispose();
        clients.Clear();
    }
}
