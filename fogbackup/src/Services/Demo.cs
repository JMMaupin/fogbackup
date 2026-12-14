using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using FogBackup.Models;

namespace FogBackup.Services;

// Demo mode ("--demo", "--screenshots <folder>"): a made-up PC and two made-up
// FOG servers ("Office" and "Travel", each with its own content) answered in
// memory, to show and document every screen without a real installation. Addresses are documentation ones (RFC 5737, RFC 7042),
// names are invented. In this mode nothing is changed on the PC: no restart,
// no network boot, no power setting, no settings file written.
public static class Demo
{
    public static bool On { get; set; }

    public const string ServerUrl = "https://192.0.2.10/fog";
    public const string TravelUrl = "https://192.0.2.20/fog";
    const string ServerIp = "192.0.2.10";
    const string TravelIp = "192.0.2.20";
    const string PcIp = "192.0.2.25";
    public const string Mac = "00:00:5e:00:53:01";
    const string Token = "fog_demo_access_key_0000";

    // Variants of the made-up situation, one per screenshot if needed
    public sealed record Scene(
        string Name,
        bool AccessKey = true,
        bool Registered = true,
        bool SecureBoot = false,
        bool WifiOnly = false,
        // Last backup of this PC: null = finished days ago (no banner)
        int? LastTaskState = null,
        int LastTaskMinutesAgo = 0,
        // Windows starts from the EFI partition of a second disk (0.11.7)
        bool OtherStartDisk = false);

    public static Scene Current { get; private set; } = new("home");

    // ------------------------------------------------------------ this PC

    public static PcInfo Pc()
    {
        const long GB = 1_000_000_000;
        var other = Current.OtherStartDisk;
        var efi = new PartitionInfo(1, PartitionRole.Efi, 1_048_576, 100_000_000, null, null, "FAT32", 68_000_000, null,
            Guid.Parse("8f3a0c52-1d2b-4e7a-9c01-3b5d6e7f8a91"), 32_000_000, IsSystem: true);
        var disk = new DiskInfo(0, "NVMe SSD 1TB", 1_000 * GB, "GPT", "NVMe", true,
        [
            .. other ? Array.Empty<PartitionInfo>() : [efi],
            new(2, PartitionRole.Msr, 101_048_576, 16_777_216, null, null, null, null, null, Guid.Parse("4b7e2d10-9a3c-4f58-b6e2-0c1d2e3f4a5b")),
            new(3, PartitionRole.Windows, 118_000_000, 475 * GB, 'C', "Windows", "NTFS", 295 * GB, null, Guid.Parse("c2d4e6f8-1a3b-4c5d-8e9f-a0b1c2d3e4f5"), 180 * GB),
            new(4, PartitionRole.Recovery, 475_118_000_000, 750_000_000, null, null, "NTFS", 110_000_000, null, Guid.Parse("7a9c1e3f-5b7d-4f91-a2c4-e6f80a1c3e5d"), 640_000_000),
            new(5, PartitionRole.Data, 475_868_000_000, 524 * GB, 'D', "Data", "NTFS", 214 * GB, null, Guid.Parse("1e2f3a4b-5c6d-4e7f-8a9b-0c1d2e3f4a5b"), 310 * GB),
        ], "6a1f9c2e-4b7d-4e3a-9f81-2c5d7e9a0b13");
        // Second disk of the "other start disk" scene: it holds the EFI partition
        var second = new DiskInfo(1, "SATA SSD 500GB", 500 * GB, "GPT", "SATA", false,
        [
            efi,
            new(2, PartitionRole.Data, 101_048_576, 499 * GB, 'E', "Archive", "NTFS", 120 * GB, null, Guid.Parse("2b4d6f80-1a3c-4e5f-9a7b-8c9d0e1f2a3b"), 379 * GB),
        ], "9d8c7b6a-5f4e-4d3c-8b2a-1f0e9d8c7b6a");
        var checks = new List<ReadinessCheck>
        {
            new("firmware", "UEFI firmware", CheckState.Ok),
            other
                ? new("startdisk", "Windows starts from its own disk", CheckState.Warning,
                    "Starts from Disk 1 (SATA SSD 500GB): see above")
                : new("startdisk", "Windows starts from its own disk", CheckState.Ok),
            new("bitlocker", "BitLocker off", CheckState.Ok),
            new("faststartup", "Fast startup off", CheckState.Ok),
            new("hibernation", "Hibernation off", CheckState.Ok, "hiberfil.sys is not in the backup"),
            new("cable", "Network cable connected", CheckState.Ok),
            new("netboot", "Network start available (UEFI IPv4)", CheckState.Ok),
            new("bootorder", "Windows first in the boot order", CheckState.Ok),
            new("display", "Screen: HDMI on Intel(R) UHD Graphics 770", CheckState.Ok,
                "HDMI, Generic monitor. The backup screens appear where the BIOS appears"),
        };
        return new PcInfo("OFFICE-PC", "Generic", "Desktop PC", "Windows 11 Pro", "UEFI", other ? [disk, second] : [disk], checks, Current.SecureBoot);
    }

