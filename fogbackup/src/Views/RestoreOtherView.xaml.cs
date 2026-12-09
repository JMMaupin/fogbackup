using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Services;

namespace FogBackup.Views;

// Restore a PC that no longer starts or whose disk was replaced, from another
// PC: FogBackup prepares FOG, then that PC is started from the network.
public partial class RestoreOtherView : UserControl
{
    sealed record ImageItem(FogImage Image, string Label);
    sealed record UnknownItem(UnknownPc Pc, string Label);

    // PC chosen from the PCs screen (FOG host name), consumed on loading
    public static string? PreselectHost { get; set; }

    readonly AppState state;
    readonly Operations ops;
    IReadOnlyList<FogHost> hosts = [];
    IReadOnlyList<FogImage> images = [];
    FogHost? preparedHost;

    // Follow-up of the deploy task of the chosen PC
    CancellationTokenSource? polling;
    FogTask? active;            // running task for the chosen host
    FogTask? tracked;           // last task seen, to know its outcome
    int? finalShownFor;         // host whose outcome is shown

    public RestoreOtherView(AppState state)
    {
        InitializeComponent();
        this.state = state;
        ops = new Operations(state);
        Loaded += async (_, _) =>
        {
            await LoadAsync();
            polling = new CancellationTokenSource();
            _ = PollLoopAsync(polling.Token);
        };
        Unloaded += (_, _) => polling?.Cancel();
    }

