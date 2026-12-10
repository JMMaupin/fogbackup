namespace FogBackup.Services;

// Kernel arguments of a FOG host ("Host Kernel Arguments"): a list of
// key=value separated by spaces. Several mechanisms write there:
//   fogx=os          fogx backup (Windows + system partitions)
//   fogx_wipe=1      wipe for a single restore (removed afterwards)
//   fogx_pxe=…       network boot profile (fogx-pxe-sync on the FOG server)
//   sbmokpw=…        password of a Secure Boot enrolment set by earlier
//                    versions: FogBackup and fogx-clear-wipe remove it
//   fogx_data=…      GUIDs of the data partitions to add to ONE backup
//                    (removed afterwards)
//   fogx_restore_data=1  also restore the image's data partitions,
//                    for ONE restore (removed afterwards)
//   fogx_disk=…      identifier of the Windows disk (permanent): fogx
//                    prefers it to the first disk found by FOS
// Each operation only touches its own keys and keeps the others.
public static class HostArgs
{
    public const string Fogx = "fogx";
    public const string Wipe = "fogx_wipe";
    public const string Pxe = "fogx_pxe";
    public const string MokPassword = "sbmokpw";
    public const string Data = "fogx_data";
    public const string RestoreData = "fogx_restore_data";
    public const string Disk = "fogx_disk";

    // One-shot arguments of a backup or a restore: removed at the start of each
    // operation (the FOG server's safeguard, fogx-clear-wipe, also removes them
    // from any host without a running task)
    public static string ClearOneShot(string args) =>
        Set(Set(Set(args, Wipe, null), Data, null), RestoreData, null);

    // Network boot profile through the signed chain (Secure Boot)
    public const string PxeSecureBoot = "secureboot";

    public static string? Get(string args, string key) =>
        Tokens(args).Select(t => t.Split('=', 2)).Where(p => p[0] == key).Select(p => p.Length > 1 ? p[1] : "").FirstOrDefault();

    // Sets key=value (replaces the old value), or removes the key if value is null
    public static string Set(string args, string key, string? value)
    {
        var kept = Tokens(args).Where(t => t != key && !t.StartsWith(key + "=", StringComparison.Ordinal));
        return string.Join(' ', value == null ? kept : kept.Append($"{key}={value}"));
    }

    static IEnumerable<string> Tokens(string args) => args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
