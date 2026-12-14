using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Services;

namespace FogBackup.Views;

// All backups, all servers together (0.11.0): one row per backup (most recent
// at the top), one column per server of the settings. Filter All / By PC /
// This PC. A click opens the details window; "Copy here" requests the copy
// directly (nothing is overwritten or deleted).
public partial class BackupsView : UserControl
{
    // Filter kept during the session: 0 All, 1 By PC, 2 This PC
    static int filter = 2;
    static string? pcFilter;   // PcIdentity.Key (MAC address) of the PC chosen in "By PC"

    sealed record PcItem(string Key, string Label);

    readonly AppState state;
    readonly Action<string> navigate;
    IDisposable? watch;
    string shown = "";
    bool busy;
    bool localAsked;   // one search for local copies each time the screen opens

    public BackupsView(AppState state, Action<string> navigate)
    {
        InitializeComponent();
        this.state = state;
        this.navigate = navigate;
        Loaded += (_, _) =>
        {
            watch = state.Catalog.Watch();
            state.Catalog.Changed += Render;
            state.Catalog.Notice += OnNotice;
            state.Changed += Render;
            state.LocalCopies.Changed += Render;
            BackupDetailsWindow.SelectionChanged += Render;
            localAsked = false;
            Render();
        };
        Unloaded += (_, _) =>
        {
            watch?.Dispose();
            state.Catalog.Changed -= Render;
            state.Catalog.Notice -= OnNotice;
            state.Changed -= Render;
            state.LocalCopies.Changed -= Render;
            BackupDetailsWindow.SelectionChanged -= Render;
        };
    }

    void OnNotice(string text, bool ok)
    {
        Status.Text = text;
        Status.Opacity = 1;
        Status.Foreground = Ui.Res(this, ok ? "OkBrush" : "FailBrush");
    }

    List<BackupEntry> Filtered()
    {
        var all = state.Catalog.Entries;
        return filter switch
        {
            1 when pcFilter != null => all.Where(e => e.PcKey.Equals(pcFilter, StringComparison.OrdinalIgnoreCase)).ToList(),
            2 => all.Where(e => e.IsThisPc).ToList(),
            _ => all.ToList(),
        };
    }

    void Render()
    {
        var cat = state.Catalog;
        var servers = cat.Servers;
        // A PC = a MAC address: its names on the other servers in brackets
        var pcs = cat.Entries.Select(e => e.Owner).OfType<PcIdentity>().DistinctBy(o => o.Key)
            .Select(o => new PcItem(o.Key, o.Names.Count > 1 ? $"{o.Name} (also {string.Join(", ", o.Names.Where(n => !n.Equals(o.Name, StringComparison.OrdinalIgnoreCase)))})" : o.Name))
            .OrderBy(p => p.Label, StringComparer.OrdinalIgnoreCase).ToList();
        if (filter == 1 && (pcFilter == null || !pcs.Any(p => p.Key.Equals(pcFilter, StringComparison.OrdinalIgnoreCase))))
            pcFilter = pcs.FirstOrDefault(p => cat.Entries.Any(e => e.IsThisPc && e.PcKey == p.Key))?.Key ?? pcs.FirstOrDefault()?.Key;
        // Copies on the drives of the PC: searched once the backups are known
        if (!localAsked && cat.LoadedAt != DateTime.MinValue)
        {
            localAsked = true;
            state.LocalCopies.Scan();
        }
        var local = state.LocalCopies;
        var list = Filtered();
        var trashCount = servers.Sum(s => s.Trash.Items.Count);

        var key = $"{filter}|{pcFilter}|{BackupDetailsWindow.SelectedName}|{state.Server.DisplayName}|{busy}|{trashCount}|L{local.Version}{local.Scanning}|"
                  + string.Join(";", servers.Select(s => $"{s.Profile.DisplayName}:{s.Online}"))
                  + string.Join(";", list.Select(e => e.Name + ":" + string.Join(",", e.Cells.Select(c => $"{c.State}{c.Copy?.Percent}{c.Copy?.State}"))));
        if (key == shown) return;
        shown = key;

        TrashButton.Content = trashCount > 0 ? $"Trash ({trashCount})" : "Trash";
        RenderFilters(pcs);
        if (cat.LoadedAt == DateTime.MinValue)
        {
            Rows.Children.Clear();
            Rows.Children.Add(Message("Reading the FOG servers…"));
            return;
        }
        var online = servers.Count(s => s.Online);
        Sub.Text = $"{list.Count} backup{(list.Count == 1 ? "" : "s")} · {online} of {servers.Count} server{(servers.Count == 1 ? "" : "s")} reachable"
                   + (servers.Count > 1 ? $" · new backups go to {state.Server.DisplayName}" : "");

        Rows.Children.Clear();
        Rows.Children.Add(Header(servers));
        if (list.Count == 0)
        {
            Rows.Children.Add(Message(filter == 2 ? "No backup of this PC yet." : "No backup."));
            return;
        }
        foreach (var e in list)
            Rows.Children.Add(Row(e, servers));
    }

