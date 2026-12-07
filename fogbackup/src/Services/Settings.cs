using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FogBackup.Services;

// Connection settings for the FOG server, saved by the Settings screen in
// %ProgramData%\FogBackup\settings.json (folder restricted to administrators).
// The access token is encrypted there by Windows (DPAPI, machine scope): it can
// only be decrypted on this PC. It is never displayed nor written to a log.
public sealed class Settings
{
    // Default server address, set at build time (MSBuild property FogServer,
    // written to the assembly as AssemblyMetadata "DefaultFogServer"); empty when
    // built without it: the address is then entered in Settings
    public static string DefaultServer =>
        Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DefaultFogServer")?.Value ?? "";

    public string Server { get; set; } = DefaultServer;
    public int StorageGroupId { get; set; } = 1;
    // Root authority of another server (DER in base64); null = the embedded one
    public string? RootCaBase64 { get; set; }
    public string? RootCaName { get; set; }
    // DPAPI-encrypted token, in base64
    public string? ProtectedToken { get; set; }

    // Old location, in plain text next to the exe: imported then deleted
    public const string PlainTokenFile = "fogbackup.token";

    // Messages shown wherever the connection is tested, when a setting is missing
    public const string ServerNotSet = "FOG server not set: enter its address in Settings";
    public const string RootCaNotSet = "FOG root certificate not set: choose it in Settings";

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("FogBackup/token/v1");

#if DEBUG
    // Tests without administrator rights: user's folder
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FogBackup-dev");
#else
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FogBackup");
#endif

    static string FilePath => Path.Combine(Folder, "settings.json");
    public static string AppFolder => AppContext.BaseDirectory;

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new Settings();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return new Settings();
    }

    public void Save()
    {
        if (Demo.On) return;   // demo mode: no settings file written
        EnsureFolder();
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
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

    // ------------------------------------------------------------ server

    [JsonIgnore]
    public bool HasServer => !string.IsNullOrWhiteSpace(Server);

    // ------------------------------------------------------------ token

    public static bool LooksLikeToken(string? t) => t != null && t.Trim().StartsWith("fog_", StringComparison.Ordinal) && t.Trim().Length > 12;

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
            return LooksLikeToken(t) ? t : null;
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }

    // Plain-text file left next to the exe by a previous version
    public static string PlainTokenPath => Path.Combine(AppFolder, PlainTokenFile);
    public static bool PlainTokenExists => File.Exists(PlainTokenPath);

    // Imports the plain-text file (encrypted, saved), then deletes it
    public bool ImportPlainToken()
    {
        var t = File.ReadAllText(PlainTokenPath).Trim();
        if (!LooksLikeToken(t)) return false;
        SetToken(t);
        Save();
        File.Delete(PlainTokenPath);
        return true;
    }

    // ------------------------------------------------------------ root authority

    const string EmbeddedRootCaResource = "FogBackup.fog-root-ca.cer";

    // Root authority embedded at build time (MSBuild property FogRootCa); absent
    // when built without it: it is then chosen in Settings
    public static bool HasEmbeddedRootCa =>
        Assembly.GetExecutingAssembly().GetManifestResourceInfo(EmbeddedRootCaResource) != null;

    // A root authority is available: chosen in Settings or embedded
    [JsonIgnore]
    public bool HasRootCa => RootCaBase64 != null || HasEmbeddedRootCa;

    public X509Certificate2 LoadRootCa()
    {
        if (RootCaBase64 != null)
            return X509CertificateLoader.LoadCertificate(Convert.FromBase64String(RootCaBase64));
        return EmbeddedRootCa();
    }

    public static X509Certificate2 EmbeddedRootCa()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedRootCaResource)
                      ?? throw new InvalidOperationException(RootCaNotSet);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return X509CertificateLoader.LoadCertificate(ms.ToArray());
    }

    // Loads a certificate (DER or PEM) chosen by the user
    public void SetRootCa(string path)
    {
        var cert = X509CertificateLoader.LoadCertificateFromFile(path);
        RootCaBase64 = Convert.ToBase64String(cert.RawData);
        RootCaName = cert.GetNameInfo(X509NameType.SimpleName, false);
    }

    public void ResetRootCa()
    {
        RootCaBase64 = null;
        RootCaName = null;
    }

    public Settings Clone() => (Settings)MemberwiseClone();
}
