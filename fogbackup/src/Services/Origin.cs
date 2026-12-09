using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace FogBackup.Services;

// FOG server the exe was downloaded from (0.8.3). The browser, like
// Get-FogBackup.bat, records the download address in the file's hidden
// "Zone.Identifier" stream (HostUrl= line). At startup this server is added to
// the settings and selected, once per server: a profile removed afterwards does
// not come back. Its authority is taken without asking for the fingerprint: the
// exe comes from that same server, so trusting it for the program already
// means trusting it for the authority. Only the access key is left to enter.
public static class Origin
{
    // Path under which each server serves FogBackup (publish-vm.sh)
    const string ServedPath = "/fogbackup/";

    // Download address of the exe, when it points to a FOG server
    public static Uri? DownloadedFrom()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe == null) return null;
            var stream = exe + ":Zone.Identifier";
            if (!File.Exists(stream)) return null;
            foreach (var line in File.ReadLines(stream))
            {
                if (!line.StartsWith("HostUrl=", StringComparison.OrdinalIgnoreCase)) continue;
                if (Uri.TryCreate(line[8..].Trim(), UriKind.Absolute, out var u)
                    && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
                    && u.AbsolutePath.StartsWith(ServedPath, StringComparison.OrdinalIgnoreCase))
                    return u;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
        return null;
    }

    // Adds (or selects) the origin server; returns its name when it was added
    // or selected, null otherwise. On failure (server unreachable) nothing is
    // remembered: new attempt at the next start.
    public static async Task<string?> AdoptAsync(Settings settings)
    {
        if (Demo.On) return null;
        var from = DownloadedFrom();
        if (from == null) return null;
        var host = from.Host;
        if (settings.Origins.Contains(host, StringComparer.OrdinalIgnoreCase)) return null;

        var existing = settings.Servers.FirstOrDefault(p => string.Equals(ServerProfile.HostOf(p.Url), host, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            settings.Origins.Add(host);
            settings.Selected = existing.DisplayName;
            settings.Save();
            return existing.DisplayName;
        }

        var profile = new ServerProfile { Url = $"https://{host}/fog" };
        try
        {
            if (!profile.UsesBuiltInCa)
                profile.SetRootCa(await FogClient.FetchServerRootCaAsync(new Uri(profile.Url)));
        }
        catch (Exception e) when (e is FogApiException or HttpRequestException or TaskCanceledException) { return null; }
        profile.Name = UniqueName(settings, await ServerNameAsync(from) ?? host);

        // First start on this PC: the default profile, never saved, gives way
        // to the origin server
        if (settings.IsNew) settings.Servers.Clear();
        settings.Servers.Add(profile);
        settings.Origins.Add(host);
        settings.Selected = profile.DisplayName;
        settings.Save();
        return profile.DisplayName;
    }

    // Name announced by the server ("server" field of version.json, written by
    // publish-vm.sh), otherwise null
    static async Task<string?> ServerNameAsync(Uri from)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var json = JsonNode.Parse(await http.GetStringAsync(new Uri(from, "version.json")));
            var name = json?["server"]?.GetValue<string>()?.Trim();
            return string.IsNullOrEmpty(name) ? null : name;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    static string UniqueName(Settings s, string name)
    {
        var n = name;
        for (var i = 2; s.Servers.Any(p => p.DisplayName == n); i++) n = $"{name} {i}";
        return n;
    }
}
