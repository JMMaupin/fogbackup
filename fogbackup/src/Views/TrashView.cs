using System.Windows;
using System.Windows.Controls;
using FogBackup.Services;

namespace FogBackup.Views;

// Trashes of the servers (0.11.0, fogx-trash): a backup put in the trash stays
// there 30 days on ITS server, then that server deletes it for good. Put back
// restores it (same name, same note); Delete now deletes it at once, after a
// confirmation (cannot be undone).
public sealed class TrashView : UserControl
{
    static int filter;   // 0: all servers; otherwise the n-th server with a trash

    readonly AppState state;
    readonly TextBlock sub = Ui.Text("Reading the FOG servers…", 14, 0.75);
    readonly WrapPanel filters = new() { Margin = new Thickness(0, 14, 0, 0) };
    readonly StackPanel rows = new();
    readonly TextBlock note = Ui.Text("", 13, 0.75);
    readonly TextBlock status = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    IDisposable? watch;
    string shown = "";
    bool busy;

    public TrashView(AppState state)
    {
        this.state = state;
        var root = new DockPanel();
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "Trash", FontSize = 28, FontWeight = FontWeights.SemiBold });
        titles.Children.Add(sub);
        root.Children.Add(Ui.Docked(titles, Dock.Top));
        root.Children.Add(Ui.Docked(filters, Dock.Top));
        var foot = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        foot.Children.Add(note);
        foot.Children.Add(status);
        root.Children.Add(Ui.Docked(foot, Dock.Bottom));
        root.Children.Add(new Border
        {
            Style = (Style)FindResource("Card"), Padding = new Thickness(0), Margin = new Thickness(0, 12, 0, 0),
            Child = new ScrollViewer { Content = rows, Style = (Style)Application.Current.FindResource("PageScroll") },
        });
        Content = root;
        Loaded += (_, _) =>
        {
            watch = state.Catalog.Watch();
            state.Catalog.Changed += Render;
            state.Catalog.Notice += OnNotice;
            Render();
        };
        Unloaded += (_, _) =>
        {
            watch?.Dispose();
            state.Catalog.Changed -= Render;
            state.Catalog.Notice -= OnNotice;
        };
    }

    void OnNotice(string text, bool ok)
    {
        status.Text = text;
        status.Foreground = Ui.Res(this, ok ? "OkBrush" : "FailBrush");
    }

    void Render()
    {
        var cat = state.Catalog;
        var withTrash = cat.Servers.Where(s => s.Online && s.Trash.Available).ToList();
        if (filter > withTrash.Count) filter = 0;
        var shownServers = filter == 0 ? withTrash : [withTrash[filter - 1]];
        var items = shownServers.SelectMany(s => s.Trash.Items.Select(t => (Server: s, Item: t)))
                                .OrderByDescending(x => x.Item.Deleted ?? DateTime.MinValue).ToList();
        var pending = cat.Entries.SelectMany(e => e.Cells.Where(c => c.State == Presence.PuttingBack).Select(c => (c.Server, e.Name))).ToList();
        var key = $"{filter}|{busy}|{cat.LoadedAt == DateTime.MinValue}|"
                  + string.Join(";", cat.Servers.Select(s => $"{s.Profile.DisplayName},{s.Online},{s.Trash.Available}"))
                  + string.Join(";", items.Select(x => x.Server.Profile.DisplayName + x.Item.Key)) + string.Join(";", pending);
        if (key == shown) return;
        shown = key;

        var all = withTrash.SelectMany(s => s.Trash.Items).ToList();
        sub.Text = cat.LoadedAt == DateTime.MinValue ? "Reading the FOG servers…"
            : $"Each server keeps a backup 30 days in its trash, then deletes it for good · {all.Count} backup{(all.Count == 1 ? "" : "s")}, {Ui.Gb(all.Sum(i => i.Size))}";
        filters.Children.Clear();
        if (withTrash.Count > 1)
            filters.Children.Add(Ui.Segmented(["All servers", .. withTrash.Select(s => s.Profile.DisplayName)], filter,
                i => { filter = i; shown = ""; Render(); }, "Server"));

        var missing = cat.Servers.Where(s => !s.Online || !s.Trash.Available).ToList();
        note.Text = string.Join(" ", missing.Select(s => s.Online
                        ? $"{s.Profile.DisplayName} has no trash yet: update fogx on it (fogx-trash)."
                        : $"{s.Profile.DisplayName} can't be read ({s.Why}): its trash isn't shown."))
                    + (missing.Count > 0 ? " " : "") + "Put back restores a backup on the same server, with its name and note.";

        rows.Children.Clear();
        if (items.Count == 0)
        {
            rows.Children.Add(new TextBlock { Text = "Nothing in the trash.", FontSize = 14, Opacity = 0.7, Margin = new Thickness(18, 16, 18, 16) });
            return;
        }
        foreach (var (s, t) in items)
            rows.Children.Add(Row(s, t, pending.Any(p => p.Server == s.Profile && p.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase))));
    }

    FrameworkElement Row(ServerData s, TrashItem t, bool puttingBack)
    {
        var g = new Grid { Margin = new Thickness(16, 10, 16, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var entry = state.Catalog.Find(t.Name);
        var pc = entry?.Pc is { Length: > 0 } p ? p : t.Name;
        var title = Ui.TwoLines(pc + (entry?.IsThisPc == true ? "  (this PC)" : ""), $"Backup of {Ui.When(t.Created)}");
        title.ToolTip = t.Name;
        Ui.Add(g, 0, title);
        Ui.Add(g, 1, Ui.Text(s.Profile.DisplayName, 14, wrap: false));
        Ui.Add(g, 2, Ui.Text(Ui.Gb(t.Size), 14, wrap: false));
        var days = t.PurgeAfter is DateTime d ? Math.Max(0, (int)Math.Ceiling((d - DateTime.Now).TotalDays)) : 30;
        var when = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var left = new System.Windows.Documents.Run(days == 0 ? "today" : $"in {days} days") { FontWeight = FontWeights.SemiBold };
        if (days <= 7) left.Foreground = Ui.Res(this, "WarnBrush");   // otherwise the theme's colour
        when.Inlines.Add(left);
        when.Inlines.Add(new System.Windows.Documents.Run($"\nmoved here {Ui.When(t.Deleted)}") { FontSize = 12, Foreground = System.Windows.Media.Brushes.Gray });
        Ui.Add(g, 3, when);
        var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (puttingBack) acts.Children.Add(Ui.Text("Putting back…", 13, 0.7));
        else
        {
            var put = Ui.Button("Put back", () => Run(() => state.Catalog.PutBackAsync(s.Profile, t)));
            var del = Ui.Button("Delete now…", () => Run(() => ConfirmPurgeAsync(s, t)));
            put.IsEnabled = del.IsEnabled = !busy;
            acts.Children.Add(put);
            acts.Children.Add(del);
        }
        Ui.Add(g, 4, acts);
        return new Border
        {
            Child = g, BorderBrush = Ui.Res(this, "CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(0, 0, 0, 1),
        };
    }

    async Task ConfirmPurgeAsync(ServerData s, TrashItem t)
    {
        var where = s.Profile.DisplayName;
        var others = state.Catalog.Find(t.Name)?.Cells.Where(c => c.Server != s.Profile && c.State == Presence.Stored)
                         .Select(c => c.Server.DisplayName).ToList() ?? [];
        if (MessageBox.Show(Window.GetWindow(this)!,
                $"Delete this backup for good?\n\n{t.Name} · {Ui.Gb(t.Size)} · in the trash of {where}\n\n"
                + $"It is erased from {where} now and can't be put back.\n"
                + (others.Count > 0 ? $"The copy on {string.Join(" and ", others)} is not touched." : "No other server has this backup."),
                "Delete for good", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await state.Catalog.PurgeAsync(s.Profile, t);
    }

    async void Run(Func<Task> act)
    {
        if (busy) return;
        busy = true;
        shown = "";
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
}
