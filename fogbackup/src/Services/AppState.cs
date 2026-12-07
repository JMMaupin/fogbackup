using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using FogBackup.Models;

namespace FogBackup.Services;

public enum SecureBootStatus { Off, Trusted, Pending, NotTrusted }

// State shared by the screens: the PC as read, the connection to FOG, the host
// and the backups of this PC. Reloaded by RefreshAsync (at startup and on demand).
public sealed class AppState : IDisposable
{
    public Settings Settings { get; private set; } = Demo.On ? Demo.Settings() : Settings.Load();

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
        Pc = Demo.On ? Demo.Pc() : await Task.Run(SystemInspector.Inspect);
        // Wired card on the FOG server's network: that is the one that will boot
        // from the network (FOG's proxy DHCP only answers on that network)
        serverIp = Demo.On ? Demo.ServerAddress : await Task.Run(() => ResolveServer(Settings.Server));
        var wired = WiredNics().ToList();
        fogNic = serverIp == null ? null : wired.FirstOrDefault(n => AddressOn(n, serverIp) != null);
        PrimaryMac = Demo.On ? Demo.Mac : MacOf(fogNic ?? wired.FirstOrDefault());

        var token = Demo.On ? Demo.AccessKey : Settings.ReadToken();
        HasAccessKey = token != null;
        Fog?.Dispose();
        ServerError = null;
        Host = null;
        Backups = [];
        LastTask = null;
        // Server or root authority not set (built without them and not yet
        // entered in Settings): no connection attempt, a clear state instead
        if (!Demo.On && (!Settings.HasServer || !Settings.HasRootCa))
        {
            Fog = null;
            ServerVersion = null;
            ServerError = !Settings.HasServer ? Settings.ServerNotSet : Settings.RootCaNotSet;
            Changed?.Invoke();
            return;
        }
        try
        {
            Fog = Demo.On ? Demo.Client(token) : new FogClient(new Uri(Settings.Server), token, Settings.LoadRootCa());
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

    // ------------------------------------------------------------ network

    // IPv4 address of the FOG server and wired card on its network (read again by each RefreshAsync)
    IPAddress? serverIp;
    NetworkInterface? fogNic;

    // Physical Ethernet cards with a link (cable plugged in)
    static IEnumerable<NetworkInterface> WiredNics() =>
        NetworkInterface.GetAllNetworkInterfaces().Where(n =>
            n.NetworkInterfaceType == NetworkInterfaceType.Ethernet
            && n.OperationalStatus == OperationalStatus.Up
            && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
            && !n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
            && !n.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase));

    static bool WifiUp() => NetworkInterface.GetAllNetworkInterfaces().Any(n =>
        n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && n.OperationalStatus == OperationalStatus.Up);

    static string? MacOf(NetworkInterface? nic)
    {
        var b = nic?.GetPhysicalAddress().GetAddressBytes();
        return b is { Length: 6 } ? string.Join(":", b.Select(x => x.ToString("x2"))) : null;
    }

    static IPAddress? ResolveServer(string server)
    {
        try
        {
            var host = new Uri(server).Host;
            return IPAddress.TryParse(host, out var ip) ? ip
                : Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        }
        catch (Exception) { return null; }
    }

    // IPv4 address of the card on the same subnet as the server, or null
    static UnicastIPAddressInformation? AddressOn(NetworkInterface nic, IPAddress server) =>
        nic.GetIPProperties().UnicastAddresses.FirstOrDefault(u =>
            u.Address.AddressFamily == AddressFamily.InterNetwork && SameSubnet(u.Address, server, u.PrefixLength));

    static bool SameSubnet(IPAddress a, IPAddress b, int prefix)
    {
        var x = a.GetAddressBytes();
        var y = b.GetAddressBytes();
        if (x.Length != 4 || y.Length != 4) return false;
        for (var i = 0; i < 4; i++)
        {
            var bits = Math.Clamp(prefix - 8 * i, 0, 8);
            var mask = (byte)(0xFF << (8 - bits));
            if ((x[i] & mask) != (y[i] & mask)) return false;
        }
        return true;
    }

    // Cable plugged in AND on the FOG server's network. Wi-Fi does not count:
    // the network start goes through the wired card. Without this check, a PC
    // on Wi-Fi with a cable to another network would look ready.
    public ReadinessCheck NetworkCheck()
    {
        if (Demo.On) return Demo.NetworkCheck();
        const string title = "Network cable on the FOG network";
        var wired = WiredNics().ToList();
        var wifi = WifiUp();
        if (wired.Count == 0)
            return new("cable", title, CheckState.Failed, wifi
                ? "Only Wi-Fi is connected: plug in the network cable, the network start needs it"
                : "Network start needs a wired connection: plug in the network cable");
        if (serverIp != null && fogNic == null)
            return new("cable", title, CheckState.Failed,
                $"The wired connection is not on the FOG server's network ({serverIp}): check the cable and the switch");
        var nic = fogNic ?? wired[0];
        var ip = serverIp != null ? AddressOn(nic, serverIp)?.Address : null;
        return new("cable", title, CheckState.Ok,
            nic.Description + (ip != null ? $" · {ip}" : "") + (wifi ? " · Wi-Fi also on (not used for the network start)" : ""));
    }

    // Home screen checks: the PC's ones plus the FOG server and the access key
    public IEnumerable<ReadinessCheck> AllChecks()
    {
        if (Pc != null)
        {
            // The cable check is redone here, with the FOG server's network
            foreach (var c in Pc.Checks) yield return c.Id == "cable" ? NetworkCheck() : c;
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
