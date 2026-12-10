using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FogBackup.Services;

namespace FogBackup.Views;

// Overview of the PCs known to FOG, all servers together (0.11.0): for each
// one, the operation in progress (live, with the server running it) or the
// outcome of the last one, and its backups with a dot per server. A click on
// a backup opens its details window. Read only, except for opening the
// restore screen.
public partial class PcsView : UserControl
{
    readonly AppState state;
    readonly Action<string> navigate;
    IDisposable? watch;
    string shown = "";    // fingerprint of what is shown: redrawn only when it changes

    public PcsView(AppState state, Action<string> navigate)
    {
        InitializeComponent();
        this.state = state;
        this.navigate = navigate;
        Loaded += (_, _) =>
        {
            watch = state.Catalog.Watch();
            state.Catalog.Changed += Render;
            BackupDetailsWindow.SelectionChanged += Render;
            Render();
        };
        Unloaded += (_, _) =>
        {
            watch?.Dispose();
            state.Catalog.Changed -= Render;
            BackupDetailsWindow.SelectionChanged -= Render;
        };
    }

    async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        await state.Catalog.RefreshAsync(full: true);
        RefreshButton.IsEnabled = true;
    }

    // ------------------------------------------------------------ display

    void Render()
    {
        var cat = state.Catalog;
        var online = cat.Servers.Where(s => s.Online).ToList();
        // A PC = a MAC address (Catalog), whatever its name on each server
        var pcs = cat.Pcs;
        // Visible backups: everything except what is only left in a trash
        var entries = cat.Entries.Where(e => e.Cells.Any(c => c.State is not (Presence.Missing or Presence.InTrash or Presence.Offline))).ToList();
        var orphans = entries.Where(e => e.Owner == null).ToList();

        var key = $"{cat.LoadedAt == DateTime.MinValue}|{BackupDetailsWindow.SelectedName}|"
                  + string.Join(";", cat.Servers.Select(s => $"{s.Profile.DisplayName},{s.Online},{s.Error}"))
                  + string.Join(";", pcs.SelectMany(p => p.Hosts.Select(h => $"{h.Server.Profile.DisplayName}:{h.Host}")))
                  + string.Join(";", entries.Select(e => e.Name + e.PcKey + string.Join(",", e.Cells.Select(c => $"{c.State}{c.Copy?.Percent}"))))
                  + string.Join(";", online.SelectMany(s => s.Active.Select(t => $"{t.Id},{t.StateId},{t.Percent:0},{t.DataCopied},{t.TimeRemaining}")))
                  + string.Join(";", online.Select(s => s.Tasks.FirstOrDefault()?.Id));
        if (key == shown) return;
        shown = key;

        var offline = cat.Servers.Where(s => !s.Online).ToList();
        ErrorText.Text = string.Join(" ", offline.Select(s => s.Error == ServerData.NoKey ? $"{s.Profile.DisplayName} can't be read: this PC has no access key for it (Settings)."
                : $"{s.Profile.DisplayName} is not reachable ({s.Error}): its PCs and backups are missing here."));
        ErrorText.Visibility = offline.Count > 0 && cat.LoadedAt != DateTime.MinValue ? Visibility.Visible : Visibility.Collapsed;
        if (cat.LoadedAt == DateTime.MinValue)
        {
            Sub.Text = "Reading the FOG servers…";
            return;
        }
        var stored = entries.Where(e => e.StoredSomewhere).ToList();
        Sub.Text = $"{pcs.Count} PCs known to FOG · {stored.Count} backups · {DiskBar.Gb(stored.Sum(e => e.Size))}"
                   + (online.Count > 1 ? $" · {online.Count} servers" : "") + " · live";

        Cards.Children.Clear();
        // PCs with an operation in progress first, then from most to least recently active
        var items = pcs.Select(p => (Pc: p, Running: Running(p), Last: LastTask(p),
                                     Backups: entries.Where(e => e.PcKey == p.Key).ToList()))
                       .OrderByDescending(x => x.Running != null)
                       .ThenByDescending(x => new[] { x.Last?.Task.Changed ?? DateTime.MinValue, x.Backups.FirstOrDefault()?.Created ?? DateTime.MinValue }.Max());
        foreach (var x in items)
            Cards.Children.Add(Card(x.Pc, x.Running, x.Last, x.Backups));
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

    // Task in progress of this PC, on any server
    static (ServerData Server, FogTask Task)? Running(PcIdentity p) =>
        p.Hosts.SelectMany(h => h.Server.Active.Where(t => t.HostId == h.Host.Id).Select(t => (h.Server, Task: t)))
               .OrderByDescending(x => x.Task.Id).Cast<(ServerData, FogTask)?>().FirstOrDefault();

    // Last finished task of this PC, all servers together
    static (ServerData Server, FogTask Task)? LastTask(PcIdentity p) =>
        p.Hosts.SelectMany(h => h.Server.Tasks.Where(t => t.HostId == h.Host.Id && !t.IsActive).Take(1).Select(t => (h.Server, Task: t)))
               .OrderByDescending(x => x.Task.Changed ?? DateTime.MinValue).Cast<(ServerData, FogTask)?>().FirstOrDefault();

    bool Several => state.Catalog.Servers.Count > 1;

    FrameworkElement Card(PcIdentity pc, (ServerData Server, FogTask Task)? running, (ServerData Server, FogTask Task)? last, List<BackupEntry> backups)
    {
        // Marks of the host: those of the selected server if it knows it, otherwise of the first one
        var h = (pc.Hosts.FirstOrDefault(x => x.Server.Profile == state.Server).Host) ?? pc.Hosts[0].Host;
        var isThisPc = state.PrimaryMac is { } mac && pc.Mac.Equals(mac, StringComparison.OrdinalIgnoreCase)
                       || pc.Mac.Length == 0 && pc.Name.Equals(state.Host?.Name, StringComparison.OrdinalIgnoreCase);
        var panel = new StackPanel();

        // Title: name, marks, state on the right
        var title = new DockPanel();
        var (stateText, stateBrush) = running is { } r ? RunningLabel(r.Task) : OutcomeLabel(last?.Task);
        if (Several && (running ?? last) is { } on) stateText += $" · {on.Server.Profile.DisplayName}";
        title.Children.Add(Ui.Docked(Pill(stateText, stateBrush), Dock.Right));
        var name = new WrapPanel();
        name.Children.Add(new TextBlock { Text = pc.Name, FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (isThisPc) name.Children.Add(Ui.Chip("This PC", "#E5F1FB", "#004A91"));
        if (h.TrustsFog) name.Children.Add(Ui.Chip("Secure Boot: trusts FOG", "#DFF6DD", "#0E5E0E"));
        else if (h.SbEnrollVia.StartsWith("mok-pending", StringComparison.Ordinal))
            name.Children.Add(Ui.Chip("Secure Boot: enrollment to confirm", "#FFF4CE", "#7A4B00"));
        if (HostArgs.Get(h.KernelArgs, HostArgs.Pxe) is { Length: > 0 } profile)
            name.Children.Add(Ui.Chip("Network start: " + profile, "#EDEDED", "#444444"));
        if (Several)
            name.Children.Add(Ui.Chip("Known to " + string.Join(", ", pc.Hosts.Select(x => x.Server.Profile.DisplayName)), "#F3F3F3", "#5F5F5F"));
        // Same PC (same MAC address), another name on another server
        if (pc.OtherNames is { } others)
        {
            var chip = Ui.Chip("Also named " + others, "#FFF4CE", "#7A4B00");
            chip.ToolTip = $"Same network card ({pc.Mac}) on every server: one PC, named differently on each.";
            name.Children.Add(chip);
        }
        title.Children.Add(name);
        panel.Children.Add(title);

        // Operation in progress: live bar
        if (running is { } run)
            panel.Children.Add(Progress(run.Task));

        // Last finished operation
        if (last is { } l)
            panel.Children.Add(Line("Last operation: ", LastText(l.Server, l.Task)));

        // Backups: the most recent ones, with their type, size and servers
        panel.Children.Add(BackupsLine(backups));

        // Action: open the restore of this PC (from the selected server)
        var here = backups.Any(e => e.On(state.Server)?.State == Presence.Stored);
        var restore = new Button
        {
            Content = isThisPc ? "Restore this PC…" : "Restore this PC from another…",
            Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = running == null && here,
        };
        if (!here && backups.Count > 0)
            ToolTipService.SetShowOnDisabled(restore, true);
        if (!here && backups.Count > 0)
            restore.ToolTip = $"No backup of this PC on {state.Server.DisplayName}: choose another server, or copy one here first.";
        restore.Click += (_, _) =>
        {
            if (isThisPc) { navigate("restore"); return; }
            RestoreOtherView.PreselectHost = pc.NameOn(state.Server) ?? pc.Name;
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

    // ------------------------------------------------------------ parts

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
            top.Children.Add(Ui.Docked(new TextBlock { Text = $"{t.Percent:0} %", FontWeight = FontWeights.SemiBold }, Dock.Right));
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

    string LastText(ServerData s, FogTask t)
    {
        var image = s.Images.FirstOrDefault(i => i.Id == t.ImageId)?.Name;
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
        return $"{what}, {outcome}{when}{took}" + (Several ? $" on {s.Profile.DisplayName}" : "");
    }

    static string When(DateTime d) =>
        d.Date == DateTime.Today ? $"today {d:HH:mm}"
        : d.Date == DateTime.Today.AddDays(-1) ? $"yesterday {d:HH:mm}"
        : $"{d:d MMM yyyy, HH:mm}";

    // Backups of a PC: one chip per backup, with a dot per server; a click
    // opens the details window
    FrameworkElement BackupsLine(IReadOnlyList<BackupEntry> backups, bool all = false)
    {
        var count = all ? backups.Count : 5;
        var box = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        box.Children.Add(new TextBlock
        {
            FontSize = 13, FontWeight = FontWeights.SemiBold,
            Text = backups.Count == 0 ? "No backup on any server"
                 : $"Backups ({backups.Count}, {DiskBar.Gb(backups.Sum(e => e.Size))})",
        });
        var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var e in backups.Take(count))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var tb = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            tb.Inlines.Add(new Run(e.Created is DateTime c ? $"{c:d MMM HH:mm}" : e.Name) { FontWeight = FontWeights.SemiBold });
            tb.Inlines.Add(new Run($" · {(all ? e.Name : e.Kind)} · {(e.Cells.Any(c => c.State == Presence.Capturing) ? "backing up" : DiskBar.Gb(e.Size))}"));
            row.Children.Add(tb);
            if (Several)
                foreach (var cell in e.Cells)
                    row.Children.Add(Ui.ServerPill(cell));
            var selected = e.Name.Equals(BackupDetailsWindow.SelectedName, StringComparison.OrdinalIgnoreCase);
            var chip = new Border
            {
                Child = row,
                BorderBrush = selected ? Ui.AccentText(this) : (Brush)FindResource("ControlStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(selected ? 2 : 1),
                Background = selected ? Ui.SelectedFill : Brushes.Transparent,
                CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3, 8, 3),
            };
            var name = e.Name;
            var link = Ui.Link(chip, () => { if (Window.GetWindow(this) is Window w) BackupDetailsWindow.Open(w, state, name); }, name);
            link.ToolTip = name + " · click for details";
            link.Margin = new Thickness(0, 0, 6, 6);
            wrap.Children.Add(link);
        }
        if (backups.Count > count)
            wrap.Children.Add(new TextBlock { Text = $"+ {backups.Count - count} older (see Backups)", FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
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

    static Border Pill(string text, Brush color) => new()
    {
        BorderBrush = color, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
        Padding = new Thickness(10, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
        Child = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = color },
    };
}