    public static ReadinessCheck NetworkCheck() => Current.WifiOnly
        ? new("cable", "Network cable on the FOG network", CheckState.Failed,
            "Only Wi-Fi is connected: plug in the network cable, the network start needs it")
        : new("cable", "Network cable on the FOG network", CheckState.Ok,
            $"Intel(R) Ethernet Connection I219-V · {PcIp}");

    public static IPAddress ServerAddress => IPAddress.Parse(ServerIp);

    public static string? AccessKey => Current.AccessKey ? Token : null;

    public static Settings Settings() => new()
    {
        Servers =
        [
            new() { Name = "Office", Url = ServerUrl, RootCaBase64 = "demo", RootCaName = "FOG Server CA",
                    ProtectedToken = Current.AccessKey ? "demo" : null },
            new() { Name = "Travel", Url = TravelUrl, RootCaBase64 = "demo", RootCaName = "FOG Server CA",
                    ProtectedToken = "demo" },
        ],
        Selected = "Office",
    };

    // Made-up fingerprint of the demo server's authority
    public const string CaFingerprint = "3F:9C:21:A7:5E:08:D4:6B:90:1F:C3:7A:2E:58:B6:04:D1:8E:63:F2:0A:9B:47:C5:E8:12:7D:36:AF:50:C9:84";

    // Drives of the demo PC for Copy to drive (never the real drives of the PC
    // that takes the screenshots)
    public static IReadOnlyList<DriveTarget> Drives() =>
    [
        new('E', "TRAVEL-SSD", "exFAT", 1_712_000_000_000, 2_000_396_746_752, "Samsung Portable SSD T7", "USB", null),
        new('D', "Data", "NTFS", 180_000_000_000, 250_000_000_000, "Samsung SSD 980 500GB", "NVMe",
            "On the disk of Windows: a copy there is lost with that disk. Use a USB drive or another disk"),
        new('F', "USB", "FAT32", 30_500_000_000, 31_000_000_000, "SanDisk Ultra", "USB",
            "FAT32 cannot hold files over 4 GB: format the drive as exFAT or NTFS"),
        new('G', "Medicat", "NTFS", 15_900_000_000, 61_000_000_000, "Kingston DataTraveler 3.0", "USB",
            "The Ventoy (Medicat) stick: the restore system cannot read backups on the stick it starts from"),
    ];

