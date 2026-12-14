using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FogBackup.Services;

// Error returned by the FOG API, with a readable message for the interface
public sealed class FogApiException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

// SbEnrollVia: Secure Boot enrolment state kept by FOG (empty, "mok-pending"
// waiting for the blue screen, "mok" confirmed by a human, "db", "trusted")
// Mac: primary MAC address (primac), lower case; empty if FOG has none
public sealed record FogHost(int Id, string Name, int? ImageId, string KernelArgs, string SbEnrollVia = "", string Mac = "")
{
    public bool TrustsFog => SbEnrollVia is "mok" or "db" or "trusted";
}

// Network boot profile of a PC as seen by the FOG server (fogx-pxe-sync, /fogx-status/pxe.json).
// Reason (since the proxy filter): "task N", "secure-boot-enrolment",
// "profile" (filter off); empty on a server from before the filter.
public sealed record PxeEntry(string Mac, string Host, string Profile, string Reason = "")
{
    // This server's proxy answers this PC for a task or an enrolment in progress
    public bool IsPending => Reason.StartsWith("task", StringComparison.Ordinal) || Reason == "secure-boot-enrolment";
}

// Network boot state of a server: filter ("tasks", "all", empty before the
// filter), PCs served, queued tasks too old (left out by the filter)
public sealed record PxeStatus(string Filter, IReadOnlyList<PxeEntry> Hosts, IReadOnlyList<string> StaleTasks);

// PC that asked for a network boot without being served (/fogx-status/unknown.json)
public sealed record UnknownPc(string Mac, DateTime? LastSeen, int Attempts, string Firmware, string Host);

// Result of the hourly fogx-proxy-check probe (/fogx-status/proxies.json):
// other network boot servers seen on the network
public sealed record ProxyProbe(DateTime? Updated, IReadOnlyList<string> OtherProxies);

// PartitionTypeId: 1 = whole disk (Everything, fogx), N+2 = "Partition N only"
public sealed record FogImage(int Id, string Name, string Path, string Description, DateTime? Created, long ServerBytes, int PartitionTypeId)
{
    // Copy from another server (fogx-copy, 0.10.0): the first line of the
    // description carries the request until the copy is finished and verified
    public const string CopyMark = "[fogx-copy] ", CopyFailedMark = "[fogx-copy-failed] ";
    public bool IsInCopy => Description.StartsWith("[fogx-copy", StringComparison.Ordinal);
    public bool CopyPending => Description.StartsWith(CopyMark, StringComparison.Ordinal);
    public bool CopyFailed => Description.StartsWith(CopyFailedMark, StringComparison.Ordinal);

    // Request record for the trash (fogx-trash, 0.11.0): not a backup, never
    // shown; the server handles it and removes it within 15 s
    public const string UntrashMark = "[fogx-untrash] ", PurgeMark = "[fogx-purge] ";
    public bool IsRequest => Description.StartsWith(UntrashMark, StringComparison.Ordinal)
                             || Description.StartsWith(PurgeMark, StringComparison.Ordinal);

    // Image protected in FOG ("Protected" box): never put in the trash
    public bool Protected { get; init; }
}

// Trash of a server (fogx-trash, /fogx-status/trash.json). Available: fogx-trash
// is installed on that server.
public sealed record TrashItem(string Key, string Name, string Path, string Description, DateTime? Created,
                               int PartitionTypeId, int GroupId, long Size, DateTime? Deleted, DateTime? PurgeAfter);
public sealed record TrashAction(DateTime? Time, string Action, string Name, long Size);
public sealed record TrashResult(int RequestId, string Kind, string Key, string State, string Message);
public sealed record TrashStatus(bool Available, IReadOnlyList<TrashItem> Items, IReadOnlyList<TrashAction> Recent,
                                 IReadOnlyList<TrashResult> Results)
{
    public static readonly TrashStatus None = new(false, [], [], []);
}

// Event published by fogx-events (/fogx-status/events.json): kind backup, restore,
// shrink, copy; state started, done, failed, cancelled
public sealed record FogEvent(int Id, string Kind, string State, string Image, string Host, DateTime? Time,
                              int? Minutes, string Source);

// Master storage node of a FOG storage group: where the image files are
public sealed record FogStorageNode(string Name, string Ip, string Path);

