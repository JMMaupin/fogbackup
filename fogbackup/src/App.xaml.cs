using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using FogBackup.Services;

namespace FogBackup;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // English interface: numbers and dates in English format too
        var en = System.Globalization.CultureInfo.GetCultureInfo("en-GB");
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = en;
        System.Globalization.CultureInfo.CurrentCulture = en;
        // Tool mode: "FogBackup.exe --inspect file.json" writes the state of the PC
        // and exits (tests, diagnostics), without opening a window.
        if (e.Args.Length == 2 && e.Args[0] == "--inspect")
        {
            var info = SystemInspector.Inspect();
            var opts = new JsonSerializerOptions { WriteIndented = true };
            opts.Converters.Add(new JsonStringEnumConverter());
            File.WriteAllText(e.Args[1], JsonSerializer.Serialize(info, opts));
            Shutdown(0);
            return;
        }
        // "--check-server file.txt": HTTPS connection test to the FOG server
        if (e.Args.Length == 2 && e.Args[0] == "--check-server")
        {
            string result;
            try
            {
                var s = Settings.Load().Current;
                // Server or root authority not set: say so rather than fail on an empty address
                if (!s.HasServer) throw new InvalidOperationException(Settings.ServerNotSet);
                if (!s.HasRootCa) throw new InvalidOperationException(Settings.RootCaNotSet);
                using var fog = new FogClient(new Uri(s.Url), s.ReadToken(), s.LoadRootCa());
                // Task.Run: no blocking wait on the UI thread
                result = "OK " + Task.Run(() => fog.GetServerVersionAsync()).GetAwaiter().GetResult()
                         + (s.ReadToken() is null ? " (no access key)" : " (access key found)");
                // With a token: an authenticated call (list of images) checks that it is accepted
                if (s.ReadToken() != null)
                {
                    result += $"; access key accepted, {Task.Run(() => fog.ListImagesAsync()).GetAwaiter().GetResult().Count} images visible";
                    // Tasks per host (followed by the home screen) and progress of the shrunk copies
                    foreach (var h in Task.Run(() => fog.ListHostsAsync()).GetAwaiter().GetResult())
                    {
                        var tasks = Task.Run(() => fog.HostTasksAsync(h.Id)).GetAwaiter().GetResult();
                        result += $"\n{h.Name}: {tasks.Count} tasks; last: "
                                  + string.Join(" | ", tasks.Take(3).Select(t => $"#{t.Id} type {t.TypeId} state {t.StateId} image {t.ImageId} at {t.Changed:yyyy-MM-dd HH:mm}"));
                    }
                    if (e.Args.Length == 2 && Environment.GetEnvironmentVariable("FOGBACKUP_SHRINK") is { Length: > 0 } img)
                        result += "\nshrink: " + Task.Run(() => fog.GetShrinkStatusAsync(img)).GetAwaiter().GetResult();
                }
            }
            catch (Exception ex)
            {
                result = "ERROR " + ex.Message;
            }
            File.WriteAllText(e.Args[1], result);
            Shutdown(0);
            return;
        }
        // "--uninstall": uninstallation, started from Windows Settings → Apps (0.9.0)
        if (e.Args is ["--uninstall"])
        {
            if (MessageBox.Show("Remove FogBackup from this PC?\n\nIts settings and access keys stay in "
                                + Settings.Folder + ": a later install finds them again.",
                    "Uninstall FogBackup", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                Installer.Uninstall();
            Shutdown(0);
            return;
        }
        // "--fetch-ca <address> file.txt": authority published by a server, with
        // its fingerprint (what "Get from server" shows), nothing saved
        if (e.Args.Length == 3 && e.Args[0] == "--fetch-ca")
        {
            string result;
            try
            {
                var ca = Task.Run(() => FogClient.FetchServerRootCaAsync(new Uri(e.Args[1]))).GetAwaiter().GetResult();
                result = $"OK {ca.Subject}\nSHA-256 {Settings.Fingerprint(ca)}";
            }
            catch (Exception ex)
            {
                result = "ERROR " + ex.Message;
            }
            File.WriteAllText(e.Args[2], result);
            Shutdown(0);
            return;
        }
        base.OnStartup(e);
        // "--demo": made-up PC and FOG server, nothing changed on this PC (see Demo).
        // "--screenshots <folder>": every screen of the user guide in demo mode,
        // window off screen, then exits
        if (e.Args.Contains("--demo") || e.Args.FirstOrDefault() == "--screenshots")
        {
            Demo.On = true;
            Demo.Reset(new("home"));
        }
        if (e.Args.Length == 2 && e.Args[0] == "--screenshots")
        {
            var shots = new MainWindow
            {
                Left = -4000, Top = -4000, Width = 1100, Height = 860,
                ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            };
            shots.ScreenshotFolder = Path.GetFullPath(e.Args[1]);
            shots.Show();
            return;
        }
        // "--snapshot <screen> file.png": renders a screen to an image (interface
        // check), window off screen, then exits
        if (e.Args.Length == 3 && e.Args[0] == "--snapshot")
        {
            var w = new MainWindow { Left = -4000, Top = -4000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            w.SnapshotRequest = (e.Args[1], e.Args[2]);
            w.Show();
            return;
        }
        // Installed in Program Files (0.9.0): an exe started from anywhere else copies
        // itself there and restarts from there; updates follow (MainWindow)
        SelfManaged = Installer.Enabled(e.Args);
        if (SelfManaged)
        {
            Installer.CleanupOld();
            if (!Installer.IsInstalled)
            {
                try
                {
                    if (Installer.InstallAndRelaunch(FogBackup.MainWindow.AppVersion))
                    {
                        Shutdown(0);
                        return;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                {
                    MessageBox.Show($"FogBackup could not be installed in {Installer.Dir}: {ex.Message}\n\nIt runs from its current folder for now.",
                        "FogBackup", MessageBoxButton.OK, MessageBoxImage.Warning);
                    SelfManaged = false;
                }
            }
            else if (e.Args is ["--installed-from", var from])
                Installer.RemoveDownloadedCopyLater(from);
        }
        new MainWindow().Show();
    }

    // Exe installed in Program Files and kept up to date by itself (Installer, Updater)
    public static bool SelfManaged { get; private set; }
}
