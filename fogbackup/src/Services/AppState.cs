using System.Net.NetworkInformation;
using FogBackup.Models;

namespace FogBackup.Services;

public enum SecureBootStatus { Off, Trusted, Pending, NotTrusted }

// State shared by the screens: the PC as read, the connection to FOG, the host
// and the backups of this PC. Reloaded by RefreshAsync (at startup and on demand).
public sealed class AppState : IDisposable
{
    public Settings Settings { get; private set; } = Settings.Load();

    // Settings saved by the Settings screen
    public Task ApplySettingsAsync(Settings s)
    {
        Settings = s;
        return RefreshAsync();
    }
    public PcInfo? Pc { get; private set; }
    public FogClient? Fog { get; private set; }
    public string? ServerVersion { get; private set; }
    public string? ServerError { get; private set; }
    public bool HasAccessKey { get; private set; }
    public FogHost? Host { get; private set; }
    public IReadOnlyList<FogImage> Backups { get; private set; } = [];
    public string? PrimaryMac { get; private set; }

    // Last backup or restore of this PC in FOG (running or finished): the home
    // screen shows its outcome when back in Windows
    public FogTask? LastTask { get; private set; }

    public event Action? Changed;

    public async Task RefreshAsync()
    {
        // Reads the PC off the UI thread (WMI is slow)
        Pc = await Task.Run(SystemInspector.Inspect);
        PrimaryMac = FindWiredMac();

        var token = Settings.ReadToken();
        HasAccessKey = token != null;
        Fog?.Dispose();
        ServerError = null;
        Host = null;
        Backups = [];
        LastTask = null;
        // Server or root authority not set (built without them and not yet
        // entered in Settings): no connection attempt, a clear state instead
        if (!Settings.HasServer || !Settings.HasRootCa)
        {
            Fog = null;
            ServerVersion = null;
            ServerError = !Settings.HasServer ? Settings.ServerNotSet : Settings.RootCaNotSet;
            Changed?.Invoke();
            return;
        }
        try
        {
            Fog = new FogClient(new Uri(Settings.Server), token, Settings.LoadRootCa());
            ServerVersion = await Fog.GetServerVersionAsync();
            if (HasAccessKey && PrimaryMac != null)
            {
                Host = await Fog.FindHostByMacAsync(PrimaryMac);
                if (Host != null)
                {
                    // Images of this PC: "<name>-os-…" (fogx), "<name>-osdata-…" (fogx with
                    // data partitions) and "<name>-win-…" (C: only), <name> being
                    // the FOG host name or the Windows one (images made by hand)
                    var names = new[] { Host.Name, Operations.FogHostName(Pc.ComputerName) }.Distinct();
                    Backups = (await Fog.ListImagesAsync())
                        .Where(i => names.Any(n => i.Name.StartsWith(n + "-os-", StringComparison.OrdinalIgnoreCase)
                                                   || i.Name.StartsWith(n + "-osdata-", StringComparison.OrdinalIgnoreCase)
                                                   || i.Name.StartsWith(n + "-win-", StringComparison.OrdinalIgnoreCase)))
                        .OrderByDescending(i => i.Created ?? DateTime.MinValue)
                        .ToList();
                    LastTask = await LastImagingTaskAsync();
                }
            }
        }
        catch (FogApiException e)
        {
            ServerError = e.Message;
        }
        catch (Exception e) when (e is UriFormatException or System.Security.Cryptography.CryptographicException)
        {
            ServerError = "Invalid server address or certificate: " + e.Message;
        }
        Changed?.Invoke();
    }

    // Reloads only the last task (followed by the home screen, without reading the PC again)
    public async Task RefreshLastTaskAsync()
    {
        if (Fog == null || Host == null) return;
        try
        {
            var t = await LastImagingTaskAsync();
            if (t != LastTask)
            {
                LastTask = t;
                Changed?.Invoke();
            }
        }
        catch (FogApiException) { }
    }

    async Task<FogTask?> LastImagingTaskAsync() =>
        (await Fog!.HostTasksAsync(Host!.Id))
            .FirstOrDefault(t => t.TypeId is FogClient.TaskDeploy or FogClient.TaskCapture);

    // MAC address of the connected Ethernet adapter (the one that will boot from the network)
    static string? FindWiredMac()
    {
        var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
            n.NetworkInterfaceType == NetworkInterfaceType.Ethernet
            && n.OperationalStatus == OperationalStatus.Up
            && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
            && !n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
            && !n.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase));
        var b = nic?.GetPhysicalAddress().GetAddressBytes();
        return b is { Length: 6 } ? string.Join(":", b.Select(x => x.ToString("x2"))) : null;
    }

    // Home screen checks: the PC's ones plus the FOG server and the access key
    public IEnumerable<ReadinessCheck> AllChecks()
    {
        if (Pc != null)
        {
            foreach (var c in Pc.Checks) yield return c;
            yield return SecureBootCheck();
        }
        yield return ServerError == null && ServerVersion != null
            ? new ReadinessCheck("server", "FOG server reachable", CheckState.Ok, $"FOG {ServerVersion}")
            : new ReadinessCheck("server", "FOG server reachable", CheckState.Failed, ServerError ?? "Not checked yet");
        yield return HasAccessKey
            ? new ReadinessCheck("key", "Access key set", CheckState.Ok)
            : new ReadinessCheck("key", "Access key set", CheckState.Failed,
                Settings.PlainTokenExists ? "A key file was found: import it in Settings" : "Enter the access key in Settings");
    }

    // Secure Boot: without it, nothing to do; with it, this PC must have trusted
    // FOG once (enrolment of its key, "Trust FOG" panel of the home screen)
    public SecureBootStatus SecureBoot =>
        Pc?.SecureBootOn != true ? SecureBootStatus.Off
        : Host?.TrustsFog == true ? SecureBootStatus.Trusted
        : Host?.SbEnrollVia == "mok-pending" ? SecureBootStatus.Pending
        : SecureBootStatus.NotTrusted;

    ReadinessCheck SecureBootCheck() => SecureBoot switch
    {
        SecureBootStatus.Off => new("secureboot", "Secure Boot", CheckState.Ok, "Off"),
        SecureBootStatus.Trusted => new("secureboot", "Secure Boot", CheckState.Ok, "On, FOG trusted by this PC"),
        SecureBootStatus.Pending => new("secureboot", "Secure Boot", CheckState.Failed, "Confirm the blue screen step (see above)"),
        _ => new("secureboot", "Secure Boot", CheckState.Failed, "On: this PC must trust FOG once (see above)"),
    };

    public bool ReadyToBackUp => AllChecks().All(c => c.State != CheckState.Failed);

    public void Dispose() => Fog?.Dispose();
}
