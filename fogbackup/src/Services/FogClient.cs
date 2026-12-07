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
public sealed record FogHost(int Id, string Name, int? ImageId, string KernelArgs, string SbEnrollVia = "")
{
    public bool TrustsFog => SbEnrollVia is "mok" or "db" or "trusted";
}

// Network boot profile of a PC as seen by the FOG server (fogx-pxe-sync, /fogx-status/pxe.json)
public sealed record PxeEntry(string Mac, string Host, string Profile);

// PartitionTypeId: 1 = whole disk (Everything, fogx), N+2 = "Partition N only"
public sealed record FogImage(int Id, string Name, string Path, string Description, DateTime? Created, long ServerBytes, int PartitionTypeId);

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
        (http, plain) = Clients(server, token, handler);
    }

    // Demo mode: the FOG server is answered in memory (Demo)
    public FogClient(Uri server, string? token, HttpMessageHandler handler) =>
        (http, plain) = Clients(server, token, handler);

    static (HttpClient Http, HttpClient Plain) Clients(Uri server, string? token, HttpMessageHandler handler)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri(server.ToString().TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
        var plain = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(token))
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        return (http, plain);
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

    public async Task<IReadOnlyList<FogImage>> ListImagesAsync(CancellationToken ct = default)
    {
        var page = await SendAsync(HttpMethod.Get, "image?start=0&length=1000", null, ct);
        return page?["data"]?.AsArray().Select(n => ToImage(n!)).ToList() ?? [];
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
    public async Task<IReadOnlyList<PxeEntry>> GetPxeProfilesAsync(CancellationToken ct = default)
    {
        var uri = new Uri(http.BaseAddress!, "/fogx-status/pxe.json");
        using var resp = await plain.GetAsync(uri, ct);
        if (!resp.IsSuccessStatusCode) return [];
        var o = TryParse(await resp.Content.ReadAsStringAsync(ct));
        return o?["hosts"]?.AsArray().Select(n => new PxeEntry(Str(n!["mac"]).ToLowerInvariant(), Str(n["host"]), Str(n["profile"])))
                   .ToList() ?? [];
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
            Str(o["sbenrollvia"]).ToLowerInvariant());

    static FogImage ToImage(JsonNode o) => new(
        Int(o["id"]), Str(o["name"]), Str(o["path"]), Str(o["description"]),
        UtcToLocal(Str(o["createdTime"])),
        Long(o["srvsize"]),
        Int(o["imagePartitionTypeID"]));

    // FOG stores its dates in UTC, without a time zone: converted to local time
    static DateTime? UtcToLocal(string s) =>
        DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var d)
            ? DateTime.SpecifyKind(d, DateTimeKind.Utc).ToLocalTime()
            : null;
}
