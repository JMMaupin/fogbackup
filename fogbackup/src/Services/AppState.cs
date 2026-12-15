using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using FogBackup.Models;

namespace FogBackup.Services;

public enum SecureBootStatus { Off, Trusted, Pending, NotTrusted }

public enum ServerHealth { Checking, Connected, NoKey, KeyRefused, Unreachable }

// State of a FOG server from the settings, as seen from this PC
public sealed record ServerState(ServerProfile Profile, ServerHealth Health, string Detail = "")
{
    public string Label => Health switch
    {
        ServerHealth.Checking => "checking…",
        ServerHealth.Connected => "connected",
        ServerHealth.NoKey => "no access key",
        ServerHealth.KeyRefused => "access key refused",
        _ => "unreachable",
    };
}

// Task (or Secure Boot enrolment) of this PC found on another server than the
// chosen one: two proxies would answer the same PC, the first one would win
public sealed record TaskElsewhere(ServerProfile Profile, PxeEntry Entry);

// State shared by the screens: the PC as read, the connection to FOG, the host
// and the backups of this PC. Reloaded by RefreshAsync (at startup and on demand).
public sealed class AppState : IDisposable
{
    public Settings Settings { get; private set; } = Demo.On ? Demo.Settings() : Settings.Load();

    // Server chosen for backups and restores
    public ServerProfile Server => Settings.Current;
    // Where the images are, for texts: "the FOG server" with a single server,
    // otherwise the name of the selected server (0.8.2)
    public string Storage => Settings.Servers.Count > 1 ? Server.DisplayName : "the FOG server";

    // State of each server from the settings (left bar), reloaded by RefreshAsync
    public IReadOnlyList<ServerState> Servers { get; private set; } = [];

    // Another server chosen (left bar): saved, then everything is reloaded
    public Task SelectServerAsync(string name)
    {
        Settings.Selected = name;
        Settings.Save();
        return RefreshAsync();
    }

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
    // Address that designates this PC: the primary address of its FOG host, else its
    // first identity adapter (built-in Ethernet, built-in Wi-Fi, USB)
    public string? PrimaryMac { get; private set; }
    // Adapter that starts on the network (wired, never Wi-Fi): the server must
    // recognise it to hand the task to the PC
    public string? BootMac { get; private set; }
    // The network start adapter is a USB adapter the firmware does not start
    // on the network: start from the FogBackup NetBoot key
    public bool NeedsNetBootKey { get; private set; }
    // The key's ISO, served by the server next to FogBackup.exe (HTTP: a
    // browser downloads it without knowing the server's authority)
    public string NetBootIsoUrl => $"http://{ServerProfile.HostOf(Server.Url)}/fogbackup/FogBackup_NetBoot.iso";
    public const string NetBootHowTo =
        "At the restart, start the PC from the FogBackup NetBoot key (FogBackup_NetBoot.iso on a Ventoy key; Secure Boot off): "
        + "its USB network adapter cannot start on the network by itself.";
    // Built-in adapters (Ethernet and Wi-Fi) read at the last RefreshAsync
    public IReadOnlyList<IdentityNic> BuiltInNics => builtIn;
    IReadOnlyList<IdentityNic> builtIn = [];

    // Is a record (primary host address) this PC's? USB adapters do not decide
    // it, except when the host was found through them.
    public bool IsThisPcMac(string? mac) =>
        !string.IsNullOrEmpty(mac)
        && (mac.Equals(PrimaryMac, StringComparison.OrdinalIgnoreCase)
            || builtIn.Any(n => n.Mac.Equals(mac, StringComparison.OrdinalIgnoreCase)));

    // Last backup or restore of this PC in FOG (running or finished): the home
    // screen shows its outcome when back in Windows
    public FogTask? LastTask { get; private set; }

    public event Action? Changed;

    // Backups of all servers (0.11.0): Backups, PCs, Activity, Trash
    Catalog? catalog;
    public Catalog Catalog => catalog ??= new Catalog(this);

    // Copy of a backup to a drive of the PC (0.12.0, "Copy to drive…")
    DriveCopy? driveCopy;
    public DriveCopy DriveCopy => driveCopy ??= new DriveCopy();

    // Copies of the backups on the drives of this PC (0.12.2, Local column of Backups)
    LocalCopies? localCopies;
    public LocalCopies LocalCopies => localCopies ??= new LocalCopies(this);