    async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await PollOnceAsync();
            try { await Task.Delay(3000, ct); } catch (TaskCanceledException) { return; }
        }
    }

    async Task PollOnceAsync()
    {
        if (NewPcCard.Visibility == Visibility.Visible) await RefreshUnknownAsync();
        var h = Host;
        if (state.Fog == null || h == null) return;
        try
        {
            var tasks = await state.Fog.ActiveTasksAsync();
            if (Host?.Id != h.Id) return;   // the choice changed during the call
            active = tasks.Where(t => t.HostId == h.Id && t.TypeId == FogClient.TaskDeploy && t.IsActive)
                          .MaxBy(t => t.Id);
            if (active != null)
            {
                tracked = active;
                finalShownFor = null;
                preparedHost = h;
                ShowProgress(h, active);
            }
            else if (tracked != null && tracked.HostId == h.Id)
            {
                // Task gone from the queue: finished, cancelled or failed
                var final = await state.Fog.GetTaskAsync(tracked.Id);
                tracked = null;
                finalShownFor = h.Id;
                preparedHost = null;
                ShowFinal(h, final);
                hosts = await state.Fog.ListHostsAsync();
                await ops.ClearStaleWipeAsync(hosts);
            }
            else if (finalShownFor != h.Id)
                ProgressCard.Visibility = Visibility.Collapsed;
            CancelTaskButton.Visibility = active?.StateId == FogTask.Queued ? Visibility.Visible : Visibility.Collapsed;
            await PollShrinkAsync();
            Update();
        }
        catch (FogApiException) { }        // server briefly unreachable: try again
        catch (System.Net.Http.HttpRequestException) { }
        catch (TaskCanceledException) { }
    }

    void ShowProgress(FogHost h, FogTask t)
    {
        ProgressCard.Visibility = Visibility.Visible;
        Bar.Foreground = (Brush)FindResource("WindowsBrush");
        switch (t.StateId)
        {
            case FogTask.Queued:
                ProgressTitle.Text = $"Waiting for {h.Name} to start on the network";
                ProgressDetail.Text = "Turn it on, press F12 at the maker's logo, then choose IPv4.";
                Bar.IsIndeterminate = false;
                Bar.Value = 0;
                ProgressPct.Text = "";
                break;
            case FogTask.CheckedIn:
                ProgressTitle.Text = $"{h.Name} has started: preparing the disk";
                ProgressDetail.Text = "Checking the disk and creating the partitions…";
                Bar.IsIndeterminate = true;
                ProgressPct.Text = "";
                break;
            default:
                ProgressTitle.Text = $"Writing the backup to {h.Name}";
                var started = t.Percent > 0 || t.DataCopied.Length > 0;
                Bar.IsIndeterminate = !started;
                Bar.Value = t.Percent;
                ProgressPct.Text = started ? $"{t.Percent:0} %" : "";
                var left = TimeSpan.TryParse(t.TimeRemaining, out var r) && r > TimeSpan.Zero
                    ? r.TotalMinutes < 1 ? " · less than a minute left" : $" · about {Math.Ceiling(r.TotalMinutes):0} min left"
                    : "";
                ProgressDetail.Text = (started && t.DataTotal.Length > 0 ? $"{t.DataCopied} of {t.DataTotal}{left}. " : "")
                                      + "The bar restarts for each partition; Windows is the longest.";
                break;
        }
    }

    void ShowFinal(FogHost h, FogTask? t)
    {
        ProgressCard.Visibility = Visibility.Visible;
        Bar.IsIndeterminate = false;
        ProgressPct.Text = "";
        switch (t?.StateId)
        {
            case FogTask.Complete:
                Bar.Value = 100;
                Bar.Foreground = (Brush)FindResource("OkBrush");
                ProgressTitle.Text = "Restore finished";
                ProgressDetail.Text = $"{h.Name} restarts into Windows by itself.";
                break;
            case FogTask.Cancelled:
                Bar.Value = 0;
                Bar.Foreground = (Brush)FindResource("WarnBrush");
                ProgressTitle.Text = "Restore cancelled";
                ProgressDetail.Text = "Nothing more will happen on this PC.";
                break;
            case FogTask.Failed:
                Bar.Foreground = (Brush)FindResource("FailBrush");
                ProgressTitle.Text = "Restore failed";
                ProgressDetail.Text = $"Look at the screen of {h.Name} for the reason, then prepare the restore again.";
                break;
            default:
                Bar.Value = 0;
                ProgressTitle.Text = "The restore is no longer on the server";
                ProgressDetail.Text = "Check the screen of the PC.";
                break;
        }
    }

    async Task LoadAsync()
    {
        if (state.Fog == null || !state.HasAccessKey)
        {
            Show("Connect FogBackup to the FOG server first (Settings).", ok: false);
            return;
        }
        try
        {
            hosts = await state.Fog.ListHostsAsync();
            images = await state.Fog.ListImagesAsync();
            // A wipe still requested without a task is removed (safety)
            var cleaned = await ops.ClearStaleWipeAsync(hosts);
            if (cleaned.Count > 0)
            {
                hosts = await state.Fog.ListHostsAsync();
                Show("Pending disk erase removed for: " + string.Join(", ", cleaned), ok: true);
            }
            HostBox.ItemsSource = hosts;
            // PC chosen from the PCs screen: it comes first
            var pre = hosts.FirstOrDefault(h => h.Name.Equals(PreselectHost, StringComparison.OrdinalIgnoreCase));
            PreselectHost = null;
            if (pre != null)
            {
                HostBox.SelectedItem = pre;
                return;
            }
            // A PC being restored is selected automatically: its bar shows again
            var running = (await state.Fog.ActiveTasksAsync())
                .Where(t => t.TypeId == FogClient.TaskDeploy && t.IsActive).Select(t => t.HostId).ToHashSet();
            var restoring = hosts.FirstOrDefault(h => running.Contains(h.Id) && h.Id != state.Host?.Id);
            if (restoring == null && await FindRunningShrinkAsync() is var (owner, image))
            {
                // Shrunk copy in progress on the server: its PC, its backup and the
                // "smaller disk" box are selected automatically, the bar shows
                HostBox.SelectedItem = owner;
                FillImages(image.Name);
                Smaller.IsChecked = true;
                return;
            }
            HostBox.SelectedItem = restoring
                                   ?? hosts.FirstOrDefault(h => h.Id != state.Host?.Id) ?? hosts.FirstOrDefault();
        }
        catch (FogApiException e)
        {
            Show(e.Message, ok: false);
        }
    }

    // Shrunk copy in progress (fogx-shrink) and the PC of its backup, or null.
    // One request per whole backup without a shrunk copy (status files of the
    // FOG server, a few hundred bytes; 404 for most of them).
    async Task<(FogHost Owner, FogImage Image)?> FindRunningShrinkAsync()
    {
        if (state.Fog == null) return null;
        var candidates = images.Where(i => !IsSmall(i) && Operations.IsSystemImage(i) && SmallOf(i) == null).ToList();
        var statuses = await Task.WhenAll(candidates.Select(async i =>
        {
            try { return (Image: i, Status: await state.Fog.GetShrinkStatusAsync(i.Name)); }
            catch (Exception e) when (e is FogApiException or System.Net.Http.HttpRequestException or TaskCanceledException)
            { return (Image: i, Status: (ShrinkStatus?)null); }
        }));
        foreach (var (image, status) in statuses.Where(s => s.Status?.State == "running")
                                                .OrderByDescending(s => s.Status!.Updated ?? DateTime.MinValue))
        {
            var owner = hosts.FirstOrDefault(h => h.ImageId == image.Id)
                        ?? hosts.FirstOrDefault(h => image.Name.StartsWith(h.Name + "-", StringComparison.OrdinalIgnoreCase));
            if (owner != null) return (owner, image);
        }
        return null;
    }

    FogHost? Host => HostBox.SelectedItem as FogHost;
    FogImage? Image => (ImageBox.SelectedItem as ImageItem)?.Image;

    void Host_Changed(object sender, SelectionChangedEventArgs e) => FillImages(null);

    // ------------------------------------------------------------ unknown PC (0.8.0)

    // The filtered proxy answers only the PCs that have a task: a new PC is
    // therefore never served. It is spotted from its ignored request
    // (unknown.json, over 15 minutes), then created in FOG here; it is then
    // started on the network.

    async void NewPc_Click(object sender, RoutedEventArgs e)
    {
        NewPcCard.Visibility = Visibility.Visible;
        NewPcButton.IsEnabled = false;
        await RefreshUnknownAsync();
    }

    void CloseNewPc_Click(object sender, RoutedEventArgs e)
    {
        NewPcCard.Visibility = Visibility.Collapsed;
        NewPcButton.IsEnabled = true;
    }

    async Task RefreshUnknownAsync()
    {
        if (state.Fog == null) return;
        IReadOnlyList<UnknownPc> seen;
        try { seen = await state.Fog.GetUnknownPcsAsync(); }
        catch (Exception ex) when (ex is FogApiException or TaskCanceledException) { return; }
        var keep = (UnknownList.SelectedItem as UnknownItem)?.Pc.Mac;
        var items = seen.Select(p => new UnknownItem(p, UnknownLabel(p))).ToList();
        // Refreshed every 3 s: the selection put back is not a new choice
        refreshingUnknown = true;
        try
        {
            UnknownList.ItemsSource = items;
            UnknownList.SelectedItem = items.FirstOrDefault(i => i.Pc.Mac == keep);
        }
        finally { refreshingUnknown = false; }
        if (keep != null && UnknownList.SelectedItem == null) Unknown_Changed(UnknownList, null!);
        UnknownEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static string UnknownLabel(UnknownPc p)
    {
        var ago = p.LastSeen is DateTime d ? DateTime.Now - d : (TimeSpan?)null;
        var when = ago == null ? "" : ago.Value.TotalMinutes < 1 ? "just now" : $"{ago.Value.TotalMinutes:0} min ago";
        var fw = p.Firmware switch
        {
            "uefi64" => "UEFI 64-bit", "uefi32" => "UEFI 32-bit", "bios" => "BIOS (legacy)", "ipxe" => "iPXE", _ => p.Firmware,
        };
        return $"{p.Mac} · {fw} · {when}, {p.Attempts} attempt{(p.Attempts > 1 ? "s" : "")}"
               + (p.Host.Length > 0 ? $" · known as {p.Host}, no task" : "");
    }

    // Network start profile taken from the host of the same PC on another
    // server (fogx_pxe=...), set at registration (0.8.4)
    string? borrowedPxe;
    bool refreshingUnknown;

    async void Unknown_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (refreshingUnknown) return;
        borrowedPxe = null;
        NewPcKnown.Visibility = Visibility.Collapsed;
        if (UnknownList.SelectedItem is not UnknownItem item) { NewPcName_Changed(sender, e); return; }
        // Already known to FOG (without a task): choosing it is enough
        if (item.Pc.Host.Length > 0 && hosts.FirstOrDefault(h => h.Name == item.Pc.Host) is { } known)
        {
            HostBox.SelectedItem = known;
            CloseNewPc_Click(sender, new RoutedEventArgs());
            Show($"{known.Name} is already known to FOG: it is now selected.", ok: true);
            return;
        }
        if (NewPcName.Text.Length == 0 || NewPcName.Text.StartsWith("pc-"))
            NewPcName.Text = "pc-" + item.Pc.Mac.Replace(":", "")[^6..];
        NewPcName_Changed(sender, e);

        // Known to another server (same MAC): its name and network start
        // profile are reused (a PC that needs a particular iPXE would hang
        // with the default one)
        NewPcKnown.Text = "Looking for this PC on the other FOG servers…";
        NewPcKnown.Visibility = Visibility.Visible;
        var found = await state.FindHostElsewhereAsync(item.Pc.Mac);
        if ((UnknownList.SelectedItem as UnknownItem)?.Pc.Mac != item.Pc.Mac) return;   // another choice meanwhile
        if (found is not var (profile, other))
        {
            NewPcKnown.Visibility = Visibility.Collapsed;
            return;
        }
        borrowedPxe = HostArgs.Get(other.KernelArgs, HostArgs.Pxe);
        if (NewPcName.Text.StartsWith("pc-") && !hosts.Any(h => h.Name.Equals(other.Name, StringComparison.OrdinalIgnoreCase)))
            NewPcName.Text = other.Name;
        NewPcKnown.Text = $"Known on {profile.DisplayName} as {other.Name}: its name"
            + (borrowedPxe is { Length: > 0 } ? $" and its network start profile ({borrowedPxe}) are" : " is") + " reused.";
        NewPcName_Changed(sender, e);
    }

    void NewPcName_Changed(object sender, RoutedEventArgs e)
    {
        var name = NewPcName.Text.Trim();
        RegisterButton.IsEnabled = UnknownList.SelectedItem is UnknownItem && name.Length > 0
                                   && Operations.FogHostName(name) == name.ToLowerInvariant()
                                   && !hosts.Any(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    async void Register_Click(object sender, RoutedEventArgs e)
    {
        if (state.Fog == null || UnknownList.SelectedItem is not UnknownItem item) return;
        var name = NewPcName.Text.Trim().ToLowerInvariant();
        RegisterButton.IsEnabled = false;
        try
        {
            var args = borrowedPxe is { Length: > 0 } ? HostArgs.Set("", HostArgs.Pxe, borrowedPxe) : "";
            var created = await state.Fog.CreateHostAsync(name, item.Pc.Mac, null, args);
            hosts = await state.Fog.ListHostsAsync();
            HostBox.ItemsSource = hosts;
            HostBox.SelectedItem = hosts.FirstOrDefault(h => h.Id == created.Id);
            NewPcName.Text = "";
            CloseNewPc_Click(sender, e);
            Show($"{name} is registered. Choose the backup to put on it (tick “The disk was replaced or wiped” for a new disk), "
                 + "then Prepare the restore and start it on the network again.", ok: true);
        }
        catch (FogApiException ex)
        {
            Show(ex.Message, ok: false);
            RegisterButton.IsEnabled = true;
        }
    }

    // Backups of this PC: those with its name, plus the image it already points to.
    // select: name of the image to select (otherwise the most recent, not shrunk)
    void FillImages(string? select)
    {
        var h = Host;
        if (h == null) return;
        var own = images
            .Where(i => i.Name.StartsWith(h.Name + "-", StringComparison.OrdinalIgnoreCase)
                        || (i.Id == h.ImageId))
            .ToList();
        // PC without a backup (new PC, 0.8.0): the backups of the other PCs
        othersOnly = own.Count == 0;
        var list = (othersOnly ? images : own)
            .OrderByDescending(i => i.Created ?? DateTime.MinValue)
            .Select(i => new ImageItem(i, $"{i.Created:d MMM yyyy, HH:mm} · {i.Name}"))
            .ToList();
        ImageBox.ItemsSource = list;
        ImageBox.SelectedItem = list.FirstOrDefault(i => i.Image.Name.Equals(select, StringComparison.OrdinalIgnoreCase))
                                ?? list.FirstOrDefault(i => !IsSmall(i.Image)) ?? list.FirstOrDefault();
        shrink = null;
        Update();
    }

    // The list shows the backups of the other PCs (this one has none)
    bool othersOnly;

    // Shrunk copy being prepared on the server for the chosen image
    ShrinkStatus? shrink;

    FogImage? SmallOf(FogImage img) =>
        images.FirstOrDefault(i => i.Name.Equals(img.Name + "-small", StringComparison.OrdinalIgnoreCase));

    async Task PollShrinkAsync()
    {
        var img = Image;
        if (state.Fog == null || Smaller.IsChecked != true || img == null || IsSmall(img) || SmallOf(img) != null)
            return;
        var s = await state.Fog.GetShrinkStatusAsync(img.Name);
        if (Image?.Id != img.Id) return;
        if (s?.State == "done")
        {
            // Copy ready: it is registered in FOG, select it
            images = await state.Fog.ListImagesAsync();
            FillImages(img.Name + "-small");
            Show("The reduced copy is ready and selected.", ok: true);
            return;
        }
        // the FOG server's clock may differ from the PC's: the last change of the
        // file is dated with the local clock
        if (s?.Updated != shrink?.Updated) shrinkChangedAt = DateTime.Now;
        shrink = s;
    }
    DateTime shrinkChangedAt = DateTime.Now;

    async void PollShrinkNow()
    {
        try { await PollShrinkAsync(); Update(); }
        catch (FogApiException) { }
        catch (System.Net.Http.HttpRequestException) { }
        catch (TaskCanceledException) { }
    }

    void Image_Changed(object sender, SelectionChangedEventArgs e)
    {
        shrink = null;
        Update();
        PollShrinkNow();
    }

    void Option_Changed(object sender, RoutedEventArgs e)
    {
        // what is confirmed changes: the confirmation must be given again
        if (sender == Wipe || sender == RestoreData) Confirm.IsChecked = false;
        Update();
        if (sender == Smaller) PollShrinkNow();
    }

    static bool IsSmall(FogImage i) => Operations.IsReducedCopy(i);

    void Update()
    {
        var h = Host;
        var img = Image;
        ImageInfo.Text = img == null ? "No backup on the server."
            : (othersOnly ? "This PC has no backup of its own: backups of the other PCs are listed. " : "")
              + $"{DiskBar.Gb(img.ServerBytes)} on {state.Storage} · " +
              (IsSmall(img) ? "reduced copy for a smaller disk"
               : Operations.HasData(img) ? $"Windows, system partitions and {Operations.DataSummary(img)}"
               : Operations.IsSystemImage(img) ? "Windows and system partitions" : "Windows partition only (same disk only)");

        // Data partitions in the backup: restored only on request
        var hasData = img != null && Operations.HasData(img);
        if (!hasData) RestoreData.IsChecked = false;
        RestoreData.Visibility = hasData ? Visibility.Visible : Visibility.Collapsed;
        var withData = hasData && RestoreData.IsChecked == true;
        var dataNames = hasData ? Operations.DataSummary(img!) : "";
        RestoreDataTitle.Text = $"Also put back {dataNames} from the backup";
        RestoreDataSub.Text = withData
            ? "Its contents on that PC are replaced by the backup. It keeps at least its size: the new disk must be large enough."
            : "Left unticked, the data partition stays as it is, or is created empty on a wiped disk (usual choice).";

        // Smaller disk: a shrunk copy must exist
        ShrinkBox.Visibility = Smaller.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        var blocked = false;
        ShrinkProgress.Visibility = Visibility.Collapsed;
        if (Smaller.IsChecked == true && img != null && !IsSmall(img))
        {
            var small = SmallOf(img);
            ShrinkCommand.Text = $"sudo fogx-shrink {img.Name}";
            if (small != null)
            {
                ShrinkText.Text = $"A reduced copy exists: select “{small.Name}” in the list above.";
                ShrinkCommand.Visibility = Visibility.Collapsed;
            }
            else if (shrink?.State == "running")
            {
                ShrinkText.Text = "The server is making the reduced copy. You can close FogBackup: it goes on without it.";
                ShrinkCommand.Visibility = Visibility.Collapsed;
                ShrinkProgress.Visibility = Visibility.Visible;
                ShrinkStep.Text = shrink.Message;
                ShrinkPct.Text = $"{shrink.Percent} %";
                ShrinkBar.Value = shrink.Percent;
                // no news for 2 minutes: the script has probably stopped
                ShrinkStale.Visibility = DateTime.Now - shrinkChangedAt > TimeSpan.FromMinutes(2)
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (shrink?.State == "failed")
            {
                ShrinkText.Text = $"The last attempt failed. {shrink.Message} To try again, run on the FOG server:";
                ShrinkCommand.Visibility = Visibility.Visible;
            }
            else
            {
                ShrinkText.Text = "No reduced copy yet. On the FOG server, run this command (about 20 minutes); its progress shows here:";
                ShrinkCommand.Visibility = Visibility.Visible;
            }
            blocked = true;
        }
        else if (Smaller.IsChecked == true)
        {
            ShrinkText.Text = "The reduced copy is selected.";
            ShrinkCommand.Visibility = Visibility.Collapsed;
        }

        // Wipe or data replaced: explicit confirmation
        var wipe = Wipe.IsChecked == true;
        var danger = wipe || withData;
        DangerBox.Visibility = danger ? Visibility.Visible : Visibility.Collapsed;
        if (h != null)
        {
            DangerText.Text = wipe && withData
                ? $"Everything on the disk of {h.Name} will be erased, then Windows and {dataNames} are put back from the backup."
                : wipe ? $"Everything on the disk of {h.Name} will be erased, data partitions included."
                : $"{dataNames} on {h.Name} will be replaced by its copy in the backup: newer files there are lost.";
            ConfirmText.Text = wipe ? $"I understand that the disk of {h.Name} is erased"
                                    : $"I understand that {dataNames} on {h.Name} is replaced";
            StepsTitle.Text = $"Then, on {h.Name}";
        }
        var sameAsHere = h != null && h.Id == state.Host?.Id;
        if (sameAsHere)
            Show("This is the PC you are using: use Restore on this PC instead.", ok: false);
        // A task already waiting or running for this PC: nothing more to prepare
        // (a second click got "Host is already a member of an active task")
        var taskThere = h != null && (preparedHost?.Id == h.Id || tracked?.HostId == h.Id);
        PrepareButton.IsEnabled = h != null && img != null && !blocked && !sameAsHere && !taskThere
                                  && (!danger || Confirm.IsChecked == true)
                                  && (!wipe || Operations.IsSystemImage(img));
    }

    async void Prepare_Click(object sender, RoutedEventArgs e)
    {
        var h = Host!;
        var img = Image!;
        PrepareButton.IsEnabled = false;
        try
        {
            await ops.PrepareRestoreOtherAsync(h, img, Wipe.IsChecked == true,
                Operations.HasData(img) && RestoreData.IsChecked == true);
            preparedHost = h;
            CancelTaskButton.Visibility = Visibility.Visible;
            Show($"Ready. Now start {h.Name} on the network (see the steps).", ok: true);
        }
        catch (FogApiException ex)
        {
            Show(ex.Message, ok: false);
            PrepareButton.IsEnabled = true;
        }
    }

    async void CancelTask_Click(object sender, RoutedEventArgs e)
    {
        if (preparedHost == null || state.Fog == null) return;
        try
        {
            await state.Fog.CancelHostTaskAsync(preparedHost.Id);
            hosts = await state.Fog.ListHostsAsync();
            await ops.ClearStaleWipeAsync(hosts);
            Show("The prepared restore was cancelled.", ok: true);
            CancelTaskButton.Visibility = Visibility.Collapsed;
            preparedHost = null;
            Update();
        }
        catch (FogApiException ex)
        {
            Show(ex.Message, ok: false);
        }
    }

    void Show(string text, bool ok)
    {
        Result.Text = text;
        Result.Foreground = ok ? (Brush)FindResource("OkBrush") : (Brush)FindResource("FailBrush");
    }
}
