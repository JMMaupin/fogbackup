using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FogBackup.Services;

namespace FogBackup.Views;

// Copy of a backup from one FOG server to another (0.10.0). Menu entry shown as
// soon as two servers of the settings are connected (key accepted).
//
// FogBackup creates the image record on the receiving server (same fields as
// the original), with a request line at the top of the description; that
// server's fogx-copy script copies the files from the source's storage,
// verifies them (SHA-256) and publishes its progress, followed here live.
// Nothing is ever overwritten: a backup of the same name already there blocks.
public partial class CopyView : UserControl
{
    readonly AppState state;
    List<ServerProfile> servers = [];
    FogClient? fromFog, toFog;
    ServerProfile? from, to;
    CancellationTokenSource? polling;

    IReadOnlyList<FogImage> sourceImages = [];
    IReadOnlyList<FogImage> targetImages = [];
    Dictionary<int, CopyStatus?> statuses = [];
    bool targetHasService = true;
    DateTime sourceLoadedAt = DateTime.MinValue;
    string shown = "";
    bool busy;
    bool filling;

    public CopyView(AppState state)
    {
        InitializeComponent();
        this.state = state;
        FillServers();
        Loaded += (_, _) =>
        {
            polling = new CancellationTokenSource();
            _ = PollLoopAsync(polling.Token);
        };
        Unloaded += (_, _) =>
        {
            polling?.Cancel();
            fromFog?.Dispose();
            toFog?.Dispose();
        };
    }

    // Connected servers only; by default, from the selected server to another one
    void FillServers()
    {
        servers = state.Servers.Where(s => s.Health == ServerHealth.Connected).Select(s => s.Profile).ToList();
        filling = true;
        FromBox.ItemsSource = servers.Select(s => s.DisplayName).ToList();
        ToBox.ItemsSource = servers.Select(s => s.DisplayName).ToList();
        var f = servers.IndexOf(state.Server);
        FromBox.SelectedIndex = f >= 0 ? f : servers.Count > 0 ? 0 : -1;
        ToBox.SelectedIndex = servers.FindIndex(s => s != Selected(FromBox));
        filling = false;
        SwitchServers();
    }

    ServerProfile? Selected(ComboBox box) => box.SelectedIndex >= 0 && box.SelectedIndex < servers.Count ? servers[box.SelectedIndex] : null;