    public async Task RefreshAsync()
    {
        // Reads the PC off the UI thread (WMI is slow)
        Pc = Demo.On ? Demo.Pc() : await Task.Run(SystemInspector.Inspect);
        // Wired card on the FOG server's network: that is the one that will boot
        // from the network (FOG's proxy DHCP only answers on that network)
        serverIp = Demo.On ? Demo.ServerAddress : await Task.Run(() => ResolveServer(Server.Url));
        var wired = WiredNics().ToList();
        fogNic = serverIp == null ? null : wired.FirstOrDefault(n => AddressOn(n, serverIp) != null);
        // Adapter that will start on the network: the one on the server's network, else
        // the first wired adapter (built-in before USB), even without a cable
        BootMac = Demo.On ? Demo.Mac : MacOf(fogNic ?? wired.FirstOrDefault()) ?? AllWiredMacs().FirstOrDefault();
        // USB network start adapter the firmware cannot start on the network
        // (Surface Pro 7 with an ASIX adapter, 0.12.5): no firmware entry carries
        // its address. The PC must then start from the FogBackup NetBoot key
        // (FOG's iPXE, which drives the adapter itself).
        var bootNic = fogNic ?? wired.FirstOrDefault() ?? PhysicalWiredNics().FirstOrDefault();
        NeedsNetBootKey = !Demo.On && bootNic != null && IsUsb(bootNic) && BootMac is { } bm
                          && !await Task.Run(() => SystemInspector.FirmwareHasEntryFor(bm));
        // Adapters that identify this PC, in the order FOG is asked (0.12.4):
        // built-in Ethernet, built-in Wi-Fi, then the network start adapter and the
        // other USB adapters. A USB adapter moves from one PC to another (and two
        // adapters can carry the same address): it only identifies the PC when no
        // built-in adapter is known to FOG. Without a cable (laptop on Wi-Fi,
        // 0.12.3), the PC is still recognised; backing up and restoring still
        // need the cable (NetworkCheck).
        builtIn = Demo.On ? [] : await Task.Run(SystemInspector.BuiltInNics);
        List<string> candidates = Demo.On ? [Demo.Mac]
            : builtIn.Select(n => n.Mac).Append(BootMac).Concat(AllWiredMacs()).OfType<string>().Distinct().ToList();
        PrimaryMac = candidates.FirstOrDefault();

        var token = Demo.On ? Demo.AccessKey : Server.ReadToken();
        HasAccessKey = token != null;
        // The previous client may still serve a screen (change of server without
        // a change of screen, 0.11.0): released a minute later
        if (Fog is { } previous)
            _ = Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ => previous.Dispose(), TaskScheduler.Default);
        Fog = null;
        ServerError = null;
        Host = null;
        Backups = [];
        LastTask = null;
        // Server or root authority not set (built without them and not yet
        // entered in Settings): no connection attempt, a clear state instead
        if (!Demo.On && (!Server.HasServer || !Server.HasRootCa))
        {
            Fog = null;
            ServerVersion = null;
            ServerError = !Server.HasServer ? Settings.ServerNotSet : Settings.RootCaNotSet;
            Changed?.Invoke();
            _ = RefreshServersAsync();
            return;
        }
        try
        {
            Fog = Demo.On ? Demo.Client(token, Server.Url) : new FogClient(new Uri(Server.Url), token, Server.LoadRootCa());
            ServerVersion = await Fog.GetServerVersionAsync();
            if (HasAccessKey && PrimaryMac != null)
            {
                foreach (var mac in candidates)
                    if ((Host = await Fog.FindHostByMacAsync(mac)) != null)
                    {
                        // The host is designated everywhere by its primary address in FOG
                        PrimaryMac = Host.Mac.Length > 0 ? Host.Mac : mac;
                        break;
                    }
                if (Host != null)
                {
                    Backups = await ListBackupsAsync(Fog, Host);
                    LastTask = await LastImagingTaskAsync();
                }
            }
        }
        catch (FogApiException e)
        {
            ServerError = e.Message;
        }
        catch (Exception e) when (e is UriFormatException or System.Security.Cryptography.CryptographicException or InvalidOperationException)
        {
            ServerError = "Invalid server address or certificate: " + e.Message;
        }
        Changed?.Invoke();
        // In the background: a server that is off (8 s wait) does not delay the screen
        _ = RefreshServersAsync();
    }

    // ------------------------------------------------------------ several servers

    // State of every server from the settings, in parallel (a server that is
    // off does not delay the others; it blocks nothing)
    async Task RefreshServersAsync()
    {
        var profiles = Settings.Servers.ToList();
        Servers = profiles.Select(p => new ServerState(p, ServerHealth.Checking)).ToList();
        Changed?.Invoke();
        try { Servers = await Task.WhenAll(profiles.Select(CheckServerAsync)); }
        catch (Exception e) { Servers = profiles.Select(p => new ServerState(p, ServerHealth.Unreachable, e.Message)).ToList(); }
        Changed?.Invoke();
    }

    async Task<ServerState> CheckServerAsync(ServerProfile p)
    {
        // Chosen server: already read by RefreshAsync
        if (p == Server)
            return ServerError != null ? new(p, ServerError.Contains("refused") ? ServerHealth.KeyRefused : ServerHealth.Unreachable, ServerError)
                 : !HasAccessKey ? new(p, ServerHealth.NoKey)
                 : new(p, ServerHealth.Connected, $"FOG {ServerVersion}");
        if (Demo.On) return new(p, ServerHealth.Connected, "FOG 1.6.1");
        if (!p.HasServer) return new(p, ServerHealth.Unreachable, Settings.ServerNotSet);
        try
        {
            using var fog = ClientFor(p);
            var version = await fog.GetServerVersionAsync();
            if (p.ReadToken() == null) return new(p, ServerHealth.NoKey, $"FOG {version}");
            await fog.CheckAccessKeyAsync();
            return new(p, ServerHealth.Connected, $"FOG {version}");
        }
        catch (FogApiException e) when (e.Status == HttpStatusCode.Unauthorized)
        {
            return new(p, ServerHealth.KeyRefused, e.Message);
        }
        catch (Exception e) when (e is FogApiException or UriFormatException or InvalidOperationException
                                    or System.Security.Cryptography.CryptographicException or TaskCanceledException)
        {
            return new(p, ServerHealth.Unreachable, e.Message);
        }
    }

    // Client for a server from the settings (other than the chosen one), to dispose after use
    // PC known to another server of the settings ("New PC", 0.8.4): its host
    // there, read with that server's key. A server without a key or
    // unreachable is skipped. First found, in the order of the settings.
    public async Task<(ServerProfile Profile, FogHost Host)?> FindHostElsewhereAsync(string mac)
    {
        if (Demo.On) return null;
        foreach (var p in Settings.Servers.Where(p => p != Server && p.HasToken && p.HasRootCa))
        {
            try
            {
                using var fog = ClientFor(p);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                if (await fog.FindHostByMacAsync(mac, cts.Token) is { } h) return (p, h);
            }
            catch (Exception e) when (e is FogApiException or System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException) { }
        }
        return null;
    }

    // Images of this PC on the selected server: "<name>-os-…" (fogx),
    // "<name>-osdata-…" (fogx with data partitions) and "<name>-win-…" (C: only),
    // <name> being the FOG host name or the Windows one (images made by hand)
    async Task<IReadOnlyList<FogImage>> ListBackupsAsync(FogClient fog, FogHost host)
    {
        var names = new[] { host.Name, Pc is { } pc ? Operations.FogHostName(pc.ComputerName) : host.Name }.Distinct();
        return (await fog.ListImagesAsync())
            .Where(i => names.Any(n => i.Name.StartsWith(n + "-os-", StringComparison.OrdinalIgnoreCase)
                                       || i.Name.StartsWith(n + "-osdata-", StringComparison.OrdinalIgnoreCase)
                                       || i.Name.StartsWith(n + "-win-", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(i => i.Created ?? DateTime.MinValue)
            .ToList();
    }

    // Rereads this PC's backups (0.11.4): a copy or a put back from the trash
    // creates an image record that the list read at start-up does not know;
    // the Restore screen must see the server as it is
    public async Task ReloadBackupsAsync()
    {
        if (Fog is not { } fog || Host is not { } host) return;
        Backups = await ListBackupsAsync(fog, host);
        Changed?.Invoke();
    }

    public static FogClient ClientFor(ServerProfile p) =>
        Demo.On ? Demo.Client(Demo.AccessKey, p.Url) : new FogClient(new Uri(p.Url), p.ReadToken(), p.LoadRootCa());

    // Guard before any task: does this PC already have a task (or a Secure Boot
    // enrolment) on another server? Read from each reachable server's pxe.json,
    // without the access key. An unreachable server blocks nothing.
    // pcMacs: addresses of the target PC (by default, every wired card of this PC)
    public async Task<TaskElsewhere?> FindTaskElsewhereAsync(IReadOnlyCollection<string>? pcMacs = null)
    {
        if (Demo.On) return null;
        var macs = pcMacs?.Select(m => m.ToLowerInvariant()).ToHashSet() ?? AllWiredMacs().ToHashSet();
        if (pcMacs == null)
            foreach (var m in builtIn.Select(n => n.Mac).Append(PrimaryMac).Append(BootMac).OfType<string>()) macs.Add(m);
        var found = await Task.WhenAll(Settings.Servers.Where(p => p != Server && p.HasServer).Select(async p =>
        {
            try
            {
                using var fog = ClientFor(p);
                var entry = (await fog.GetPxeProfilesAsync()).FirstOrDefault(e => e.IsPending && macs.Contains(e.Mac));
                return entry == null ? null : new TaskElsewhere(p, entry);
            }
            catch (Exception e) when (e is FogApiException or UriFormatException or InvalidOperationException
                                        or System.Security.Cryptography.CryptographicException or TaskCanceledException)
            {
                return null;
            }
        }));
        return found.FirstOrDefault(f => f != null);
    }

    // Cancels on the other server the task found by FindTaskElsewhereAsync
    // (its access key is needed)
    public static async Task CancelElsewhereAsync(TaskElsewhere t)
    {
        if (t.Profile.ReadToken() == null)
            throw new FogApiException($"No access key for {t.Profile.DisplayName}: cancel the task on that server");
        using var fog = ClientFor(t.Profile);
        var host = await fog.FindHostByMacAsync(t.Entry.Mac)
                   ?? throw new FogApiException($"{t.Entry.Host} not found on {t.Profile.DisplayName}");
        await fog.CancelHostTaskAsync(host.Id);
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

    // Physical Ethernet adapters, plugged in or not. Bluetooth (personal area network)
    // also reports itself as Ethernet: left out (0.12.3). An adapter disabled
    // in Windows does not appear at all.
    // .NET also lists Windows' internal layers, of Ethernet type and
    // often "Up": "WAN Miniport (IP)" and others (no MAC address), and
    // the filters attached to each adapter ("Ethernet-QoS Packet Scheduler-0000",
    // same MAC as the adapter). Without this sorting, a laptop on Wi-Fi looked
    // wired (seen on a laptop, 0.12.3).
    // Order (0.12.4): built-in adapters first, then USB (dock, adapter).
    // Wi-Fi is never part of it, even when its driver reports Ethernet.
    static IEnumerable<NetworkInterface> PhysicalWiredNics() =>
        NetworkInterface.GetAllNetworkInterfaces().Where(n =>
            n.NetworkInterfaceType == NetworkInterfaceType.Ethernet
            && MacOf(n) != null
            && !FilterLayer.IsMatch(n.Name)
            && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
            && !n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
            && !n.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
            && !n.Description.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
            && !SystemInspector.IsWifiName(n.Description))
        .OrderBy(IsUsb);

    // Adapter on the USB bus? Read from the registry (the adapter's Plug and Play
    // identifier), readable without administrator rights
    static bool IsUsb(NetworkInterface n)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Control\Network\{{4D36E972-E325-11CE-BFC1-08002BE10318}}\{n.Id}\Connection");
            return (k?.GetValue("PnPInstanceId") as string)?.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) == true;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { return false; }
    }

    // Name of a filter bound to a card: "<card>-<filter>-0000"
    static readonly System.Text.RegularExpressions.Regex FilterLayer = new(@"-\d{4}$");

    // Physical Ethernet cards with a link (cable plugged in)
    internal static IEnumerable<NetworkInterface> WiredNics() =>
        PhysicalWiredNics().Where(n => n.OperationalStatus == OperationalStatus.Up);

    // MAC addresses of every physical Ethernet card, plugged in or not (for the
    // guard: a PC may start from another card than this one)
    public static IEnumerable<string> AllWiredMacs() =>
        PhysicalWiredNics().Select(MacOf).OfType<string>().Distinct();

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
        var detail = nic.Description + (ip != null ? $" · {ip}" : "") + (wifi ? " · Wi-Fi also on (not used for the network start)" : "");
        // A warning, not a blocker: the backup works through the NetBoot key
        if (NeedsNetBootKey)
            return new("cable", title, CheckState.Warning,
                $"{detail}. USB network adapter: this PC cannot start on the network by itself. "
                + $"Start it from the FogBackup NetBoot key ({NetBootIsoUrl}, on a Ventoy key; Secure Boot off)");
        return new("cable", title, CheckState.Ok, detail);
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

    public void Dispose()
    {
        catalog?.Dispose();
        Fog?.Dispose();
    }
}
