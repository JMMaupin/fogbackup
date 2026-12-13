using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace FogBackup.Services;

// Installation in Program Files (0.9.0). A FogBackup started anywhere else
// (Desktop, Downloads) copies itself there, adds its shortcuts and its entry in
// Windows Settings → Apps, restarts from there, then deletes the downloaded
// copy (replaced by the Desktop shortcut). Settings stay in
// %ProgramData%\FogBackup. The process already has administrator rights
// (manifest): nothing more to ask for.
public static class Installer
{
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FogBackup");
    public static string Exe => Path.Combine(Dir, "FogBackup.exe");
    const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\FogBackup";
    // Start menu of all users; Desktop of the user who starts FogBackup (by design)
    static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "FogBackup.lnk");
    static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "FogBackup.lnk");

    static string? Current => Environment.ProcessPath;

    public static bool IsInstalled =>
        Current != null && string.Equals(Path.GetFullPath(Current), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase);

    // Installation and updates are on for a Release exe started without any option
    // (or restarted by the installation), outside the publish/ folder of the
    // development repository; any option, such as "--portable", turns them off
    public static bool Enabled(string[] args)
    {
#if DEBUG
        return false;
#else
        if (Demo.On || Current == null) return false;
        if (!(args.Length == 0 || args is ["--installed-from", _])) return false;
        var dir = Path.GetDirectoryName(Current)!;
        return !File.Exists(Path.Combine(dir, "..", "src", "FogBackup.csproj"));
#endif
    }

    // Copies to Program Files and restarts from there; true if this process must
    // exit
    public static bool InstallAndRelaunch(string version)
    {
        if (IsInstalled || Current == null) return false;
        Directory.CreateDirectory(Dir);
        var tmp = Exe + ".new";
        // File.Copy keeps the Zone.Identifier stream: the origin server (Origin)
        // stays readable by the installed copy
        File.Copy(Current, tmp, overwrite: true);
        ReplaceExe(tmp);
        RefreshShortcutsAndEntry(version);
        Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = false, ArgumentList = { "--installed-from", Current } });
        return true;
    }

    // Replaces the installed exe with newFile. A running exe cannot be
    // overwritten, but it can be renamed: the old one becomes .old, deleted at
    // the next start (CleanupOld)
    public static void ReplaceExe(string newFile)
    {
        // .old only: newFile is precisely the .new (0.9.0 deleted it here)
        CleanupOld(includeNew: false);
        if (File.Exists(Exe))
            File.Move(Exe, Exe + ".old" + (File.Exists(Exe + ".old") ? Environment.TickCount64.ToString() : ""));
        File.Move(newFile, Exe);
    }

    // Version replaced by the update that has just happened, otherwise null.
    // Read before CleanupOld: the old exe (.old) carries its version, and it
    // only exists between the replacement and the next start. Also works for
    // an update made by a version that does not report it (0.11.7); nothing is
    // written to know it (0.11.8).
    public static string? PreviousVersion(string current)
    {
        if (!Directory.Exists(Dir) || !Version.TryParse(current, out var now)) return null;
        Version? best = null;
        foreach (var f in Directory.EnumerateFiles(Dir, "FogBackup.exe.old*"))
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(f).ProductVersion?.Split('+')[0];
                if (Version.TryParse(v, out var x) && x < now && (best == null || x > best)) best = x;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return best?.ToString(best.Build < 0 ? 2 : 3);
    }

    // At start: old exes (.old) and an interrupted download (.new)
    public static void CleanupOld(bool includeNew = true)
    {
        if (!Directory.Exists(Dir)) return;
        var files = Directory.EnumerateFiles(Dir, "FogBackup.exe.old*");
        if (includeNew) files = files.Concat(Directory.EnumerateFiles(Dir, "FogBackup.exe.new"));
        foreach (var f in files.ToList())
            try { File.Delete(f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // still running: next time
    }

    // Downloaded copy, after the installation: deleted if it is identical to the
    // installed exe (the process that started it takes a moment to exit)
    public static void RemoveDownloadedCopyLater(string path) => Task.Run(async () =>
    {
        try
        {
            if (!File.Exists(path) || Path.GetDirectoryName(Path.GetFullPath(path))!.Equals(Dir, StringComparison.OrdinalIgnoreCase)
                || !Hash(path).SequenceEqual(Hash(Exe)))
                return;
            for (var i = 0; i < 20 && File.Exists(path); i++)
            {
                try { File.Delete(path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(500); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    });

    static byte[] Hash(string path)
    {
        using var s = File.OpenRead(path);
        return SHA256.HashData(s);
    }

    // Shortcuts (Start menu, Desktop) and entry in Windows Settings → Apps, set
    // at installation and at every update (the Desktop shortcut comes back even
    // if it was removed: by design)
    public static void RefreshShortcutsAndEntry(string version)
    {
        foreach (var link in new[] { StartMenuLink, DesktopLink })
            try { CreateShortcut(link); }
            catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException) { }
        using var key = Registry.LocalMachine.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "FogBackup");
        key.SetValue("DisplayVersion", version);
        key.SetValue("Publisher", "FogBackup");
        key.SetValue("DisplayIcon", Exe);
        key.SetValue("InstallLocation", Dir);
        key.SetValue("UninstallString", $"\"{Exe}\" --uninstall");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        if (File.Exists(Exe))
            key.SetValue("EstimatedSize", (int)(new FileInfo(Exe).Length / 1024), RegistryValueKind.DWord);
    }

    // "FogBackup.exe --uninstall" (Windows Settings → Apps): shortcuts, entry and
    // folder removed; settings and access keys kept
    public static void Uninstall()
    {
        foreach (var link in new[] { StartMenuLink, DesktopLink })
            try { File.Delete(link); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        // The running exe cannot delete itself: cmd waits for it to exit
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 4 127.0.0.1 >nul & rmdir /s /q \"{Dir}\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
        });
    }

    static void CreateShortcut(string path)
    {
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(Exe);
        link.SetWorkingDirectory(Dir);
        link.SetDescription("Back up and restore this PC with FOG");
        link.SetIconLocation(Exe, 0);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ((IPersistFile)link).Save(path, true);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
