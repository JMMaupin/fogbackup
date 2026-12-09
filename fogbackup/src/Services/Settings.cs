using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace FogBackup.Services;

// A FOG server known to FogBackup: address, root authority, encrypted access
// key, storage group (since 0.8.0, several servers on the network).
public sealed class ServerProfile
{
    // Name shown ("Home", "Travel"); by default the host of the address
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public int StorageGroupId { get; set; } = 1;
    // Root authority of the server (DER in base64); null = the one embedded in the exe
    public string? RootCaBase64 { get; set; }
    public string? RootCaName { get; set; }
    // DPAPI-encrypted token, in base64
    public string? ProtectedToken { get; set; }

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("FogBackup/token/v1");

    [JsonIgnore]
    // "New server" while the address is not set (build without a default server)
    public string DisplayName => Name.Length > 0 ? Name : HasServer ? HostOf(Url) : "New server";

    public static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;

    [JsonIgnore]
    public bool HasServer => Uri.TryCreate(Url, UriKind.Absolute, out var u) && u.Host.Length > 0;

    // ------------------------------------------------------------ token

    [JsonIgnore]
    public bool HasToken => ProtectedToken != null;

    public void SetToken(string token)
    {
        var bytes = Encoding.UTF8.GetBytes(token.Trim());
        try
        {
            ProtectedToken = Convert.ToBase64String(ProtectedData.Protect(bytes, Entropy, DataProtectionScope.LocalMachine));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public void ClearToken() => ProtectedToken = null;

    // null if there is no token or if it cannot be decrypted (settings copied from another PC)
    public string? ReadToken()
    {
        if (Demo.On) return ProtectedToken != null ? Demo.AccessKey : null;
        if (ProtectedToken == null) return null;
        try
        {
            var t = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedToken), Entropy, DataProtectionScope.LocalMachine));
            return Settings.LooksLikeToken(t) ? t : null;
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------ root authority

    // The embedded authority (build property FogRootCa) is only valid for the
    // server the exe was built for (build property FogServer)
    [JsonIgnore]
    public bool UsesBuiltInCa => RootCaBase64 == null && Settings.HasEmbeddedRootCa
                                 && Settings.DefaultServer.Length > 0
                                 && HostOf(Url) == HostOf(Settings.DefaultServer);

    [JsonIgnore]
    public bool HasRootCa => RootCaBase64 != null || UsesBuiltInCa;

    // Without an authority, no connection: a server is never accepted by default
    public X509Certificate2 LoadRootCa() =>
        RootCaBase64 != null ? X509CertificateLoader.LoadCertificate(Convert.FromBase64String(RootCaBase64))
        : UsesBuiltInCa ? Settings.EmbeddedRootCa()
        : throw new InvalidOperationException(Settings.RootCaNotSet);

    public void SetRootCa(X509Certificate2 cert)
    {
        RootCaBase64 = Convert.ToBase64String(cert.RawData);
        RootCaName = cert.GetNameInfo(X509NameType.SimpleName, false);
    }

    // Loads a certificate (DER or PEM) chosen by the user
    public void SetRootCa(string path) => SetRootCa(X509CertificateLoader.LoadCertificateFromFile(path));

    public void ResetRootCa()
    {
        RootCaBase64 = null;
        RootCaName = null;
    }

    // SHA-256 fingerprint of the authority in use, "AB:CD:…"
    [JsonIgnore]
    public string RootCaFingerprint
    {
        get
        {
            if (Demo.On) return Demo.CaFingerprint;
            try { return Settings.Fingerprint(LoadRootCa()); }
            catch (Exception e) when (e is CryptographicException or InvalidOperationException or FormatException) { return "?"; }
        }
    }

    public ServerProfile Clone() => (ServerProfile)MemberwiseClone();
}

// FogBackup settings, saved by the Settings screen in
// %ProgramData%\FogBackup\settings.json (folder restricted to administrators).
// Access tokens are encrypted there by Windows (DPAPI, machine scope): they can
// only be decrypted on this PC, and are never displayed nor written to a log.
public sealed class Settings
{
    // Default server address, set at build time (MSBuild property FogServer,
    // written to the assembly as AssemblyMetadata "DefaultFogServer"); empty when
    // built without it: the address is then entered in Settings
    public static string DefaultServer =>
        Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DefaultFogServer")?.Value ?? "";

    public List<ServerProfile> Servers { get; set; } = [];
    // Name of the server chosen for backups and restores
    public string? Selected { get; set; }
    // Servers the exe was downloaded from and already added (Origin, 0.8.3):
    // a profile removed afterwards is not created again
    public List<string> Origins { get; set; } = [];
    // No settings file on this PC (first start)
    [JsonIgnore] public bool IsNew { get; private set; }