    // Copies on the drives of the demo PC: the newest backup of this PC, on the
    // travel SSD (Local column of Backups)
    public static Dictionary<string, List<string>> LocalCopies(IReadOnlyList<BackupEntry> entries)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (entries.Where(e => e.IsThisPc && e.StoredSomewhere).OrderByDescending(e => e.Created).FirstOrDefault() is { } newest)
            result[newest.Name] = [$@"E:\FogBackups\{newest.Name}"];
        return result;
    }

    // Client of one of the two made-up servers, chosen by its address
    public static FogClient Client(string? token, string? url = null)
    {
        var travel = url != null && url.Contains(TravelIp);
        return new(new Uri(travel ? TravelUrl : ServerUrl), token, new FakeFog(travel ? travelWorld : office));
    }

    // ------------------------------------------------------------ the FOG server

    sealed record Host(int Id, string Name, string Mac, int? ImageId, string KernelArgs, string SbEnrollVia = "");
    sealed record Image(int Id, string Name, string Description, DateTime Created, long Bytes, int PartitionType = 1);
    sealed record Job(int Id, int HostId, int TypeId, int StateId, int ImageId, DateTime Changed,
                      double Percent = 0, string Copied = "", string Total = "", string Remaining = "");

    // Content of one made-up server
    sealed class World
    {
        public readonly List<Host> Hosts = [];
        public readonly List<Image> Images = [];
        public readonly List<Job> Jobs = [];
        public JsonObject Trash = new();
        public JsonArray Events = new();
        // Progress of the copies to this server (fogx-copy), by image id
        public readonly Dictionary<int, JsonObject> Copies = [];
        public void Clear() { Hosts.Clear(); Images.Clear(); Jobs.Clear(); Copies.Clear(); Trash = new(); Events = new(); }
    }

    static readonly World office = new(), travelWorld = new();
    static readonly object gate = new();

    // Fresh made-up data for a scene (the date of each item follows the clock)
    public static void Reset(Scene scene)
    {
        Current = scene;
        var now = DateTime.Now;
        const long GB = 1_000_000_000;
        lock (gate)
        {
            office.Clear();
            travelWorld.Clear();
            var hosts = office.Hosts;
            var images = office.Images;
            var jobs = office.Jobs;
            var sb = scene.SecureBoot ? "fogx_pxe=secureboot " : "";
            if (scene.Registered)
                hosts.Add(new(1, "office-pc", Mac, 11, $"fogx=os {sb}fogx_disk=6a1f9c2e-4b7d-4e3a-9f81-2c5d7e9a0b13"));
            hosts.Add(new(2, "laptop-01", "00:00:5e:00:53:02", 21, "fogx=os fogx_pxe=secureboot", "mok"));
            hosts.Add(new(3, "workshop-pc", "00:00:5e:00:53:03", 31, "fogx=os"));
            hosts.Add(new(4, "test-pc", "00:00:5e:00:53:04", 41, "fogx=os"));

            if (scene.Registered)
            {
                images.Add(new(11, $"office-pc-os-{now.AddDays(-3):yyyy-MM-dd}-1830", "Before the graphics driver update. Windows + system partitions (fogx), data excluded", now.AddDays(-3).Date.AddHours(18.5), 74 * GB));
                images.Add(new(12, $"office-pc-os-{now.AddDays(-17):yyyy-MM-dd}-1210", "Windows + system partitions (fogx), data excluded", now.AddDays(-17).Date.AddHours(12.17), 71 * GB));
                images.Add(new(13, $"office-pc-osdata-{now.AddDays(-30):yyyy-MM-dd}-0915", "Before moving to the new office. Windows + system partitions + data: Data (D:) (fogx)", now.AddDays(-30).Date.AddHours(9.25), 285 * GB));
            }
            images.Add(new(21, $"laptop-01-os-{now.AddDays(-6):yyyy-MM-dd}-1745", "Windows + system partitions (fogx), data excluded", now.AddDays(-6).Date.AddHours(17.75), 38 * GB));
            images.Add(new(31, $"workshop-pc-os-{now:yyyy-MM-dd}-{now.AddMinutes(-9):HHmm}", "Windows + system partitions (fogx), data excluded", now.AddMinutes(-9), 0));
            images.Add(new(32, $"workshop-pc-os-{now.AddDays(-12):yyyy-MM-dd}-0820", "Windows + system partitions (fogx), data excluded", now.AddDays(-12).Date.AddHours(8.33), 52 * GB));
            images.Add(new(41, $"test-pc-os-{now.AddDays(-2):yyyy-MM-dd}-1105", "Windows + system partitions (fogx), data excluded", now.AddDays(-2).Date.AddHours(11.08), 23 * GB));
            images.Add(new(42, $"test-pc-os-{now.AddDays(-2):yyyy-MM-dd}-1105-small", "Copy for a smaller disk (fogx-shrink)", now.AddDays(-2).Date.AddHours(14), 22 * GB));

            if (scene.Registered)
            {
                var state = scene.LastTaskState ?? FogTask.Complete;
                var type = FogClient.TaskCapture;
                jobs.Add(new(101, 1, type, state, 11, scene.LastTaskState == null
                    ? now.AddDays(-3).Date.AddHours(18.5).AddMinutes(24)
                    : now.AddMinutes(-scene.LastTaskMinutesAgo)));
            }
            jobs.Add(new(102, 2, FogClient.TaskCapture, FogTask.Complete, 21, now.AddDays(-6).Date.AddHours(18.2)));
            jobs.Add(new(103, 3, FogClient.TaskCapture, FogTask.InProgress, 31, now.AddMinutes(-2), 42.6, "201.3 GiB", "472.4 GiB", "00:06:40"));
            jobs.Add(new(104, 4, FogClient.TaskDeploy, FogTask.Complete, 42, now.AddMinutes(-140)));

            // Trash of Office (fogx-trash, 0.11.0): a backup set aside 3 days ago
            office.Trash = TrashJson(new JsonObject
            {
                ["key"] = $"{now.AddDays(-3):yyyyMMdd}-093000-test-pc-os-{now.AddDays(-38):yyyy-MM-dd}-0910",
                ["name"] = $"test-pc-os-{now.AddDays(-38):yyyy-MM-dd}-0910",
                ["path"] = $"test-pc-os-{now.AddDays(-38):yyyy-MM-dd}-0910", ["description"] = "Before the BIOS update. Windows + system partitions (fogx), data excluded",
                ["created"] = FakeFog.Utc(now.AddDays(-38)), ["partition_type"] = 1, ["group"] = 1,
                ["size"] = 24_800_000_000L, ["deleted"] = now.AddDays(-3).ToString("s"),
                ["purge_after"] = now.AddDays(27).ToString("s"),
            });
            office.Events = new JsonArray(
                Event(2, "restore", "done", $"test-pc-os-{now.AddDays(-2):yyyy-MM-dd}-1105-small", "test-pc", now.AddMinutes(-140), 11),
                Event(1, "backup", "done", $"office-pc-os-{now.AddDays(-3):yyyy-MM-dd}-1830", "office-pc", now.AddDays(-3).Date.AddHours(18.9), 24));

            // Travel: the travel server. It knows the laptop under another name,
            // lacks the newest backup of this PC (copy in progress), has a
            // failed copy, a backup of its own and its own trash.
            var t = travelWorld;
            if (scene.Registered)
                t.Hosts.Add(new(1, "office-pc", Mac, 51, $"fogx=os {sb}fogx_disk=6a1f9c2e-4b7d-4e3a-9f81-2c5d7e9a0b13"));
            t.Hosts.Add(new(2, "laptop-1", "00:00:5e:00:53:02", 55, "fogx=os fogx_pxe=secureboot", "mok"));
            t.Hosts.Add(new(3, "test-pc", "00:00:5e:00:53:04", 54, "fogx=os"));
            const string copied = "Copied from Office on {0:yyyy-MM-dd}. Windows + system partitions (fogx), data excluded";
            if (scene.Registered)
            {
                t.Images.Add(new(51, $"office-pc-os-{now.AddDays(-17):yyyy-MM-dd}-1210", string.Format(copied, now.AddDays(-16)), now.AddDays(-17).Date.AddHours(12.17), 71 * GB));
                t.Images.Add(new(52, $"office-pc-os-{now.AddDays(-3):yyyy-MM-dd}-1830",
                    $"[fogx-copy] src={ServerIp}:/images from=Office\nBefore the graphics driver update. Windows + system partitions (fogx), data excluded",
                    now.AddDays(-3).Date.AddHours(18.5), 0));
                t.Copies[52] = CopyJson("running", "copying", 46, "", 74 * GB, 34 * GB, 540, now);
            }
            t.Images.Add(new(53, $"laptop-01-os-{now.AddDays(-6):yyyy-MM-dd}-1745",
                $"[fogx-copy-failed] src={ServerIp}:/images from=Office\nWindows + system partitions (fogx), data excluded",
                now.AddDays(-6).Date.AddHours(17.75), 0));
            t.Copies[53] = CopyJson("failed", "verify", 100, "d1p4.img: the copy differs from the original (SHA-256)", 38 * GB, 38 * GB, null, now.AddMinutes(-55));
            t.Images.Add(new(54, $"test-pc-os-{now.AddDays(-2):yyyy-MM-dd}-1105", string.Format(copied, now.AddDays(-1)), now.AddDays(-2).Date.AddHours(11.08), 23 * GB));
            t.Images.Add(new(55, $"laptop-1-os-{now.AddDays(-1):yyyy-MM-dd}-2015", "On the road, before the presentation. Windows + system partitions (fogx), data excluded", now.AddDays(-1).Date.AddHours(20.25), 39 * GB));
            t.Jobs.Add(new(201, 2, FogClient.TaskCapture, FogTask.Complete, 55, now.AddDays(-1).Date.AddHours(20.6)));
            t.Trash = TrashJson(new JsonObject
            {
                ["key"] = $"{now.AddDays(-9):yyyyMMdd}-181500-laptop-1-os-{now.AddDays(-40):yyyy-MM-dd}-0730",
                ["name"] = $"laptop-1-os-{now.AddDays(-40):yyyy-MM-dd}-0730",
                ["path"] = $"laptop-1-os-{now.AddDays(-40):yyyy-MM-dd}-0730", ["description"] = "Windows + system partitions (fogx), data excluded",
                ["created"] = FakeFog.Utc(now.AddDays(-40)), ["partition_type"] = 1, ["group"] = 1,
                ["size"] = 36_500_000_000L, ["deleted"] = now.AddDays(-9).ToString("s"),
                ["purge_after"] = now.AddDays(21).ToString("s"),
            });
            t.Events = new JsonArray(
                Event(6, "copy", "started", $"office-pc-os-{now.AddDays(-3):yyyy-MM-dd}-1830", "", now.AddMinutes(-9), null, "Office"),
                Event(5, "copy", "failed", $"laptop-01-os-{now.AddDays(-6):yyyy-MM-dd}-1745", "", now.AddMinutes(-55), 14, "Office"),
                Event(4, "backup", "done", $"laptop-1-os-{now.AddDays(-1):yyyy-MM-dd}-2015", "laptop-1", now.AddDays(-1).Date.AddHours(20.6), 21),
                Event(3, "copy", "done", $"test-pc-os-{now.AddDays(-2):yyyy-MM-dd}-1105", "", now.AddDays(-1).Date.AddHours(10), 6, "Office"));
        }
    }

    static JsonObject TrashJson(JsonObject item) => new()
    {
        ["items"] = new JsonArray(item),
        ["recent"] = new JsonArray(new JsonObject
        {
            ["time"] = item["deleted"]!.GetValue<string>(), ["action"] = "trashed",
            ["name"] = item["name"]!.GetValue<string>(), ["size"] = item["size"]!.GetValue<long>(),
        }),
        ["results"] = new JsonArray(),
    };

    static JsonObject Event(int id, string kind, string state, string image, string host, DateTime time, int? minutes, string source = "") => new()
    {
        ["id"] = id, ["kind"] = kind, ["state"] = state, ["image"] = image, ["host"] = host,
        ["time"] = time.ToString("s"), ["minutes"] = minutes, ["source"] = source,
    };

    static JsonObject CopyJson(string state, string step, int percent, string message, long total, long done, int? eta, DateTime updated) => new()
    {
        ["state"] = state, ["step"] = step, ["percent"] = percent, ["message"] = message,
        ["bytes_total"] = total, ["bytes_done"] = done, ["eta"] = eta, ["updated"] = updated.ToString("s"),
    };

    // Answers the FOG REST API calls of FogClient, as FOG 1.6 would
    sealed class FakeFog(World w) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            await Task.Delay(120, ct);   // a short wait, as over the network
            var body = req.Content == null ? null : JsonNode.Parse(await req.Content.ReadAsStringAsync(ct));
            lock (gate)
                return Answer(req.Method, req.RequestUri!, body);
        }

        HttpResponseMessage Answer(HttpMethod method, Uri uri, JsonNode? body)
        {
            var hosts = w.Hosts;
            var images = w.Images;
            var jobs = w.Jobs;
            var path = uri.AbsolutePath.TrimEnd('/');
            var filter = Uri.UnescapeDataString(uri.Query).Split("filter=").ElementAtOrDefault(1) ?? "";
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

            if (path == "/fogx-status/pxe.json")
            {
                var waiting = jobs.Where(j => j.StateId is FogTask.Queued or FogTask.CheckedIn or FogTask.InProgress)
                                  .GroupBy(j => j.HostId).ToDictionary(g => g.Key, g => g.Max(j => j.Id));
                return Ok(new JsonObject
                {
                    ["filter"] = "tasks",
                    ["hosts"] = new JsonArray(hosts.Where(h => waiting.ContainsKey(h.Id) || Enrolling(h))
                        .Select(h => (JsonNode)new JsonObject
                        {
                            ["mac"] = h.Mac, ["host"] = h.Name, ["profile"] = HostArgs.Get(h.KernelArgs, HostArgs.Pxe) ?? "",
                            ["reason"] = waiting.TryGetValue(h.Id, out var t) ? $"task {t}" : "secure-boot-enrolment",
                        })
                        .ToArray()),
                    ["stale_tasks"] = new JsonArray(),
                });
            }
            // PC started on the network without being known to FOG ("New PC" screen)
            if (path == "/fogx-status/unknown.json")
                return Ok(new JsonObject
                {
                    ["filter"] = "tasks",
                    ["window_minutes"] = 15,
                    ["pcs"] = new JsonArray(new JsonObject
                    {
                        ["mac"] = "00:00:5e:00:53:21", ["last_seen"] = DateTime.Now.AddMinutes(-1).ToString("s"),
                        ["attempts"] = 3, ["firmware"] = "uefi64", ["host"] = "",
                    }),
                });
            if (path == "/fogx-status/trash.json")
                return Ok(w.Trash.DeepClone());
            // Recent events (fogx-events)
            if (path == "/fogx-status/events.json")
                return Ok(new JsonObject { ["events"] = w.Events.DeepClone() });
            // fogx-copy installed (sign of life) and progress of each copy
            if (path == "/fogx-status/copy-service.json")
                return Ok(new JsonObject { ["updated"] = DateTime.Now.ToString("s") });
            if (path.StartsWith("/fogx-status/copy-") && int.TryParse(path[18..].Replace(".json", ""), out var cid0))
                return w.Copies.TryGetValue(cid0, out var cs) ? Ok(cs.DeepClone()) : new HttpResponseMessage(HttpStatusCode.NotFound);
            // fogx-export (Copy to drive, 0.12.0): service, then the files of a backup
            if (path == "/fogx-export")
            {
                var q = System.Web.HttpUtility.ParseQueryString(uri.Query);
                if (q["image"] is not { } img) return Ok(new JsonObject { ["service"] = "fogx-export", ["version"] = 1 });
                if (images.FirstOrDefault(i => i.Id.ToString() == img) is not { } im) return new HttpResponseMessage(HttpStatusCode.NotFound);
                long small = 586 + 1048576 + 997 + 15_197_778 + 16_755_379 + 778_950_777;
                return Ok(new JsonObject
                {
                    ["image"] = im.Id, ["name"] = im.Name, ["path"] = im.Name,
                    ["files"] = new JsonArray(
                        new JsonObject { ["name"] = "d1.fogx", ["bytes"] = 586 },
                        new JsonObject { ["name"] = "d1.mbr", ["bytes"] = 1048576 },
                        new JsonObject { ["name"] = "d1.partitions", ["bytes"] = 997 },
                        new JsonObject { ["name"] = "d1p1.img", ["bytes"] = 15_197_778 },
                        new JsonObject { ["name"] = "d1p2.img", ["bytes"] = 16_755_379 },
                        new JsonObject { ["name"] = "d1p3.img", ["bytes"] = Math.Max(1, im.Bytes - small) },
                        new JsonObject { ["name"] = "d1p4.img", ["bytes"] = 778_950_777 }),
                });
            }
            if (path == "/fogx-status/proxies.json")
                return Ok(new JsonObject { ["checked"] = DateTime.Now.AddMinutes(-20).ToString("s"), ["proxies"] = new JsonArray() });
            if (parts.Length == 2 && parts[0] == "fogx-status")
            {
                var name = Uri.UnescapeDataString(parts[1]).Replace(".json", "");
                return images.Any(i => i.Name == name + "-small")
                    ? Ok(new JsonObject { ["image"] = name, ["state"] = "done", ["step"] = "done", ["percent"] = 100, ["message"] = "", ["updated"] = Utc(DateTime.Now.AddDays(-2)) })
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            if (parts.Length < 2 || parts[0] != "fog") return new HttpResponseMessage(HttpStatusCode.NotFound);
            var res = parts[1];
            int? id = parts.Length > 2 && int.TryParse(parts[2], out var n) ? n : null;

            switch (res)
            {
                case "system":
                    return Ok(new JsonObject { ["version"] = "1.6.1" });
                case "macaddressassociation" when method == HttpMethod.Post:
                    return Ok(new JsonObject());
                case "macaddressassociation":
                    var byHost = filter.StartsWith("hostID=") && int.TryParse(filter[7..], out var mh) ? mh : (int?)null;
                    var mac = filter.Replace("mac=", "");
                    return Page(hosts.Where(h => byHost != null ? h.Id == byHost : h.Mac == mac)
                        .Select(h => (JsonNode)new JsonObject { ["hostID"] = h.Id, ["mac"] = h.Mac }));
                case "host" when method == HttpMethod.Get && id is int hid:
                    return hosts.FirstOrDefault(h => h.Id == hid) is { } host ? Ok(HostJson(host)) : new HttpResponseMessage(HttpStatusCode.NotFound);
                case "host" when method == HttpMethod.Get:
                    return Page(hosts.Select(HostJson));
                case "host" when method == HttpMethod.Post && id is int tid && parts.ElementAtOrDefault(3) == "task":
                    var h1 = hosts.First(h => h.Id == tid);
                    jobs.Add(new(jobs.Max(j => j.Id) + 1, tid, Num(body?["taskTypeID"]), FogTask.Queued, h1.ImageId ?? 0, DateTime.Now));
                    return Ok(new JsonObject());
                case "host" when method == HttpMethod.Post:
                    var created = new Host(hosts.Max(h => h.Id) + 1, body!["name"]!.ToString(), body["mac"]!.ToString(),
                        body["imageID"] is null ? null : Num(body["imageID"]), body["kernelArgs"]?.ToString() ?? "");
                    hosts.Add(created);
                    return Ok(HostJson(created));
                case "host" when method == HttpMethod.Put && id is int uid:
                    var i0 = hosts.FindIndex(h => h.Id == uid);
                    var old = hosts[i0];
                    hosts[i0] = old with
                    {
                        ImageId = body?["imageID"] is null ? old.ImageId : Num(body["imageID"]),
                        KernelArgs = body?["kernelArgs"]?.ToString() ?? old.KernelArgs,
                        SbEnrollVia = body?["sbenrollvia"]?.ToString() ?? old.SbEnrollVia,
                    };
                    return Ok(HostJson(hosts[i0]));
                case "host" when method == HttpMethod.Delete && id is int cid:
                    for (var k = 0; k < jobs.Count; k++)
                        if (jobs[k].HostId == cid && jobs[k].StateId is FogTask.Queued or FogTask.CheckedIn)
                            jobs[k] = jobs[k] with { StateId = FogTask.Cancelled, Changed = DateTime.Now };
                    return Ok(new JsonObject());
                case "image" when method == HttpMethod.Get:
                    return Page(images.Select(ImageJson));
                case "image" when method == HttpMethod.Post:
                    var img = new Image(images.Max(i => i.Id) + 1, body!["name"]!.ToString(), body["description"]?.ToString() ?? "",
                        DateTime.Now, 0, Num(body["imagePartitionTypeID"]));
                    images.Add(img);
                    return Ok(ImageJson(img));
                case "image" when method == HttpMethod.Delete && id is int did:
                    images.RemoveAll(i => i.Id == did);
                    return Ok(new JsonObject());
                case "task" when parts.ElementAtOrDefault(2) == "current":
                    return Page(jobs.Where(j => j.StateId is FogTask.Queued or FogTask.CheckedIn or FogTask.InProgress).Select(TaskJson));
                case "task" when id is int jid:
                    return jobs.FirstOrDefault(j => j.Id == jid) is { } job ? Ok(TaskJson(job)) : new HttpResponseMessage(HttpStatusCode.NotFound);
                case "task":
                    return Page(jobs.Select(TaskJson));
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        // Secure Boot enrolment in progress: served by the proxy without a task (as fogx-pxe-sync does)
        static bool Enrolling(Host h) =>
            HostArgs.Get(h.KernelArgs, HostArgs.Pxe)?.StartsWith("secureboot") == true && h.SbEnrollVia is not ("mok" or "db" or "trusted");

        static JsonNode HostJson(Host h) => new JsonObject
        {
            ["id"] = h.Id, ["name"] = h.Name, ["imageID"] = h.ImageId, ["kernelArgs"] = h.KernelArgs, ["sbenrollvia"] = h.SbEnrollVia,
            ["primac"] = h.Mac,
        };

        static JsonNode ImageJson(Image i) => new JsonObject
        {
            ["id"] = i.Id, ["name"] = i.Name, ["path"] = i.Name, ["description"] = i.Description,
            ["createdTime"] = Utc(i.Created), ["srvsize"] = i.Bytes, ["imagePartitionTypeID"] = i.PartitionType,
        };

        static JsonNode TaskJson(Job j) => new JsonObject
        {
            ["id"] = j.Id, ["hostID"] = j.HostId, ["typeID"] = j.TypeId, ["stateID"] = j.StateId,
            ["name"] = $"{(j.TypeId == FogClient.TaskCapture ? "Capture" : "Deploy")} task",
            ["percent"] = j.Percent.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["timeRemaining"] = j.Remaining, ["dataCopied"] = j.Copied, ["dataTotal"] = j.Total,
            ["imageID"] = j.ImageId, ["stateChangedTime"] = Utc(j.Changed), ["checkInTime"] = Utc(j.Changed),
        };

        public static string Utc(DateTime local) => local.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss");

        static int Num(JsonNode? n) => n != null && int.TryParse(n.ToString(), out var v) ? v : 0;

        static HttpResponseMessage Page(IEnumerable<JsonNode> items) =>
            Ok(new JsonObject { ["data"] = new JsonArray(items.ToArray()) });

        static HttpResponseMessage Ok(JsonNode n) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(n.ToJsonString(), Encoding.UTF8, "application/json"),
        };
    }
}