    void Servers_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (filling) return;
        // Same server on both sides: the other list moves to the next server
        if (Selected(FromBox) == Selected(ToBox) && servers.Count > 1)
        {
            filling = true;
            var other = sender == FromBox ? ToBox : FromBox;
            other.SelectedIndex = servers.FindIndex(s => s != Selected((ComboBox)sender));
            filling = false;
        }
        SwitchServers();
        _ = PollOnceAsync(force: true);
    }

    void SwitchServers()
    {
        fromFog?.Dispose();
        toFog?.Dispose();
        fromFog = toFog = null;
        from = Selected(FromBox);
        to = Selected(ToBox);
        sourceImages = targetImages = [];
        statuses = [];
        shown = "";
        if (from == null || to == null || from == to)
        {
            Rows.Children.Clear();
            Show("Two connected FOG servers are needed: check Settings.", ok: false);
            return;
        }
        fromFog = AppState.ClientFor(from);
        toFog = AppState.ClientFor(to);
        sourceLoadedAt = DateTime.MinValue;
        Show("", ok: true);
    }

    // ------------------------------------------------------------ live progress

    async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await PollOnceAsync(force: false);
            try { await Task.Delay(3000, ct); } catch (TaskCanceledException) { return; }
        }
    }

    // Copies to the receiving server: every 3 s; backups of the source: every
    // 30 s (and right after a change of server)
    async Task PollOnceAsync(bool force)
    {
        var (f, t, src, dst) = (fromFog, toFog, from, to);
        if (f == null || t == null || src == null || dst == null) return;
        try
        {
            if (force || DateTime.Now - sourceLoadedAt > TimeSpan.FromSeconds(30))
            {
                var images = await f.ListImagesAsync();
                var service = await t.HasCopyServiceAsync();
                if (f != fromFog) return;   // servers changed while reading
                sourceImages = images.OrderByDescending(i => i.Created ?? DateTime.MinValue).ToList();
                targetHasService = service;
                sourceLoadedAt = DateTime.Now;
            }
            var target = await t.ListImagesAsync(withCopies: true);
            var st = new Dictionary<int, CopyStatus?>();
            foreach (var c in target.Where(i => i.IsInCopy))
                st[c.Id] = await t.GetCopyStatusAsync(c.Id);
            if (t != toFog) return;
            targetImages = target;
            statuses = st;
            Render();
        }
        catch (FogApiException e)
        {
            if (f == fromFog) Show(e.Message, ok: false);
        }
    }

    async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        await PollOnceAsync(force: true);
        RefreshButton.IsEnabled = true;
    }

    // ------------------------------------------------------------ display

    FogImage? OnTarget(string name) =>
        targetImages.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    void Render()
    {
        // Copies to this server whose original is not in the list (another
        // source, or original removed since): first, so they can be followed
        var foreign = targetImages.Where(i => i.IsInCopy && !sourceImages.Any(s => s.Name.Equals(i.Name, StringComparison.OrdinalIgnoreCase))).ToList();
        var key = string.Join("|", sourceImages.Select(i => $"{i.Id}:{i.ServerBytes}"))
                  + "#" + string.Join("|", targetImages.Select(i => $"{i.Id}:{i.Name}:{i.Description.Length}:{i.Description[..Math.Min(20, i.Description.Length)]}"))
                  + "#" + string.Join("|", statuses.Select(s => $"{s.Key}:{s.Value?.State}:{s.Value?.Percent}:{s.Value?.Step}"))
                  + $"#{targetHasService}#{busy}";
        if (key == shown) return;
        shown = key;

        Sub.Text = $"Copy a backup from {from!.DisplayName} to {to!.DisplayName}. {to.DisplayName} checks every file before the copy can be restored.";
        if (!targetHasService)
            Show($"{to.DisplayName} cannot receive copies yet: fogx-copy is not installed there (see INSTALL.md, update fogx).", ok: false);
        Rows.Children.Clear();
        foreach (var c in foreign)
            Rows.Children.Add(Row(null, c));
        foreach (var s in sourceImages)
            Rows.Children.Add(Row(s, OnTarget(s.Name)));
        if (Rows.Children.Count == 0)
            Rows.Children.Add(new TextBlock
            {
                Margin = new Thickness(18, 16, 18, 16), FontSize = 14, Opacity = 0.75,
                Text = $"No backup on {from.DisplayName}.",
            });
    }

    // A backup of the source (s) and its state on the receiving server (t)
    FrameworkElement Row(FogImage? s, FogImage? t)
    {
        var img = s ?? t!;
        var grid = new Grid { Margin = new Thickness(18, 12, 18, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Add(grid, 0, new TextBlock { Text = img.Created?.ToString("d MMM yyyy HH:mm") ?? "", FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        var name = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        name.Inlines.Add(new Run(img.Name) { FontWeight = FontWeights.SemiBold });
        if (s == null) name.Inlines.Add(new Run("\nnot on " + from!.DisplayName) { FontSize = 12, Foreground = Brushes.Gray });
        Add(grid, 1, name);
        Add(grid, 2, new TextBlock { Text = s != null ? DiskBar.Gb(s.ServerBytes) : "", FontSize = 13, VerticalAlignment = VerticalAlignment.Center });

        var (status, buttons) = StateOf(s, t);
        Add(grid, 3, status);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in buttons) actions.Children.Add(b);
        Add(grid, 4, actions);

        return new Border
        {
            BorderBrush = (Brush)FindResource("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = grid,
        };
    }

    (FrameworkElement Status, List<Button> Buttons) StateOf(FogImage? s, FogImage? t)
    {
        var buttons = new List<Button>();
        var dest = to!.DisplayName;
        if (t == null)
        {
            var copy = Action("Copy", () => CopyAsync(s!));
            copy.IsEnabled = !busy && targetHasService && s!.ServerBytes > 0;
            if (s!.ServerBytes == 0) copy.ToolTip = "Empty backup (not finished or failed): nothing to copy";
            buttons.Add(copy);
            return (Note($"Not on {dest}", Brushes.Gray), buttons);
        }
        if (!t.IsInCopy)
            return (Note($"On {dest}", (Brush)FindResource("OkBrush")), buttons);

        statuses.TryGetValue(t.Id, out var st);
        if (t.CopyFailed)
        {
            // Retrying needs the source (record and storage): only from its row
            if (s != null) buttons.Add(Action("Retry", () => RetryAsync(s, t)));
            buttons.Add(Action("Discard", () => CancelAsync(t, st)));
            return (Note("Copy failed: " + (st?.Message is { Length: > 0 } m ? m : "see /var/log/fogx-copy.log on " + dest),
                         (Brush)FindResource("FailBrush")), buttons);
        }
        // Copy requested: waiting, or in progress
        buttons.Add(Action("Cancel", () => CancelAsync(t, st)));
        if (st == null || st.State != "running" && st.State != "done")
            return (Note($"Waiting for {dest} to start the copy (one copy at a time)…", (Brush)FindResource("WarnBrush")), buttons);
        return (Progress(st), buttons);
    }

    FrameworkElement Progress(CopyStatus st)
    {
        var box = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var left = st.EtaSeconds is int e && e > 0
            ? e < 60 ? " · less than a minute left" : $" · about {Math.Ceiling(e / 60.0):0} min left"
            : "";
        var bytes = st.BytesTotal > 0 ? $" · {DiskBar.Gb(st.BytesDone)} of {DiskBar.Gb(st.BytesTotal)}" : "";
        box.Children.Add(new TextBlock { Text = $"{st.Percent} % · {st.Step}{bytes}{left}", FontSize = 12, TextWrapping = TextWrapping.Wrap });
        box.Children.Add(new ProgressBar
        {
            Height = 6, Margin = new Thickness(0, 5, 0, 0), Maximum = 100, Value = st.Percent,
            Foreground = (Brush)FindResource("WindowsBrush"),
        });
        // No news for 5 min (server clock): reported, nothing decided
        if (st.Updated is DateTime u && DateTime.Now - u > TimeSpan.FromMinutes(5))
            box.Children.Add(new TextBlock
            {
                Text = $"No progress since {u:HH:mm}: the copy may be stuck (network or storage).",
                FontSize = 12, Foreground = (Brush)FindResource("WarnBrush"), TextWrapping = TextWrapping.Wrap,
            });
        return box;
    }

    static TextBlock Note(string text, Brush color) => new()
    {
        Text = text, FontSize = 13, Foreground = color, TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
    };

    Button Action(string text, Func<Task> act)
    {
        var b = new Button { Content = text, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(6, 0, 0, 0), IsEnabled = !busy };
        b.Click += async (_, _) => await RunAsync(act);
        return b;
    }

    static void Add(Grid g, int col, UIElement e)
    {
        Grid.SetColumn(e, col);
        g.Children.Add(e);
    }

    void Show(string text, bool ok)
    {
        Result.Text = text;
        Result.Foreground = ok ? (Brush)FindResource("OkBrush") : (Brush)FindResource("FailBrush");
    }

    // ------------------------------------------------------------ actions

    async Task RunAsync(Func<Task> act)
    {
        if (busy) return;
        busy = true;
        shown = "";
        Render();
        try { await act(); }
        catch (FogApiException e) { Show(e.Message, ok: false); }
        catch (Exception e) when (e is SocketException or ArgumentException) { Show(e.Message, ok: false); }
        finally
        {
            busy = false;
            await PollOnceAsync(force: true);
        }
    }

    async Task CopyAsync(FogImage s)
    {
        var (f, t, src, dst) = (fromFog!, toFog!, from!, to!);
        Show($"Asking {dst.DisplayName} to copy {s.Name}…", ok: true);
        // Nothing is overwritten: name already taken on the receiving server → refused
        if ((await t.ListImagesAsync(withCopies: true)).Any(i => i.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase)))
            throw new FogApiException($"{dst.DisplayName} already has a backup named {s.Name}: nothing was copied");
        await RequestCopyAsync(s);
        Show($"Copy of {s.Name} asked: {dst.DisplayName} starts it within 15 seconds.", ok: true);
    }

    // Record of the copy on the receiving server, with the request line
    async Task RequestCopyAsync(FogImage s)
    {
        var (f, t, src, dst) = (fromFog!, toFog!, from!, to!);
        // A backup still being written is not copied
        if ((await f.ImageTasksAsync(s.Id)).Any(x => x.TypeId == FogClient.TaskCapture && x.IsActive))
            throw new FogApiException($"{s.Name} is still being written on {src.DisplayName}: copy it once the backup is finished");

        // Where the source's files are: the master node of its storage group
        var node = await f.GetMasterNodeAsync(src.StorageGroupId)
                   ?? throw new FogApiException($"{src.DisplayName} does not say where its backups are stored (no master storage node)");
        var ip = IPAddress.TryParse(node.Ip, out var a) ? a
                 : (await Dns.GetHostAddressesAsync(node.Ip)).FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork)
                   ?? throw new FogApiException($"Cannot find the address of {src.DisplayName}'s storage ({node.Ip})");

        var raw = await f.GetImageJsonAsync(s.Id);
        var source = src.DisplayName.Replace('\n', ' ').Replace('\r', ' ');
        var desc = $"{FogImage.CopyMark}src={ip}:{node.Path} from={source}\n{s.Description}";
        await t.CreateImageCopyAsync(raw, desc, dst.StorageGroupId);
    }

    // Retry: the failed record is replaced by a new request (the FogBackup role
    // does not edit images); fogx-copy keeps its state per image folder and
    // keeps the files already verified
    async Task RetryAsync(FogImage s, FogImage t)
    {
        await toFog!.DeleteImageAsync(t.Id);
        await RequestCopyAsync(s);
        Show($"Copy of {s.Name} restarted: the files already checked are kept.", ok: true);
    }

    async Task CancelAsync(FogImage t, CopyStatus? st)
    {
        var dest = to!.DisplayName;
        if (MessageBox.Show(Window.GetWindow(this),
                $"Stop the copy of {t.Name} to {dest}?\n\nWhat was already copied to {dest} is removed. "
                + $"The original on {(from?.DisplayName ?? "the other server")} is not touched.",
                "Cancel the copy", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        // Once the record is deleted, fogx-copy stops the copy (20 s at most) and
        // removes the folder it created; for a failed copy, after a minute
        await toFog!.DeleteImageAsync(t.Id);
        Show(t.CopyPending && st == null ? $"Copy of {t.Name} cancelled."
             : t.CopyFailed ? $"Copy of {t.Name} discarded: {dest} removes what was copied within a minute."
             : $"Copy of {t.Name} stopping: {dest} removes what was copied within 20 seconds.", ok: true);
    }
}