    // Old location, in plain text next to the exe: imported then deleted
    public const string PlainTokenFile = "fogbackup.token";

    // Messages shown wherever the connection is tested, when a setting is missing
    public const string ServerNotSet = "FOG server not set: enter its address in Settings";
    public const string RootCaNotSet = "No certificate authority for this server: use “Get from server” in Settings";

#if DEBUG
    // Tests without administrator rights: user's folder
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FogBackup-dev");
#else
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FogBackup");
#endif

    static string FilePath => Path.Combine(Folder, "settings.json");
    public static string AppFolder => AppContext.BaseDirectory;

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    // Chosen server; the first one if the saved name no longer exists
    [JsonIgnore]
    public ServerProfile Current
    {
        get
        {
            if (Servers.Count == 0) Servers.Add(DefaultProfile());
            return Servers.FirstOrDefault(s => s.DisplayName == Selected) ?? Servers[0];
        }
    }

    // First profile when nothing is saved: the build's server, if any (otherwise
    // its address is entered in Settings)
    static ServerProfile DefaultProfile() => new() { Url = DefaultServer };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return Parse(File.ReadAllText(FilePath));
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) { }
        return new Settings { Servers = [DefaultProfile()], IsNew = true };
    }

    // Settings from before 0.8.0 (a single server, fields at the root) become
    // the first profile, with nothing to enter again
    static Settings Parse(string text)
    {
        var node = JsonNode.Parse(text) as JsonObject ?? throw new JsonException("not an object");
        if (node["Servers"] is JsonArray || node["servers"] is JsonArray)
        {
            var s = node.Deserialize<Settings>(Json) ?? new Settings();
            if (s.Servers.Count == 0) s.Servers.Add(DefaultProfile());
            return s;
        }
        var old = node.Deserialize<ServerProfile>(Json) ?? new ServerProfile();
        old.Url = (node["Server"] ?? node["server"])?.GetValue<string>() ?? DefaultServer;
        // Before 0.8.0 the embedded authority applied to any address: kept
        // explicitly for a server other than the build's one
        if (old.RootCaBase64 == null && HasEmbeddedRootCa && !old.UsesBuiltInCa)
            old.SetRootCa(EmbeddedRootCa());
        return new Settings { Servers = [old], Selected = old.DisplayName };
    }

    public void Save()
    {
        if (Demo.On) return;   // demo mode: no settings file written
        EnsureFolder();
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        IsNew = false;
    }

    // Folder created with restricted rights: administrators and SYSTEM only
    static void EnsureFolder()
    {
        if (Directory.Exists(Folder)) return;
#if DEBUG
        Directory.CreateDirectory(Folder);
#else
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(Folder).Create(sec);
#endif
    }

    // Deep copy: the Settings screen works on a draft
    public Settings Clone() => new() { Servers = Servers.Select(s => s.Clone()).ToList(), Selected = Selected, Origins = [.. Origins], IsNew = IsNew };

    // ------------------------------------------------------------ token

    public static bool LooksLikeToken(string? t) => t != null && t.Trim().StartsWith("fog_", StringComparison.Ordinal) && t.Trim().Length > 12;

    // Plain-text file left next to the exe by a previous version
    public static string PlainTokenPath => Path.Combine(AppFolder, PlainTokenFile);
    public static bool PlainTokenExists => File.Exists(PlainTokenPath);

    // Imports the plain-text file into the given server (encrypted, saved),
    // then deletes it
    public bool ImportPlainToken(ServerProfile into)
    {
        var t = File.ReadAllText(PlainTokenPath).Trim();
        if (!LooksLikeToken(t)) return false;
        into.SetToken(t);
        Save();
        File.Delete(PlainTokenPath);
        return true;
    }

    // ------------------------------------------------------------ root authority

    const string EmbeddedRootCaResource = "FogBackup.fog-root-ca.cer";

    // Root authority embedded at build time (MSBuild property FogRootCa); absent
    // when built without it: it is then fetched from the server in Settings
    public static bool HasEmbeddedRootCa =>
        Assembly.GetExecutingAssembly().GetManifestResourceInfo(EmbeddedRootCaResource) != null;

    public static X509Certificate2 EmbeddedRootCa()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedRootCaResource)
                      ?? throw new InvalidOperationException(RootCaNotSet);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return X509CertificateLoader.LoadCertificate(ms.ToArray());
    }

    // SHA-256 fingerprint, as colon-separated hexadecimal pairs (like openssl)
    public static string Fingerprint(X509Certificate2 cert) =>
        string.Join(":", cert.GetCertHash(HashAlgorithmName.SHA256).Select(b => b.ToString("X2")));
}
