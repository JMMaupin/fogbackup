using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Services;
using FogBackup.Views;

namespace FogBackup;

public partial class MainWindow : Window
{
    readonly AppState state = new();

    public static string AppVersion =>
        typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "?";

    // (screen, PNG file): "--snapshot" mode of App
    public (string Page, string File)? SnapshotRequest { get; set; }

    // Folder of the user guide screenshots: "--screenshots" mode of App (demo)
    public string? ScreenshotFolder { get; set; }

    public MainWindow()
    {
        InitializeComponent();
        // Version x.y.z (<Version> tag of the project): title and bottom of the menu
        Title = $"FogBackup {AppVersion}";
        VersionText.Text = $"FogBackup {AppVersion}";
        Operations.AskCancelElsewhere = AskCancelElsewhere;
        state.Changed += UpdateServerStatus;
        BackupDetailsWindow.RestoreFrom = RestoreFromAsync;
        // Activity badge: operations in progress on all servers (0.11.0)
        state.Catalog.Changed += UpdateActivityBadge;
        state.DriveCopy.Changed += UpdateActivityBadge;
        // Copy to a drive running (0.12.0): closing stops it, so ask first;
        // the files already checked stay for a later resume
        Closing += (_, e) =>
        {
            if (Demo.On || !state.DriveCopy.Busy || state.DriveCopy.Current is not { } j) return;
            var stop = MessageBox.Show(this, $"A copy to {j.Drive.DisplayName} is running ({j.Percent} %).\n\nClose FogBackup and stop it? "
                                             + "The files already checked stay on the drive and are reused if you copy this backup again.",
                "Copy to drive running", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (stop == MessageBoxResult.Yes) state.DriveCopy.Cancel();
            else e.Cancel = true;
        };
        Loaded += async (_, _) =>
        {
            Navigate("home");
            // Server the exe comes from: added and selected at first start (0.8.3)
            var adopted = SnapshotRequest == null ? await Origin.AdoptAsync(state.Settings) : null;
            // Newer version on the selected server: installed, then restart (0.9.0)
            if (await UpdateFromServerAsync()) return;
            await state.RefreshAsync();
            if (SnapshotRequest == null) state.Catalog.Start();
            if (adopted != null && !state.Server.HasToken)
            {
                MessageBox.Show(this,
                    $"FogBackup was downloaded from the FOG server “{adopted}” ({ServerProfile.HostOf(state.Server.Url)}): "
                    + "it is now set up and selected.\n\nEnter its access key in Settings to finish.",
                    "FOG server added", MessageBoxButton.OK, MessageBoxImage.Information);
                Navigate("settings");
            }
            if (ScreenshotFolder != null)
            {
                await DemoScreenshots.RunAsync(this, state, ScreenshotFolder);
                Application.Current.Shutdown();
                return;
            }
            if (SnapshotRequest is var (page, file))
            {
                Navigate(page);
                await Task.Delay(4000);   // screens that load from FOG
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                SaveSnapshot(file);
                Application.Current.Shutdown();
            }
        };
        Closed += (_, _) => state.Dispose();
        // Started by another program (busy Explorer, script), Windows opens the
        // window behind the others: bring it to the foreground
        ContentRendered += (_, _) =>
        {
            if (SnapshotRequest != null || ScreenshotFolder != null) return;
            Topmost = true;
            Topmost = false;
            Activate();
        };
    }

    // Screen change, from the menu or from a button of a screen
    public void Navigate(string page)
    {
        // The details window of a backup does not outlive a change of screen
        BackupDetailsWindow.CloseIfOpen();
        var inMenu = false;
        foreach (var list in new[] { Nav, NavBottom })
            foreach (ListBoxItem item in list.Items)
                if ((string)item.Tag == page)
                {
                    inMenu = true;
                    if (!item.IsSelected)
                    {
                        item.IsSelected = true;   // triggers Nav_SelectionChanged again
                        return;
                    }
                }
        // Screen without a menu entry (Trash): nothing highlighted in the menu any more
        if (!inMenu)
            Nav.SelectedItem = NavBottom.SelectedItem = null;
        currentPage = page;
        Host.Content = page switch
        {
            "backup" => new BackupView(state, Navigate),
            "restore" => new RestoreView(state, Navigate),
            "backups" => new BackupsView(state, Navigate),
            "settings" => new SettingsView(state),
            "restoreother" => new RestoreOtherView(state),
            "pcs" => new PcsView(state, Navigate),
            "activity" => new ActivityView(state, Navigate),
            "trash" => new TrashView(state),
            _ => new HomeView(state, Navigate),
        };
    }

    // Screen without a menu entry (countdown before restart)
    public void Show(UIElement view)
    {
        BackupDetailsWindow.CloseIfOpen();
        currentPage = null;
        Nav.SelectedItem = null;
        NavBottom.SelectedItem = null;
        Host.Content = view;
    }

    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Host == null || sender is not ListBox list || list.SelectedItem is not ListBoxItem item) return;
        // A single entry selected across the top and bottom menus
        (list == Nav ? NavBottom : Nav).SelectedItem = null;
        Navigate((string)item.Tag);
    }

    internal void SaveSnapshot(string file) => SaveSnapshot(this, file);

    // Image of a window (content only): screenshots of the guide, About box included
    internal static void SaveSnapshot(Window win, string file)
    {
        var root = (FrameworkElement)win.Content;
        // RenderTargetBitmap draws the content at its offset in the window: its
        // margin is part of the image (otherwise the right and bottom are cut)
        var m = root.Margin;
        var (width, height) = (root.ActualWidth + m.Left + m.Right, root.ActualHeight + m.Top + m.Bottom);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle(win.TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush ?? Brushes.White, null,
                new Rect(0, 0, width, height));
        bmp.Render(bg);
        bmp.Render(root);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = System.IO.File.Create(file);
        enc.Save(fs);
    }

    bool updatingPicker;

    void UpdateServerStatus()
    {
        var ok = state.ServerError == null && state.ServerVersion != null;
        ServerDot.Fill = ok ? (Brush)FindResource("OkBrush") : (Brush)FindResource("FailBrush");
        ServerText.Text = ok ? "FOG server connected" : "FOG server unavailable";
        // Server not set (built without a default address): no address to show
        var host = state.Server.HasServer ? ServerProfile.HostOf(state.Server.Url) : "Not set";
        var name = state.Server.DisplayName;
        var several = state.Settings.Servers.Count > 1;
        ServerSub.Text = several || !state.Server.HasServer || name == host ? host : $"{name} · {host}";

        // Picker: each server with its state (connected, key refused, unreachable)
        PickerLabel.Visibility = ServerPicker.Visibility = several ? Visibility.Visible : Visibility.Collapsed;
        if (!several) return;
        updatingPicker = true;
        var items = (state.Servers.Count == state.Settings.Servers.Count
                ? state.Servers
                : state.Settings.Servers.Select(p => new ServerState(p, ServerHealth.Checking)))
            .Select(s => new PickerItem(s.Profile.DisplayName, $"{s.Profile.DisplayName} · {s.Label}", DotFor(s.Health))).ToList();
        ServerPicker.ItemsSource = items;
        ServerPicker.SelectedItem = items.FirstOrDefault(i => i.Name == state.Server.DisplayName);
        updatingPicker = false;
    }

    sealed record PickerItem(string Name, string Title, Brush Dot);

    // Mandatory update from the selected server (Updater). Called at start and
    // after a change of server, from the home screen: no operation is in
    // progress (tasks live on the server). true if FogBackup restarts. Server
    // unreachable or without a newer version: nothing changes.
    async Task<bool> UpdateFromServerAsync()
    {
        if (!App.SelfManaged || !Installer.IsInstalled) return false;
        // A copy to a drive is running on this PC: a restart would stop it
        if (state.DriveCopy.Busy) return false;
        var server = state.Server;
        Updater.Offer? offer;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            offer = await Updater.CheckAsync(server, AppVersion, cts.Token);
        }
        catch (Exception e) when (Updater.IsExpected(e)) { return false; }
        if (offer == null) return false;
        var view = new UpdateView(AppVersion, offer.Version, server.DisplayName);
        Show(view);
        try
        {
            await Updater.InstallAsync(server, offer, new Progress<double>(view.Report), CancellationToken.None);
        }
        catch (Exception e) when (Updater.IsExpected(e))
        {
            view.Failed(e.Message);
            await Task.Delay(TimeSpan.FromSeconds(6));
            Navigate("home");
            return false;
        }
        view.Done();
        await Task.Delay(800);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Installer.Exe) { UseShellExecute = false });
        Application.Current.Shutdown();
        return true;
    }

    // Picker dot: green connected, grey checking, orange without a key, red otherwise
    Brush DotFor(ServerHealth h) => h switch
    {
        ServerHealth.Connected => (Brush)FindResource("OkBrush"),
        ServerHealth.Checking => Brushes.Gray,
        ServerHealth.NoKey => (Brush)FindResource("WarnBrush"),
        _ => (Brush)FindResource("FailBrush"),
    };

    void UpdateActivityBadge()
    {
        var n = state.Catalog.InProgressCount;
        ActivityCount.Text = n.ToString();
        ActivityBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // Screen shown by Navigate (null: screen given to Show, e.g. countdown)
    string? currentPage;
    string? CurrentTab => currentPage;

    async void ServerPicker_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (updatingPicker || ServerPicker.SelectedItem is not PickerItem item || item.Name == state.Server.DisplayName) return;
        await SwitchServerAsync(item.Name);
    }

    // Change of server (0.11.0): the current screen stays, read again for the
    // new server; only a screen outside the menu goes back to home
    async Task SwitchServerAsync(string name)
    {
        var tab = CurrentTab ?? "home";
        ServerPicker.IsEnabled = false;
        try
        {
            await state.SelectServerAsync(name);
            if (await UpdateFromServerAsync()) return;
            Navigate(tab);
        }
        finally
        {
            ServerPicker.IsEnabled = true;
        }
    }

    // Details window → "Restore…" from a server: that server is selected, then
    // the restore screen opens on that backup
    async Task RestoreFromAsync(ServerProfile p, BackupEntry e)
    {
        if (p != state.Server) await SwitchServerAsync(p.DisplayName);
        if (e.IsThisPc)
        {
            // List reread: the chosen backup may be newer than it
            await state.ReloadBackupsAsync();
            RestoreView.Preselect = state.Catalog.Find(e.Name)?.On(p)?.Image?.Id;
            Navigate("restore");
        }
        else
        {
            // The PC's name on that server (a PC can have another name elsewhere)
            var pc = state.Catalog.Find(e.Name)?.Owner ?? e.Owner;
            RestoreOtherView.PreselectHost = pc?.NameOn(p) ?? (e.Pc.Length > 0 ? e.Pc : null);
            Navigate("restoreother");
        }
    }

    // Safeguard (Operations): this PC already has a task on another server.
    // Called from the preparation, which runs off the UI thread
    // (RestartingView, Task.Run): the question goes through the Dispatcher.
    bool AskCancelElsewhere(TaskElsewhere t) =>
        Dispatcher.CheckAccess() ? AskCancelElsewhereUi(t) : Dispatcher.Invoke(() => AskCancelElsewhereUi(t));

    bool AskCancelElsewhereUi(TaskElsewhere t)
    {
        var what = t.Entry.Reason == "secure-boot-enrolment" ? "a Secure Boot step" : "a backup or restore";
        var canCancel = t.Profile.ReadToken() != null;
        var text = $"{t.Entry.Host} already has {what} waiting on the server {t.Profile.DisplayName} "
                   + $"({ServerProfile.HostOf(t.Profile.Url)}).\n\nBoth servers would answer this PC at its next network start. "
                   + (canCancel ? $"Cancel it on {t.Profile.DisplayName} and go on here?"
                                : $"FogBackup has no access key for {t.Profile.DisplayName}: cancel it on that server first.");
        if (!canCancel)
        {
            MessageBox.Show(this, text, "Task on another FOG server", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return MessageBox.Show(this, text, "Task on another FOG server", MessageBoxButton.YesNo,
                               MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }
}
