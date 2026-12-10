using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FogBackup.Services;

// Mandatory update (0.9.0): at start and when the server changes, FogBackup
// reads version.json from the selected server (the same /fogbackup/ folder as
// Get-FogBackup.bat) over HTTPS, with the authority saved for that server: only
// the real server can provide the exe, which runs as administrator. Newer than
// this version: downloaded, SHA-256 fingerprint checked, put in place of the
// installed exe, then restart. Never back to an older version (server not yet
// up to date).
public static class Updater
{
    public sealed record Offer(string Version, string Sha256, long Bytes, Uri Exe);

    static Version? Parse(string? v) => Version.TryParse((v ?? "").Split('+')[0], out var x) ? x : null;

    static Uri Folder(ServerProfile p) => new($"https://{ServerProfile.HostOf(p.Url)}/fogbackup/");

    // Newer version published on this server, otherwise null
    public static async Task<Offer?> CheckAsync(ServerProfile p, string current, CancellationToken ct)
    {
        if (Demo.On || !p.HasRootCa) return null;
        using var http = FogClient.PinnedClient(p.LoadRootCa(), TimeSpan.FromSeconds(8));
        var json = JsonNode.Parse(await http.GetStringAsync(new Uri(Folder(p), "version.json"), ct));
        var version = json?["version"]?.GetValue<string>();
        var sha = json?["sha256"]?.GetValue<string>();
        var bytes = json?["bytes"]?.GetValue<long>() ?? 0;
        var mine = Parse(current);
        var theirs = Parse(version);
        if (mine == null || theirs == null || theirs <= mine || string.IsNullOrEmpty(sha)) return null;
        return new Offer(version!.Split('+')[0], sha.ToLowerInvariant(), bytes, new Uri(Folder(p), "FogBackup.exe"));
    }

    // Downloads, checks the fingerprint, replaces the installed exe and its
    // shortcuts. progress: part downloaded (0 to 1)
    public static async Task InstallAsync(ServerProfile p, Offer offer, IProgress<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Installer.Dir);
        var tmp = Installer.Exe + ".new";
        using var http = FogClient.PinnedClient(p.LoadRootCa(), TimeSpan.FromMinutes(15));
        using (var resp = await http.GetAsync(offer.Exe, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = File.Create(tmp))
            {
                var buf = new byte[1 << 20];
                long done = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    sha.AppendData(buf, 0, n);
                    done += n;
                    if (offer.Bytes > 0) progress.Report(Math.Min(1, (double)done / offer.Bytes));
                }
            }
            var got = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            if (got != offer.Sha256)
            {
                File.Delete(tmp);
                throw new InvalidDataException("The downloaded FogBackup does not match the fingerprint published by the server: nothing was replaced");
            }
        }
        Installer.ReplaceExe(tmp);
        Installer.RefreshShortcutsAndEntry(offer.Version);
    }

    // Errors that simply leave the current version in place
    public static bool IsExpected(Exception e) =>
        e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException
            or InvalidDataException or JsonException or InvalidOperationException or FormatException;
}