// Progress of a copy (fogx-copy), published by the receiving server as
// /fogx-status/copy-<id>.json. State: running, done, failed, cancelled.
public sealed record CopyStatus(string State, string Step, int Percent, string Message, long BytesTotal, long BytesDone,
                                int? EtaSeconds, DateTime? Updated);

// Files of a backup served by fogx-export (Copy to drive, 0.12.0)
public sealed record ExportFile(string Name, long Bytes);
public sealed record ExportList(int ImageId, string Name, string Path, IReadOnlyList<ExportFile> Files)
{
    public long Bytes => Files.Sum(f => f.Bytes);
}

// FOG task. Percent: progress of the partition being written (partclone starts
// again from zero for each partition). TimeRemaining in hh:mm:ss format.
public sealed record FogTask(int Id, int HostId, int TypeId, int StateId, string Name, double Percent,
                             string TimeRemaining, string DataCopied, string DataTotal,
                             int ImageId = 0, DateTime? Changed = null, DateTime? CheckInTime = null)
{
    // FOG states (taskStates table)
    public const int Queued = 1, CheckedIn = 2, InProgress = 3, Complete = 4, Cancelled = 5, Failed = 6;
    public bool IsActive => StateId is Queued or CheckedIn or InProgress;
}

// Progress of fogx-shrink. State: running, done, failed.
public sealed record ShrinkStatus(string Image, string State, string Step, int Percent, string Message, DateTime? Updated);

// Client of the FOG 1.6 REST API (schema: docs/fog-openapi-1.6.1.json).
// Authentication by a "fog_…" Bearer token; HTTPS checked against the FOG root
// authority (embedded in the exe at build time, or chosen in Settings), and
// against it alone.
public sealed class FogClient : IDisposable
{
    // FOG task types
    public const int TaskDeploy = 1;
    public const int TaskCapture = 2;
    public const int TaskEnrollSecureBoot = 25;

    readonly HttpClient http;
    readonly HttpClient plain;   // same HTTPS validation, without the access key
    readonly HttpClient download; // with the key, no overall timeout: files from fogx-export

