using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FogBackup.Services;

namespace FogBackup.Views;

// Overview of the PCs known to FOG: for each one, the running operation (live)
// or the outcome of the last one, and its backups. Replaces reading the lists of
// FOG's web interface (hosts, images, tasks, all separate).
// Read-only: no action here, except opening the restore screen.
public partial class PcsView : UserControl
{
    sealed record PcData(FogHost Host, IReadOnlyList<FogImage> Images, FogTask? Last);

    readonly AppState state;
    readonly Action<string> navigate;
    CancellationTokenSource? polling;
    List<PcData> pcs = [];
    List<FogImage> orphans = [];   // backups linked to no PC
    IReadOnlyList<FogTask> active = [];
    DateTime loadedAt = DateTime.MinValue;
    string shown = "";    // fingerprint of what is shown: redrawn only when it changes

    public PcsView(AppState state, Action<string> navigate)
    {
        InitializeComponent();
        this.state = state;
        this.navigate = navigate;
        Loaded += (_, _) =>
        {
            polling = new CancellationTokenSource();
            _ = PollLoopAsync(polling.Token);
        };
        Unloaded += (_, _) => polling?.Cancel();
    }

    // Running tasks every 4 s (live bars); full list every 30 s, and as soon as
    // a task ends (its outcome is shown)
    async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await PollOnceAsync(force: false);
            try { await Task.Delay(4000, ct); } catch (TaskCanceledException) { return; }
        }
    }

    async Task PollOnceAsync(bool force)
    {
        if (state.Fog == null || !state.HasAccessKey)
        {
            Sub.Text = "Connect FogBackup to the FOG server first (Settings).";
            return;
        }
        try
        {
            var now = await state.Fog.ActiveTasksAsync();
            var finished = active.Any(a => now.All(n => n.Id != a.Id));
            active = now;
            if (force || finished || DateTime.Now - loadedAt > TimeSpan.FromSeconds(30))
                await LoadAllAsync();
            ErrorText.Visibility = Visibility.Collapsed;
            var key = loadedAt.Ticks + "|" + string.Join(";", active.Select(t => $"{t.Id},{t.StateId},{t.Percent:0},{t.DataCopied},{t.TimeRemaining}"));
            if (force || key != shown)
            {
                shown = key;
                Render();
            }
        }
        catch (Exception e) when (e is FogApiException or System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            // server briefly unreachable: keep the display and try again
            ErrorText.Text = "FOG server not reachable, retrying: " + e.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    async Task LoadAllAsync()
    {
        var fog = state.Fog!;
        var hosts = await fog.ListHostsAsync();
        var images = await fog.ListImagesAsync();
        var tasks = await Task.WhenAll(hosts.Select(h => fog.HostTasksAsync(h.Id)));
        // A backup belongs to a PC if its name starts with the host's, or if a
        // task of this PC used it (images made by hand or before the host was
        // renamed); a "-small" copy follows its original backup
        var owner = new Dictionary<int, int>();
        // the name first, for all PCs: a backup of PC A restored on PC B stays
        // with PC A; the tasks next, for images without a PC name
        for (var i = 0; i < hosts.Count; i++)
            foreach (var img in images.Where(img => img.Name.StartsWith(hosts[i].Name + "-", StringComparison.OrdinalIgnoreCase)))
                owner.TryAdd(img.Id, hosts[i].Id);
        for (var i = 0; i < hosts.Count; i++)
            foreach (var t in tasks[i].Where(t => t.ImageId > 0 && images.Any(img => img.Id == t.ImageId)))
                owner.TryAdd(t.ImageId, hosts[i].Id);
        foreach (var small in images.Where(Operations.IsReducedCopy).Where(img => !owner.ContainsKey(img.Id)))
        {
            var origin = images.FirstOrDefault(img => img.Name.Equals(small.Name[..^"-small".Length], StringComparison.OrdinalIgnoreCase));
            if (origin != null && owner.TryGetValue(origin.Id, out var hostId))
                owner[small.Id] = hostId;
        }
        pcs = hosts.Select((h, i) => new PcData(
                h,
                images.Where(img => owner.TryGetValue(img.Id, out var o) && o == h.Id)
                      .OrderByDescending(img => img.Created ?? DateTime.MinValue).ToList(),
                tasks[i].FirstOrDefault(t => !t.IsActive)))
            .ToList();
        orphans = images.Where(img => !owner.ContainsKey(img.Id))
                        .OrderByDescending(img => img.Created ?? DateTime.MinValue).ToList();
        loadedAt = DateTime.Now;
    }

    async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        await PollOnceAsync(force: true);
        RefreshButton.IsEnabled = true;
    }

    // ------------------------------------------------------------ display

    void Render()
    {
        var totalImages = pcs.Sum(p => p.Images.Count) + orphans.Count;
        var totalBytes = pcs.Sum(p => p.Images.Sum(i => i.ServerBytes)) + orphans.Sum(i => i.ServerBytes);
        Sub.Text = $"{pcs.Count} PCs known to FOG · {totalImages} backups · {DiskBar.Gb(totalBytes)} on {state.Storage} · live";
        Cards.Children.Clear();
        // PCs with a running operation first, then from the most recently active to the oldest
        foreach (var pc in pcs.OrderByDescending(p => active.Any(t => t.HostId == p.Host.Id))
                              .ThenByDescending(p => LastActivity(p)))
            Cards.Children.Add(Card(pc, active.Where(t => t.HostId == pc.Host.Id).MaxBy(t => t.Id)));
        if (orphans.Count > 0)
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = "Not linked to a PC", FontSize = 17, FontWeight = FontWeights.SemiBold });
            panel.Children.Add(new TextBlock
            {
                FontSize = 13, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
                Text = "Backups whose name matches no PC and that no PC task has used (made by hand, or the PC was removed from FOG).",
            });
            panel.Children.Add(BackupsLine(orphans, all: true));
            Cards.Children.Add(new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0, 0, 0, 12), Child = panel });
        }
    }

    static DateTime LastActivity(PcData p) =>
        new[] { p.Last?.Changed ?? DateTime.MinValue, p.Images.FirstOrDefault()?.Created ?? DateTime.MinValue }.Max();

    FrameworkElement Card(PcData pc, FogTask? running)
    {
        var h = pc.Host;
        var isThisPc = h.Id == state.Host?.Id;
        var panel = new StackPanel();

        // Title: name, tags, state on the right
        var title = new DockPanel();
        var (stateText, stateBrush) = running != null ? RunningLabel(running) : OutcomeLabel(pc.Last);
        title.Children.Add(Docked(Pill(stateText, stateBrush), Dock.Right));
        var name = new WrapPanel();
        name.Children.Add(new TextBlock { Text = h.Name, FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (isThisPc) name.Children.Add(Chip("This PC", "#E5F1FB", "#004A91"));
        if (h.TrustsFog) name.Children.Add(Chip("Secure Boot: trusts FOG", "#DFF6DD", "#0E5E0E"));
        else if (h.SbEnrollVia.StartsWith("mok-pending", StringComparison.Ordinal))
            name.Children.Add(Chip("Secure Boot: enrollment to confirm", "#FFF4CE", "#7A4B00"));
        if (HostArgs.Get(h.KernelArgs, HostArgs.Pxe) is { Length: > 0 } profile)
            name.Children.Add(Chip("Network start: " + profile, "#EDEDED", "#444444"));
        title.Children.Add(name);
        panel.Children.Add(title);

        // Running operation: live bar
        if (running != null)
            panel.Children.Add(Progress(running));

        // Last finished operation
        if (pc.Last is { } last)
            panel.Children.Add(Line("Last operation: ", LastText(last, pc)));

        // Backups: the most recent ones, with their type and size
        panel.Children.Add(BackupsLine(pc.Images));

        // Action: open the restore for this PC
        var restore = new Button
        {
            Content = isThisPc ? "Restore this PC…" : "Restore this PC from another…",
            Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = running == null && pc.Images.Count > 0,
        };
        restore.Click += (_, _) =>
        {
            if (isThisPc) { navigate("restore"); return; }
            RestoreOtherView.PreselectHost = h.Name;
            navigate("restoreother");
        };
        panel.Children.Add(restore);

        return new Border
        {
            Style = (Style)FindResource("Card"),
            Margin = new Thickness(0, 0, 0, 12),
            Child = panel,
        };
    }

    // ------------------------------------------------------------ pieces

    static string Kind(FogTask t) => t.TypeId switch
    {
        FogClient.TaskCapture => "Backup",
        FogClient.TaskDeploy => "Restore",
        FogClient.TaskEnrollSecureBoot => "Secure Boot enrollment",
        _ => "Task",
    };

    (string, Brush) RunningLabel(FogTask t) => t.StateId switch
    {
        FogTask.Queued => ($"{Kind(t)} waiting for network start", (Brush)FindResource("WarnBrush")),
        FogTask.CheckedIn => ($"{Kind(t)}: PC started", (Brush)FindResource("WindowsBrush")),
        _ => ($"{Kind(t)} in progress", (Brush)FindResource("WindowsBrush")),
    };

    (string, Brush) OutcomeLabel(FogTask? t) => t?.StateId switch
    {
        null => ("No operation yet", Brushes.Gray),
        FogTask.Complete => (t.TypeId == FogClient.TaskCapture ? "Backed up" : t.TypeId == FogClient.TaskDeploy ? "Restored" : "Done",
                             (Brush)FindResource("OkBrush")),
        FogTask.Failed => ($"{Kind(t)} failed", (Brush)FindResource("FailBrush")),
        FogTask.Cancelled => ($"{Kind(t)} cancelled", Brushes.Gray),
        _ => (Kind(t), Brushes.Gray),
    };

    FrameworkElement Progress(FogTask t)
    {
        var box = new StackPanel { Margin = new Thickness(0, 10, 0, 2) };
        var started = t.StateId == FogTask.InProgress && (t.Percent > 0 || t.DataCopied.Length > 0);
        var top = new DockPanel();
        if (started)
            top.Children.Add(Docked(new TextBlock { Text = $"{t.Percent:0} %", FontWeight = FontWeights.SemiBold }, Dock.Right));
        var left = TimeSpan.TryParse(t.TimeRemaining, out var r) && r > TimeSpan.Zero
            ? r.TotalMinutes < 1 ? " · less than a minute left" : $" · about {Math.Ceiling(r.TotalMinutes):0} min left"
            : "";
        top.Children.Add(new TextBlock
        {
            FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap,
            Text = t.StateId switch
            {
                FogTask.Queued => "Start the PC on the network (F12, IPv4), or from FogBackup on that PC: Restart and do it now.",
                FogTask.CheckedIn => "FOS is preparing the disk…",
                _ when started => $"{t.DataCopied} of {t.DataTotal}{left} · the bar restarts for each partition",
                _ => "Starting…",
            },
        });
        box.Children.Add(top);
        box.Children.Add(new ProgressBar
        {
            Height = 6, Margin = new Thickness(0, 6, 0, 0), Maximum = 100,
            Value = started ? t.Percent : 0,
            IsIndeterminate = t.StateId != FogTask.Queued && !started,
            Foreground = (Brush)FindResource(t.StateId == FogTask.Queued ? "WarnBrush" : "WindowsBrush"),
        });
        return box;
    }

    static string LastText(FogTask t, PcData pc)
    {
        var image = pc.Images.FirstOrDefault(i => i.Id == t.ImageId)?.Name;
        var what = Kind(t).ToLowerInvariant() + (image != null ? $" of {image}" : "");
        var outcome = t.StateId switch
        {
            FogTask.Complete => "finished",
            FogTask.Failed => "failed",
            FogTask.Cancelled => "cancelled",
            _ => "ended",
        };
        var when = t.Changed is DateTime c ? $" {When(c)}" : "";
        var took = t.StateId == FogTask.Complete && t.CheckInTime is DateTime a && t.Changed is DateTime b && b > a
            ? $" ({Math.Max(1, (int)Math.Round((b - a).TotalMinutes))} min)" : "";
        return $"{what}, {outcome}{when}{took}";
    }

    static string When(DateTime d) =>
        d.Date == DateTime.Today ? $"today {d:HH:mm}"
        : d.Date == DateTime.Today.AddDays(-1) ? $"yesterday {d:HH:mm}"
        : $"{d:d MMM yyyy, HH:mm}";

    // Type of a backup according to its name (FogBackup); "Everything" otherwise
    static string ImageKind(FogImage i) =>
        Operations.IsReducedCopy(i) ? "smaller disk"
        : Operations.HasData(i) ? "Windows + boot + data"
        : i.Name.Contains("-win-", StringComparison.OrdinalIgnoreCase) ? "Windows only"
        : Operations.IsSystemImage(i) ? "Windows + boot" : "other";

    FrameworkElement BackupsLine(IReadOnlyList<FogImage> images, bool all = false)
    {
        var shown = all ? images.Count : 5;
        var box = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        box.Children.Add(new TextBlock
        {
            FontSize = 13, FontWeight = FontWeights.SemiBold,
            Text = images.Count == 0 ? $"No backup on {state.Storage}"
                 : $"Backups ({images.Count}, {DiskBar.Gb(images.Sum(i => i.ServerBytes))})",
        });
        var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var i in images.Take(shown))
        {
            var tb = new TextBlock { FontSize = 12 };
            tb.Inlines.Add(new Run(i.Created is DateTime c ? $"{c:d MMM HH:mm}" : i.Name) { FontWeight = FontWeights.SemiBold });
            tb.Inlines.Add(new Run($" · {(all ? i.Name : ImageKind(i))} · {DiskBar.Gb(i.ServerBytes)}"));
            wrap.Children.Add(new Border
            {
                Child = tb, ToolTip = i.Name,
                BorderBrush = (Brush)FindResource("ControlStrokeColorDefaultBrush"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 6),
            });
        }
        if (images.Count > shown)
            wrap.Children.Add(new TextBlock { Text = $"+ {images.Count - shown} older", FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
        box.Children.Add(wrap);
        return box;
    }

    static TextBlock Line(string label, string text)
    {
        var tb = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        tb.Inlines.Add(new Run(label) { FontWeight = FontWeights.SemiBold });
        tb.Inlines.Add(new Run(text));
        return tb;
    }

    static Border Chip(string text, string bg, string fg) => new()
    {
        Background = (Brush)new BrushConverter().ConvertFrom(bg)!, CornerRadius = new CornerRadius(9),
        Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 12, Foreground = (Brush)new BrushConverter().ConvertFrom(fg)! },
    };

    static Border Pill(string text, Brush color) => new()
    {
        BorderBrush = color, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
        Padding = new Thickness(10, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
        Child = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = color },
    };

    static T Docked<T>(T e, Dock side) where T : UIElement
    {
        DockPanel.SetDock(e, side);
        return e;
    }
}