    void RenderFilters(IReadOnlyList<PcItem> pcs)
    {
        Filters.Children.Clear();
        Filters.Children.Add(Ui.Segmented(["All", "By PC", "This PC"], filter, i => { filter = i; shown = ""; Render(); }, "Show"));
        if (filter != 1 || pcs.Count == 0) return;
        var box = new ComboBox { ItemsSource = pcs, DisplayMemberPath = nameof(PcItem.Label), SelectedItem = pcs.FirstOrDefault(p => p.Key == pcFilter), MinWidth = 200, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(box, "PC");
        box.SelectionChanged += (_, _) =>
        {
            pcFilter = (box.SelectedItem as PcItem)?.Key;
            shown = "";
            Render();
        };
        Filters.Children.Add(box);
    }

    // ------------------------------------------------------------ table

    static Grid Columns(int servers)
    {
        var g = new Grid { Margin = new Thickness(16, 0, 16, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        for (var i = 0; i < servers; i++)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        // Local: copies on the drives of this PC (0.12.2)
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        return g;
    }

    FrameworkElement Header(IReadOnlyList<ServerData> servers)
    {
        var g = Columns(servers.Count);
        g.Margin = new Thickness(16, 10, 16, 8);
        Ui.Add(g, 0, Ui.Text("Backup", 13, 0.7, bold: true));
        Ui.Add(g, 1, Ui.Text("Size", 13, 0.7, bold: true));
        for (var i = 0; i < servers.Count; i++)
        {
            var s = servers[i];
            var head = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            head.Children.Add(Ui.Text(s.Profile.DisplayName, 13, 0.7, bold: true, wrap: false));
            if (servers.Count > 1 && s.Profile == state.Server) head.Children.Add(Ui.Chip("target", "#005FB8", "#FFFFFF", 6));
            if (!s.Online) head.Children.Add(Ui.Chip(s.Short, "#ECECEC", "#5F5F5F", 6));
            head.ToolTip = s.Online ? ServerProfile.HostOf(s.Profile.Url) : s.Error;
            Ui.Add(g, 2 + i, head);
        }
        var localHead = Ui.Text(state.LocalCopies.Scanning ? "Local…" : "Local", 13, 0.7, bold: true, wrap: false);
        localHead.ToolTip = "Copies on the drives of this PC (USB SSD, other disk), found the way FogBackup Rescue finds them, "
                            + "whatever the folder names. Click a dot to open the folder.";
        Ui.Add(g, 2 + servers.Count, localHead);
        return new Border
        {
            Child = g, BorderBrush = Ui.Res(this, "CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(0, 0, 0, 1),
        };
    }

    FrameworkElement Row(BackupEntry e, IReadOnlyList<ServerData> servers)
    {
        var g = Columns(servers.Count);
        g.Margin = new Thickness(16, 8, 16, 8);
        var top = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        top.Inlines.Add(new System.Windows.Documents.Run(e.Pc.Length > 0 ? e.Pc : e.Name) { FontWeight = FontWeights.SemiBold, FontSize = 14 });
        if (e.IsThisPc) top.Inlines.Add(new System.Windows.Documents.Run("  This PC") { FontSize = 12, Foreground = Ui.AccentText(this), FontWeight = FontWeights.SemiBold });
        var detail = string.Join(" · ", new[] { Ui.When(e.Created), e.Note.Length > 0 ? e.Note : e.Kind }.Where(x => x.Length > 0));
        top.Inlines.Add(new System.Windows.Documents.Run("\n" + detail) { FontSize = 13, Foreground = Brushes.Gray });
        var link = Ui.Link(top, () => Open(e), $"Details of {e.Name}");
        link.ToolTip = e.Name;
        Ui.Add(g, 0, link);
        Ui.Add(g, 1, Ui.Text(e.Size > 0 ? Ui.Gb(e.Size) : "", 14, wrap: false));
        for (var i = 0; i < servers.Count; i++)
            Ui.Add(g, 2 + i, Cell(e, e.On(servers[i].Profile)!, servers[i]));
        if (LocalCell(e) is { } local) Ui.Add(g, 2 + servers.Count, local);

        var selected = e.Name.Equals(BackupDetailsWindow.SelectedName, StringComparison.OrdinalIgnoreCase);
        return new Border
        {
            Child = g, BorderBrush = Ui.Res(this, "CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(0, 0, 0, 1),
            Background = selected ? Ui.SelectedFill : Brushes.Transparent,
        };
    }

    FrameworkElement Cell(BackupEntry e, ServerCell c, ServerData s)
    {
        var ok = Ui.Res(this, "OkBrush");
        var blue = Ui.Res(this, "WindowsBrush");
        var warn = Ui.Res(this, "WarnBrush");
        switch (c.State)
        {
            case Presence.Stored:
                return Ui.Link(Ui.Icon(Ui.GlyphCheck, "Stored", ok), () => Open(e), $"{e.Name} on {s.Profile.DisplayName}: stored");
            case Presence.Missing:
                if (!e.StoredSomewhere) return Ui.Text("—", 13, 0.5);
                var copy = Ui.Link(Ui.Icon(Ui.GlyphAdd, "Copy here", blue), () => Run(() => state.Catalog.CopyAsync(e, s.Profile)),
                                   $"Copy {e.Name} to {s.Profile.DisplayName}");
                copy.IsEnabled = !busy && s.HasCopyService;
                if (!s.HasCopyService) copy.ToolTip = $"{s.Profile.DisplayName} cannot receive copies: fogx-copy is not installed there";
                return copy;
            case Presence.Copying:
                var box = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
                box.Children.Add(Ui.Text(c.Copy is { State: "running" } st ? (st.Step.StartsWith("Checking", StringComparison.Ordinal) ? $"Checking {st.Percent} %" : $"Copying {st.Percent} %") : "Waiting…", 12));
                box.Children.Add(new ProgressBar { Height = 4, Maximum = 100, Value = c.Copy?.Percent ?? 0, Margin = new Thickness(0, 4, 0, 0), Foreground = blue });
                var l = Ui.Link(box, () => Open(e), $"Copy of {e.Name} to {s.Profile.DisplayName}");
                l.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                l.HorizontalAlignment = HorizontalAlignment.Stretch;
                return l;
            case Presence.CopyFailed:
                return Ui.Link(Ui.Icon(Ui.GlyphWarn, "Copy failed", warn), () => Open(e), $"Copy of {e.Name} to {s.Profile.DisplayName} failed");
            case Presence.InTrash:
                return Ui.Link(Ui.Icon(Ui.GlyphTrash, "In trash", Brushes.Gray), () => Open(e), $"{e.Name} in the trash of {s.Profile.DisplayName}");
            case Presence.MovingToTrash:
                return Ui.Text("Moving to trash…", 12, 0.7);
            case Presence.PuttingBack:
                return Ui.Text("Putting back…", 12, 0.7);
            case Presence.Capturing:
                return Ui.Link(Ui.Text("Backing up…", 12, 0.85), () => Open(e), $"{e.Name}: backup in progress on {s.Profile.DisplayName}");
            default:
                var off = Ui.Text("—", 13, 0.5);
                off.ToolTip = $"{s.Profile.DisplayName}: {s.Why}";
                return off;
        }
    }

    // Green dot: a copy of the backup on a drive of this PC; a click opens its
    // folder in Explorer
    FrameworkElement? LocalCell(BackupEntry e)
    {
        var folders = state.LocalCopies.Of(e.Name);
        if (folders.Count == 0) return null;
        var dot = new StackPanel { Orientation = Orientation.Horizontal };
        dot.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 12, Height = 12, Fill = Ui.Res(this, "OkBrush"), VerticalAlignment = VerticalAlignment.Center,
        });
        if (folders.Count > 1) dot.Children.Add(new TextBlock { Text = $" {folders.Count}", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        var link = Ui.Link(dot, () => OpenFolder(folders[0]), $"Open the copy of {e.Name} on this PC");
        link.ToolTip = (folders.Count == 1 ? "Copy on this PC:\n" : $"{folders.Count} copies on this PC:\n")
                       + string.Join("\n", folders) + "\nClick to open the folder.";
        return link;
    }

    void OpenFolder(string folder)
    {
        if (Demo.On) return;
        if (!System.IO.Directory.Exists(folder))
        {
            OnNotice($"{folder} is no longer there (drive unplugged, folder moved?). Looking again…", false);
            state.LocalCopies.Scan();
            return;
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    TextBlock Message(string text) => new()
    {
        Margin = new Thickness(18, 16, 18, 16), FontSize = 14, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Text = text,
    };

    void Open(BackupEntry e)
    {
        if (Window.GetWindow(this) is Window w) BackupDetailsWindow.Open(w, state, e.Name);
    }

    async void Run(Func<Task> act)
    {
        if (busy) return;
        busy = true;
        Render();
        try { await act(); }
        catch (FogApiException ex) { OnNotice(ex.Message, false); }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ArgumentException or System.Net.Http.HttpRequestException)
        {
            OnNotice(ex.Message, false);
        }
        finally
        {
            busy = false;
            shown = "";
            Render();
        }
    }

    void Trash_Click(object sender, RoutedEventArgs e) => navigate("trash");

    async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        await state.Catalog.RefreshAsync(full: true);
        state.LocalCopies.Scan();
        RefreshButton.IsEnabled = true;
    }
}