    public FogClient(Uri server, string? token, X509Certificate2 rootCa)
    {
        var handler = new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, cert, chain, errors) =>
                    ValidateAgainstRoot(cert, chain, errors, rootCa),
            },
            ConnectTimeout = TimeSpan.FromSeconds(8),
        };
        (http, plain, download) = Clients(server, token, handler);
    }

    // HTTPS client without a key, same check as the API (the server's authority):
    // downloads FogBackup updates (Updater, 0.9.0)
    public static HttpClient PinnedClient(X509Certificate2 rootCa, TimeSpan timeout) =>
        new(new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, cert, chain, errors) =>
                    ValidateAgainstRoot(cert, chain, errors, rootCa),
            },
            ConnectTimeout = TimeSpan.FromSeconds(8),
        }) { Timeout = timeout };

    // Demo mode: the FOG server is answered in memory (Demo)
    public FogClient(Uri server, string? token, HttpMessageHandler handler) =>
        (http, plain, download) = Clients(server, token, handler);

    static (HttpClient Http, HttpClient Plain, HttpClient Download) Clients(Uri server, string? token, HttpMessageHandler handler)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri(server.ToString().TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
        var plain = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(15) };
        // A 20 GB file takes several minutes: the caller (DriveCopy) watches
        // for a silent stream, instead of an overall timeout
        var download = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(token))
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            download.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        }
        return (http, plain, download);
    }

    // Chain server → "FOG Web CA" → project root; no revocation check (FOG
    // publishes no list); the name must match.
    static bool ValidateAgainstRoot(X509Certificate? cert, X509Chain? sent, SslPolicyErrors errors, X509Certificate2 root)
    {
        if (cert is null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)
            || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
            return false;
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (sent != null)
            foreach (var e in sent.ChainElements)
                chain.ChainPolicy.ExtraStore.Add(e.Certificate);
        using var leaf = new X509Certificate2(cert);
        return chain.Build(leaf);
    }

    public void Dispose()
    {
        download.Dispose();
        plain.Dispose();
        http.Dispose();
    }

    // ------------------------------------------------------------ calls

    // Without authentication: used as a connection test
    public async Task<string> GetServerVersionAsync(CancellationToken ct = default)
    {
        var o = await SendAsync(HttpMethod.Get, "system/info", null, ct);
        return o?["version"]?.GetValue<string>() ?? "?";
    }

    // FOG host with a matching MAC address (format aa:bb:cc:dd:ee:ff)
    public async Task<FogHost?> FindHostByMacAsync(string mac, CancellationToken ct = default)
    {
        var page = await SendAsync(HttpMethod.Get,
            "macaddressassociation?filter=" + Uri.EscapeDataString("mac=" + mac.ToLowerInvariant()), null, ct);
        var hostId = page?["data"]?.AsArray().FirstOrDefault()?["hostID"]?.GetValue<int>();
        return hostId is int id ? await GetHostAsync(id, ct) : null;
    }

    public async Task<FogHost> GetHostAsync(int id, CancellationToken ct = default)
    {
        var o = await SendAsync(HttpMethod.Get, $"host/{id}", null, ct)
                ?? throw new FogApiException($"Host {id} not found");
        return ToHost(o);
    }

    public async Task<IReadOnlyList<FogHost>> ListHostsAsync(CancellationToken ct = default)
    {
        var page = await SendAsync(HttpMethod.Get, "host?start=0&length=1000", null, ct);
        return page?["data"]?.AsArray().Select(n => ToHost(n!)).OrderBy(h => h.Name).ToList() ?? [];
    }

    public async Task<FogHost> CreateHostAsync(string name, string mac, int? imageId, string kernelArgs, CancellationToken ct = default)
    {
        var body = new JsonObject { ["name"] = name, ["mac"] = mac.ToLowerInvariant(), ["kernelArgs"] = kernelArgs };
        if (imageId is int i) body["imageID"] = i;
        var o = await SendAsync(HttpMethod.Post, "host", body, ct)
                ?? throw new FogApiException("The FOG server did not return the new host");
        return ToHost(o);
    }

    public async Task UpdateHostAsync(int id, int? imageId, string kernelArgs, CancellationToken ct = default)
    {
        var body = new JsonObject { ["kernelArgs"] = kernelArgs };
        if (imageId is int i) body["imageID"] = i;
        await SendAsync(HttpMethod.Put, $"host/{id}", body, ct);
    }

    // Images of the server. A copy not yet finished and verified (fogx-copy) is
    // not a backup: left out, except for the copy screen (withCopies). The
    // cleanup of empty images (Operations) therefore never sees it.
    public async Task<IReadOnlyList<FogImage>> ListImagesAsync(CancellationToken ct = default, bool withCopies = false)
    {
        var page = await SendAsync(HttpMethod.Get, "image?start=0&length=1000", null, ct);
        return page?["data"]?.AsArray().Select(n => ToImage(n!))
                   .Where(i => !i.IsRequest && (withCopies || !i.IsInCopy)).ToList() ?? [];
    }

    // Request to this server's fogx-trash: put back (untrash) or delete for good
    // (purge) the trash entry "key". Request record with a unique name; its id
    // gives the outcome in trash.json (results).
    public async Task<int> RequestTrashAsync(string mark, string key, int storageGroupId, CancellationToken ct = default)
    {
        var name = $"fogx-req-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}-{Random.Shared.Next(0x10000):x4}";
        return (await CreateImageAsync(name, mark + key, storageGroupId, ct: ct)).Id;
    }

    // Trash of the server; TrashStatus.None if fogx-trash is not installed there
    public async Task<TrashStatus> GetTrashAsync(CancellationToken ct = default)
    {
        var o = await GetStatusFileAsync("trash.json", ct);
        if (o == null) return TrashStatus.None;
        return new TrashStatus(true,
            o["items"]?.AsArray().Select(n => new TrashItem(Str(n!["key"]), Str(n["name"]), Str(n["path"]), Str(n["description"]),
                    Local(Str(n["created"]), utc: true), Int(n["partition_type"]), Int(n["group"]), Long(n["size"]),
                    Local(Str(n["deleted"])), Local(Str(n["purge_after"])))).ToList() ?? [],
            o["recent"]?.AsArray().Select(n => new TrashAction(Local(Str(n!["time"])), Str(n["action"]), Str(n["name"]), Long(n["size"])))
                .ToList() ?? [],
            o["results"]?.AsArray().Select(n => new TrashResult(Int(n!["request"]), Str(n["kind"]), Str(n["key"]), Str(n["state"]), Str(n["message"])))
                .ToList() ?? []);
    }

    // Latest events of the server (fogx-events), most recent first
    public async Task<IReadOnlyList<FogEvent>> GetEventsAsync(CancellationToken ct = default)
    {
        var o = await GetStatusFileAsync("events.json", ct);
        return o?["events"]?.AsArray().Select(n => new FogEvent(Int(n!["id"]), Str(n["kind"]), Str(n["state"]), Str(n["image"]),
                       Str(n["host"]), Local(Str(n["time"])),
                       n["minutes"] is JsonValue m && int.TryParse(m.ToString(), out var v) ? v : null, Str(n["source"])))
                   .OrderByDescending(e => e.Id).ToList() ?? [];
    }

    // FOG image partition type: 1 = Everything (fogx), N+2 = "Partition N only"
    public static int PartitionOnlyType(int partitionNumber) => partitionNumber + 2;
    public const int PartitionEverything = 1;

    // Same settings as the images already in use:
    // Not Resizable (mps), Windows 10/11, partclone zstd
    public async Task<FogImage> CreateImageAsync(string name, string description, int storageGroupId,
        int partitionTypeId = PartitionEverything, CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["name"] = name,
            ["path"] = name,
            ["description"] = description,
            ["imageTypeID"] = 2,
            ["imagePartitionTypeID"] = partitionTypeId,
            ["osID"] = 10,
            ["format"] = "5",
            ["compress"] = 6,
            ["isEnabled"] = 1,
            ["toReplicate"] = 1,
            ["storagegroups"] = new JsonArray(storageGroupId),
        };
        var o = await SendAsync(HttpMethod.Post, "image", body, ct)
                ?? throw new FogApiException("The FOG server did not return the new image");
        return ToImage(o);
    }

    // Raw record of an image (every field of the API), to copy it elsewhere
    public async Task<JsonObject> GetImageJsonAsync(int imageId, CancellationToken ct = default) =>
        await SendAsync(HttpMethod.Get, $"image/{imageId}", null, ct) as JsonObject
        ?? throw new FogApiException("The FOG server did not return the image");

    // Fields copied from one image to the other (fogx-copy): everything that
    // describes the captured disk and how to restore it; no id, hosts or storage
    static readonly string[] CopiedImageFields =
        ["size", "imageTypeID", "imagePartitionTypeID", "osID", "format", "compress", "isEnabled",
         "toReplicate", "archID", "sectorsize", "createdTime", "createdBy"];

    // Record of an image copied from another server: same name, folder and
    // fields as the original; the description carries the request for fogx-copy
    public async Task<FogImage> CreateImageCopyAsync(JsonObject source, string description, int storageGroupId,
        CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["name"] = Str(source["name"]),
            ["path"] = Str(source["path"]),
            ["description"] = description,
            ["storagegroups"] = new JsonArray(storageGroupId),
        };
        foreach (var f in CopiedImageFields)
        {
            var v = Str(source[f]);
            // Empty or zero foreign keys (architecture, OS): left to the server
            if (v.Length == 0 || (f is "archID" or "osID" or "sectorsize" && v == "0")) continue;
            body[f] = v;
        }
        var o = await SendAsync(HttpMethod.Post, "image", body, ct)
                ?? throw new FogApiException("The FOG server did not return the new image");
        return ToImage(o);
    }

    // Master node of a storage group, read from the list of groups ("masternode"
    // column): the storagegroup.view right of the FogBackup role is enough
    // (storagenode.view is not part of it). null if the server says nothing.
    public async Task<FogStorageNode?> GetMasterNodeAsync(int storageGroupId, CancellationToken ct = default)
    {
        var page = await SendAsync(HttpMethod.Get, "storagegroup?start=0&length=100", null, ct);
        var rows = page?["data"]?.AsArray().OfType<JsonNode>().ToList() ?? [];
        var row = rows.FirstOrDefault(r => Int(r["id"]) == storageGroupId) ?? rows.FirstOrDefault();
        return row?["masternode"] is JsonObject m && Str(m["ip"]).Length > 0
            ? new FogStorageNode(Str(m["name"]), Str(m["ip"]), Str(m["path"]))
            : null;
    }

    // Progress of a copy to this server; null before it starts
    public async Task<CopyStatus?> GetCopyStatusAsync(int imageId, CancellationToken ct = default)
    {
        var o = await GetStatusFileAsync($"copy-{imageId}.json", ct);
        if (o == null) return null;
        return new CopyStatus(Str(o["state"]), Str(o["step"]), Int(o["percent"]), Str(o["message"]),
                              Long(o["bytes_total"]), Long(o["bytes_done"]),
                              o["eta"] is JsonValue e && int.TryParse(e.ToString(), out var s) ? s : null,
                              DateTime.TryParse(Str(o["updated"]), out var u) ? u : null);
    }

    // Is fogx-copy installed on this server? (sign of life copy-service.json)
    public async Task<bool> HasCopyServiceAsync(CancellationToken ct = default) =>
        await GetStatusFileAsync("copy-service.json", ct) != null;

    // ------------------------------------------------------------ fogx-export

    // Is fogx-export installed on this server? (answers without the key)
    public async Task<bool> HasExportServiceAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await plain.GetAsync(new Uri(http.BaseAddress!, "/fogx-export/"), ct);
            if (!resp.IsSuccessStatusCode) return false;
            return TryParse(await resp.Content.ReadAsStringAsync(ct))?["service"]?.ToString() == "fogx-export";
        }
        catch (HttpRequestException) { return false; }
    }

    // Files of a backup on the storage of this server
    public async Task<ExportList> GetExportListAsync(int imageId, CancellationToken ct = default)
    {
        var o = await SendAsync(HttpMethod.Get, new Uri(http.BaseAddress!, $"/fogx-export/?image={imageId}").ToString(), null, ct)
                ?? throw new FogApiException("The server sent no list of files");
        var files = o["files"]?.AsArray().OfType<JsonNode>()
                        .Select(f => new ExportFile(Str(f["name"]), Long(f["bytes"]))).ToList() ?? [];
        return new ExportList(imageId, Str(o["name"]), Str(o["path"]), files);
    }

    // One file of a backup, from byte "from" on (resume); the caller reads
    // the stream, then disposes of the response
    public async Task<HttpResponseMessage> OpenExportFileAsync(int imageId, string file, long from, CancellationToken ct)
    {
        var uri = new Uri(http.BaseAddress!, $"/fogx-export/?image={imageId}&file={Uri.EscapeDataString(file)}");
        var req = new HttpRequestMessage(HttpMethod.Get, uri);
        if (from > 0) req.Headers.Range = new RangeHeaderValue(from, null);
        HttpResponseMessage resp;
        try
        {
            resp = await download.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException e) when (e.InnerException is System.Security.Authentication.AuthenticationException)
        {
            throw new FogApiException("The server's certificate does not match the authority saved for this server");
        }
        if (resp.IsSuccessStatusCode && (from == 0 || resp.StatusCode == HttpStatusCode.PartialContent)) return resp;
        using (resp)
        {
            var detail = TryParse(await resp.Content.ReadAsStringAsync(ct))?["error"]?.ToString();
            throw new FogApiException($"The server refused {file} ({(int)resp.StatusCode})" + (detail is { Length: > 0 } ? $": {detail}" : ""),
                                      resp.StatusCode);
        }
    }

    // Removes an image created by FogBackup that stayed empty (later step failed,
    // backup cancelled). FOG's API only deletes the record: it detaches the
    // image from the hosts, cancels its running tasks and touches no file.
    public async Task DeleteImageAsync(int imageId, CancellationToken ct = default)
    {
        await SendAsync(HttpMethod.Delete, $"image/{imageId}", null, ct);
    }

    public async Task QueueTaskAsync(int hostId, int taskTypeId, string name, CancellationToken ct = default)
    {
        var body = new JsonObject { ["taskTypeID"] = taskTypeId, ["taskName"] = name };
        await SendAsync(HttpMethod.Post, $"host/{hostId}/task", body, ct);
    }

    // Cancels the host's pending task (no effect if there is none)
    public async Task CancelHostTaskAsync(int hostId, CancellationToken ct = default)
    {
        try { await SendAsync(HttpMethod.Delete, $"host/{hostId}/cancel", null, ct); }
        catch (FogApiException e) when (e.Status == HttpStatusCode.NotFound) { }
    }

    public async Task<IReadOnlyList<FogTask>> ActiveTasksAsync(CancellationToken ct = default)
    {
        var page = await SendAsync(HttpMethod.Get, "task/current", null, ct);
        var arr = page is JsonObject jo ? jo["data"]?.AsArray() : page as JsonArray;
        return arr?.Select(n => ToTask(n!)).ToList() ?? [];
    }

    // One task, finished or not (to know the outcome of a task gone from task/current)
    public async Task<FogTask?> GetTaskAsync(int id, CancellationToken ct = default)
    {
        try { return await SendAsync(HttpMethod.Get, $"task/{id}", null, ct) is { } n ? ToTask(n) : null; }
        catch (FogApiException e) when (e.Status == HttpStatusCode.NotFound) { return null; }
    }

    // All tasks of the server, finished ones included (most recent first)
    public async Task<IReadOnlyList<FogTask>> ListTasksAsync(CancellationToken ct = default)
    {
        var page = await SendAsync(HttpMethod.Get, "task?start=0&length=1000", null, ct);
        var arr = page is JsonObject jo ? jo["data"]?.AsArray() : page as JsonArray;
        return arr?.Select(n => ToTask(n!)).OrderByDescending(t => t.Id).ToList() ?? [];
    }

    // All tasks of a host, finished ones included (most recent first)
    public async Task<IReadOnlyList<FogTask>> HostTasksAsync(int hostId, CancellationToken ct = default)
    {
        var page = await SendAsync(HttpMethod.Get,
            "task?start=0&length=1000&filter=" + Uri.EscapeDataString($"hostID={hostId}"), null, ct);
        var arr = page is JsonObject jo ? jo["data"]?.AsArray() : page as JsonArray;
        return arr?.Select(n => ToTask(n!)).Where(t => t.HostId == hostId)
                   .OrderByDescending(t => t.Id).ToList() ?? [];
    }

