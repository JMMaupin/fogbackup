using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using FogBackup.Services;
using FogBackup.Views;

namespace FogBackup;

// "--screenshots <folder>": every screen of the user guide, in demo mode (made-up
// PC and FOG server, see Demo), saved as PNG files, then FogBackup exits.
// Run again after any change to the interface: the guide stays up to date.
static class DemoScreenshots
{
    public static async Task RunAsync(MainWindow w, AppState state, string folder)
    {
        Directory.CreateDirectory(folder);

        async Task Scene(Demo.Scene scene, string page = "home")
        {
            Demo.Reset(scene);
            await state.RefreshAsync();
            w.Navigate(page);
            await Settle();
        }

        async Task Shot(string name)
        {
            await Settle();
            w.SaveSnapshot(Path.Combine(folder, name + ".png"));
        }

        // Screens that read FOG when they open: a short wait, then idle UI
        async Task Settle(int ms = 1500)
        {
            await Task.Delay(ms);
            await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        // Home and its banners
        await Scene(new("home"));
        await Shot("home");
        await Scene(new("finished", LastTaskState: FogTask.Complete, LastTaskMinutesAgo: 25));
        await Shot("home-backup-finished");
        await Scene(new("waiting", LastTaskState: FogTask.Queued, LastTaskMinutesAgo: 3));
        await Shot("home-backup-waiting");
        await Scene(new("failed", LastTaskState: FogTask.Failed, LastTaskMinutesAgo: 50));
        await Shot("home-backup-failed");
        await Scene(new("first", AccessKey: false, Registered: false));
        await Shot("home-first-start");
        await Scene(new("wifi", WifiOnly: true));
        await Shot("home-wifi-only");

        // Just updated (0.11.8): green banner until OK
        App.UpdatedFrom = "0.11.7";
        await Scene(new("updated"));
        await Shot("home-updated");
        App.UpdatedFrom = null;

        // Windows starts from another disk (0.11.7): warning, C: only, Repair startup
        await Scene(new("startdisk", OtherStartDisk: true));
        await Shot("home-start-other-disk");
        await Scene(new("startdisk", OtherStartDisk: true), "backup");
        await Shot("backup-start-other-disk");
        if (state.Pc != null && StartupRepair.MakePlan(state.Pc, out _) is { } plan)
        {
            var repair = new RepairStartupView(state, w.Navigate, plan);
            w.Show(repair);
            await Shot("repair-startup");
            repair.Start();
            await Settle(5000);
            await Shot("repair-startup-done");
        }

        // Secure Boot on: trust FOG once
        await Scene(new("secureboot", SecureBoot: true));
        await Shot("home-secure-boot");
        var trust = new TrustView(state, w.Navigate);
        w.Show(trust);
        await Shot("trust");
        Click(trust, "MainButton");
        await Settle(3000);
        await Shot("trust-ready");

        // Back up
        await Scene(new("backup"), "backup");
        await Shot("backup");
        if (Find<CheckBox>(w.Host.Content as DependencyObject).FirstOrDefault(c =>
                c.Content is StackPanel sp && sp.Children.OfType<TextBlock>().Any(t => t.Text.StartsWith("Data"))) is { } data)
        {
            data.IsChecked = true;
            await Shot("backup-with-data");
            data.IsChecked = false;
        }
        Click(w.Host.Content as FrameworkElement, "StartButton");
        await Settle(3000);
        await Shot("backup-ready");

        // Restore this PC
        await Scene(new("restore"), "restore");
        await Shot("restore");
        if ((w.Host.Content as FrameworkElement)?.FindName("Understand") is CheckBox understand)
            understand.IsChecked = true;
        await Shot("restore-confirmed");
        Click(w.Host.Content as FrameworkElement, "StartButton");
        await Settle(3000);
        await Shot("restore-ready");

        // Other screens
        await Scene(new("other"), "restoreother");
        await Shot("restore-other");
        // A PC whose disk was replaced by a smaller one: reduced copy of the backup
        if (w.Host.Content is FrameworkElement other && other.FindName("HostBox") is ComboBox pcs)
        {
            var item = pcs.Items.Cast<object>().FirstOrDefault(i =>
                ((i as ContentControl)?.Content ?? i)?.ToString()?.Contains("test-pc") == true);
            if (item != null) pcs.SelectedItem = item;
            await Settle(2000);
            foreach (var box in new[] { "Wipe", "Smaller" })
                if (other.FindName(box) is CheckBox c) c.IsChecked = true;
            await Shot("restore-other-new-disk");
        }
        // PC unknown to FOG, spotted by the proxy (0.8.0)
        await Scene(new("other"), "restoreother");
        if (w.Host.Content is FrameworkElement fresh && fresh.FindName("NewPcButton") is Button newPc)
        {
            newPc.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Settle(1500);
            if (fresh.FindName("UnknownList") is ListBox seen && seen.Items.Count > 0) seen.SelectedIndex = 0;
            await Settle(500);
            await Shot("restore-other-new-pc");
        }
        // Every FOG server of the settings (0.11.0): Office and Travel differ
        await Scene(new("backups"), "backups");
        await Settle(2500);
        if (Find<ToggleButton>(w.Host.Content as DependencyObject).FirstOrDefault(b => b.Content as string == "All") is { } all)
            all.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, all));
        await Shot("backups");
        // Floating details window of a backup copied to Travel, off screen like the main window
        if (state.Catalog.Entries.FirstOrDefault(e => e.Name.StartsWith("office-pc-os-") && e.Cells.Any(c => c.Copy != null)) is { } copying)
        {
            Views.BackupDetailsWindow.OffScreen = true;
            Views.BackupDetailsWindow.Open(w, state, copying.Name);
            await Settle(1500);
            if (Application.Current.Windows.OfType<Views.BackupDetailsWindow>().FirstOrDefault() is { } details)
            {
                MainWindow.SaveSnapshot(details, Path.Combine(folder, "backup-details.png"));
                details.Close();
            }
        }
        // Copy to drive (0.12.0): choosing the drive, demo drives only
        if (state.Catalog.Entries.FirstOrDefault(e => e.Name.StartsWith("office-pc-os-") && !e.Name.EndsWith("-small")
                                                      && e.On(state.Server)?.State == Presence.Stored) is { } toCopy)
        {
            Views.BackupDetailsWindow.OffScreen = true;
            var pick = new Views.CopyToDriveWindow(w, state, toCopy, state.Server);
            pick.Show();
            await Settle(2500);
            MainWindow.SaveSnapshot(pick, Path.Combine(folder, "copy-to-drive.png"));
            pick.Close();
            // The same copy shown running in Activity (nothing is copied)
            var drive = Demo.Drives()[0];
            state.DriveCopy.ShowForDemo(new DriveCopyJob
            {
                Name = toCopy.Name, ImageIds = [toCopy.On(state.Server)!.Image!.Id], Names = [toCopy.Name],
                Server = state.Server, Drive = drive, Started = DateTime.Now.AddMinutes(-3),
                BytesTotal = toCopy.Size, BytesCopied = toCopy.Size * 62 / 100, BytesChecked = toCopy.Size * 40 / 100,
                Step = "Copying d1p3.img", BytesPerSecond = 110_000_000,
            });
        }
        await Scene(new("pcs"), "pcs");
        await Settle(2500);
        await Shot("pcs");
        await Scene(new("activity"), "activity");
        await Settle(2500);
        await Shot("activity");
        await Scene(new("trash"), "trash");
        await Settle(2500);
        await Shot("trash");
        await Scene(new("settings"), "settings");
        await Shot("settings");
        // About box (0.9.2), off screen like the main window
        var about = new Views.AboutWindow(w)
        {
            Left = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 4000, Top = SystemParameters.VirtualScreenTop, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
        };
        about.Show();
        await Settle(500);
        MainWindow.SaveSnapshot(about, Path.Combine(folder, "about.png"));
        about.Close();
        w.Navigate("home");
        await Settle(500);
    }

    static void Click(FrameworkElement? view, string name)
    {
        if (view?.FindName(name) is ButtonBase b)
            b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));
    }

    // Controls of a type in a screen (logical tree: also those built in code)
    static IEnumerable<T> Find<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root == null) yield break;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T t) yield return t;
            foreach (var x in Find<T>(child)) yield return x;
        }
    }
}
