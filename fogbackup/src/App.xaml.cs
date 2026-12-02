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
                var s = Settings.Load();
                // Server or root authority not set: say so rather than fail on an empty address
                if (!s.HasServer) throw new InvalidOperationException(Settings.ServerNotSet);
                if (!s.HasRootCa) throw new InvalidOperationException(Settings.RootCaNotSet);
                using var fog = new FogClient(new Uri(s.Server), s.ReadToken(), s.LoadRootCa());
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
        base.OnStartup(e);
        // "--snapshot <screen> file.png": renders a screen to an image (interface
        // check), window off screen, then exits
        if (e.Args.Length == 3 && e.Args[0] == "--snapshot")
        {
            var w = new MainWindow { Left = -4000, Top = -4000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            w.SnapshotRequest = (e.Args[1], e.Args[2]);
            w.Show();
            return;
        }
        new MainWindow().Show();
    }
}