// Every task aimed at an image, finished ones included
    public async Task<IReadOnlyList<FogTask>> ImageTasksAsync(int imageId, CancellationToken ct = default)
    {
        var page = await SendAsync(HttpMethod.Get,
            "task?start=0&length=1000&filter=" + Uri.EscapeDataString($"imageID={imageId}"), null, ct);
        var arr = page is JsonObject jo ? jo["data"]?.AsArray() : page as JsonArray;
        return arr?.Select(n => ToTask(n!)).Where(t => t.ImageId == imageId).ToList() ?? [];
    }

        // Enrolment confirmed on the blue screen by the user: FOG reserves the
    // value "mok" for this human confirmation (secureboot.report.php)
    public async Task MarkSecureBootConfirmedAsync(int hostId, CancellationToken ct = default) =>
        await SendAsync(HttpMethod.Put, $"host/{hostId}", new JsonObject { ["sbenrollvia"] = "mok" }, ct);

    // Network boot profiles in use on the FOG server (without the access key)
    public async Task<IReadOnlyList<PxeEntry>> GetPxeProfilesAsync(CancellationToken ct = default) =>
        (await GetPxeStatusAsync(ct))?.Hosts ?? [];

    // Whole pxe.json; null if the server does not publish it
    public async Task<PxeStatus?> GetPxeStatusAsync(CancellationToken ct = default)
    {
        var o = await GetStatusFileAsync("pxe.json", ct);
        if (o == null) return null;
        return new PxeStatus(Str(o["filter"]),
            o["hosts"]?.AsArray().Select(n => new PxeEntry(Str(n!["mac"]).ToLowerInvariant(), Str(n["host"]), Str(n["profile"]), Str(n["reason"])))
                .ToList() ?? [],
            o["stale_tasks"]?.AsArray().Select(n => $"{Str(n!["host"])} (task {Str(n["task"])})").ToList() ?? []);
    }

    // PCs seen by the proxy without being served (last 15 minutes), most recent first
    public async Task<IReadOnlyList<UnknownPc>> GetUnknownPcsAsync(CancellationToken ct = default)
    {
        var o = await GetStatusFileAsync("unknown.json", ct);
        return o?["pcs"]?.AsArray().Select(n => new UnknownPc(Str(n!["mac"]).ToLowerInvariant(),
                       DateTime.TryParse(Str(n["last_seen"]), out var d) ? d : null,
                       Int(n["attempts"]), Str(n["firmware"]), Str(n["host"])))
                   .OrderByDescending(p => p.LastSeen ?? DateTime.MinValue).ToList() ?? [];
    }

    // Other network boot servers seen by the probe; null without a probe
    public async Task<ProxyProbe?> GetProxyProbeAsync(CancellationToken ct = default)
    {
        var o = await GetStatusFileAsync("proxies.json", ct);
        if (o == null) return null;
        var others = o["proxies"]?.AsArray()
            .Where(n => n?["self"]?.GetValue<bool>() != true)
            .Select(n => Str(n!["server"]))
            .ToList() ?? [];
        return new ProxyProbe(DateTime.TryParse(Str(o["checked"]), out var u) ? u : null, others);
    }

    // State file published by the FOG server under /fogx-status/ (static, without the key)
    async Task<JsonNode?> GetStatusFileAsync(string name, CancellationToken ct)
    {
        var uri = new Uri(http.BaseAddress!, "/fogx-status/" + name);
        try
        {
            using var resp = await plain.GetAsync(uri, ct);
            return resp.IsSuccessStatusCode ? TryParse(await resp.Content.ReadAsStringAsync(ct)) : null;
        }
        catch (HttpRequestException) { return null; }
    }

    // Is the access key accepted? (lightest authenticated call)
    public async Task CheckAccessKeyAsync(CancellationToken ct = default) =>
        await SendAsync(HttpMethod.Get, "image?start=0&length=1", null, ct);

    // ------------------------------------------------------------ MAC addresses

    // MAC addresses of a host (primary included), in lower case
    public async Task<IReadOnlyList<string>> HostMacsAsync(int hostId, CancellationToken ct = default)
    {
        var page = await SendAsync(HttpMethod.Get,
            "macaddressassociation?start=0&length=100&filter=" + Uri.EscapeDataString($"hostID={hostId}"), null, ct);
        return page?["data"]?.AsArray().Where(n => Int(n!["hostID"]) == hostId)
                   .Select(n => Str(n!["mac"]).ToLowerInvariant()).ToList() ?? [];
    }

    // Adds a secondary MAC address to a host (another network card of the same PC)
    public async Task AddHostMacAsync(int hostId, string mac, string description, CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["hostID"] = hostId, ["mac"] = mac.ToLowerInvariant(), ["description"] = description,
            ["primary"] = 0, ["pending"] = 0,
        };
        await SendAsync(HttpMethod.Post, "macaddressassociation", body, ct);
    }

    // ------------------------------------------------------------ server authority

    // Fetches the root authority the FOG server publishes, before any trust: no
    // access key is sent. The certificate the server presents must descend from
    // it (otherwise it is not its own). The user then confirms the fingerprint:
    // that, not this download, is what establishes the trust.
    public static async Task<X509Certificate2> FetchServerRootCaAsync(Uri server, CancellationToken ct = default)
    {
        X509Certificate2? presented = null;
        X509Certificate2[] sentChain = [];
        var handler = new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                // Any certificate is accepted for this single request, without the
                // key; it is kept for the check below
                RemoteCertificateValidationCallback = (_, cert, chain, _) =>
                {
                    if (cert != null) presented = new X509Certificate2(cert);
                    if (chain != null) sentChain = chain.ChainElements.Select(e => new X509Certificate2(e.Certificate)).ToArray();
                    return true;
                },
            },
            ConnectTimeout = TimeSpan.FromSeconds(8),
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        var uri = new Uri(server, "/fog/management/other/ca.cert.der");
        byte[] der;
        try
        {
            using var resp = await client.GetAsync(uri, ct);
            if (!resp.IsSuccessStatusCode)
                throw new FogApiException($"The server did not give its certificate authority (error {(int)resp.StatusCode} on {uri.AbsolutePath})");
            der = await resp.Content.ReadAsByteArrayAsync(ct);
        }
        catch (HttpRequestException e)
        {
            throw new FogApiException("Cannot reach the FOG server: " + e.Message);
        }
        X509Certificate2 ca;
        try { ca = X509CertificateLoader.LoadCertificate(der); }
        catch (System.Security.Cryptography.CryptographicException)
        {
            throw new FogApiException("The file given by the server is not a certificate");
        }
        if (presented == null)
            throw new FogApiException("The server did not present a certificate");
        using var check = new X509Chain();
        check.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        check.ChainPolicy.CustomTrustStore.Add(ca);
        check.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        foreach (var c in sentChain) check.ChainPolicy.ExtraStore.Add(c);
        if (!check.Build(presented))
            throw new FogApiException("The server's own certificate is not signed by the authority it gives: do not trust this server");
        if (!presented.MatchesHostname(server.Host))
            throw new FogApiException($"The server's certificate is not made for “{server.Host}”: use the address the FOG server was installed with");
        return ca;
    }

    // Progress of a shrunk copy (fogx-shrink), published by the FOG server under
    // /fogx-status/<image>.json; null if there never was one. Request without
    // the access key (static file, nothing protected).
    public async Task<ShrinkStatus?> GetShrinkStatusAsync(string image, CancellationToken ct = default)
    {
        var uri = new Uri(http.BaseAddress!, "/fogx-status/" + Uri.EscapeDataString(image) + ".json");
        using var resp = await plain.GetAsync(uri, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        if (!resp.IsSuccessStatusCode) throw new FogApiException($"FOG server error {(int)resp.StatusCode}", resp.StatusCode);
        var o = TryParse(await resp.Content.ReadAsStringAsync(ct));
        if (o == null) return null;
        return new ShrinkStatus(Str(o["image"]), Str(o["state"]), Str(o["step"]), Int(o["percent"]), Str(o["message"]),
                                DateTime.TryParse(Str(o["updated"]), out var u) ? u : null);
    }

    static FogTask ToTask(JsonNode n) => new(
        Int(n["id"]), Int(n["hostID"]), Int(n["typeID"]), Int(n["stateID"]), Str(n["name"]),
        double.TryParse(Str(n["percent"]), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var p) ? p : 0,
        Str(n["timeRemaining"]), Str(n["dataCopied"]), Str(n["dataTotal"]),
        Int(n["imageID"]), UtcToLocal(Str(n["stateChangedTime"])), UtcToLocal(Str(n["checkInTime"])));

    // ------------------------------------------------------------ helpers

    async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, path);
        if (body != null)
            req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        HttpResponseMessage resp;
        try
        {
            resp = await http.SendAsync(req, ct);
        }
        catch (HttpRequestException e) when (e.InnerException is System.Security.Authentication.AuthenticationException)
        {
            // Server certificate refused: authority of another server, or server reinstalled
            throw new FogApiException("The server's certificate does not match the authority saved for this server. "
                                      + "If the FOG server was reinstalled, use “Get from server” in Settings and compare the fingerprint");
        }
        catch (HttpRequestException e)
        {
            throw new FogApiException("Cannot reach the FOG server: " + e.Message);
        }
        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                var msg = resp.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "The access key was refused by the FOG server",
                    HttpStatusCode.Forbidden => "The access key does not allow this action",
                    HttpStatusCode.NotFound => "Not found on the FOG server",
                    _ => $"FOG server error {(int)resp.StatusCode}",
                };
                // FOG's error body never contains the token
                var detail = TryParse(text)?["error"]?.ToString();
                throw new FogApiException(detail is { Length: > 0 } ? $"{msg}: {detail}" : msg, resp.StatusCode);
            }
            return TryParse(text);
        }
    }

    static JsonNode? TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text); } catch (JsonException) { return null; }
    }

    static int Int(JsonNode? n) => n is null ? 0 : int.TryParse(n.ToString(), out var v) ? v : 0;
    static long Long(JsonNode? n) => n is null ? 0 : long.TryParse(n.ToString(), out var v) ? v : 0;
    static string Str(JsonNode? n) => n?.ToString() ?? "";

    static FogHost ToHost(JsonNode o) =>
        new(Int(o["id"]), Str(o["name"]), o["imageID"] is null ? null : Int(o["imageID"]), Str(o["kernelArgs"]),
            Str(o["sbenrollvia"]).ToLowerInvariant(), Str(o["primac"]).Trim().ToLowerInvariant());

    static FogImage ToImage(JsonNode o) => new(
        Int(o["id"]), Str(o["name"]), Str(o["path"]), Str(o["description"]),
        UtcToLocal(Str(o["createdTime"])),
        Long(o["srvsize"]),
        Int(o["imagePartitionTypeID"])) { Protected = Int(o["protected"]) == 1 };

    // Date in the state files: ISO with time zone (fogx), or UTC time without zone (FOG database)
    static DateTime? Local(string s, bool utc = false) =>
        s.Length == 0 ? null
        : utc ? UtcToLocal(s)
        : DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? d.LocalDateTime : null;

    // FOG stores its dates in UTC, without a time zone: converted to local time
    static DateTime? UtcToLocal(string s) =>
        DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var d)
            ? DateTime.SpecifyKind(d, DateTimeKind.Utc).ToLocalTime()
            : null;
}
