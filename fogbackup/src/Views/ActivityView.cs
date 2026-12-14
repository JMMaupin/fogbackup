using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Services;

namespace FogBackup.Views;

// What happens on all servers (0.11.0, replaces "Copy backups"): backups,
// restores and copies in progress, with their step, progress and Cancel;
// failed copies (Retry, Discard); latest outcomes (fogx-events events and
// trash actions).
public sealed class ActivityView : UserControl
{
    readonly AppState state;
    readonly Action<string> navigate;
    readonly TextBlock sub = Ui.Text("Reading the FOG servers…", 14, 0.75);
    readonly Button trashButton = new() { Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0) };
    readonly StackPanel content = new();
    readonly TextBlock status = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    IDisposable? watch;
    string shown = "";
    bool busy;

    public ActivityView(AppState state, Action<string> navigate)
    {
        this.state = state;
        this.navigate = navigate;
        var root = new DockPanel();
        var head = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        trashButton.Click += (_, _) => navigate("trash");
        var refresh = new Button { Content = "Refresh", Padding = new Thickness(14, 5, 14, 5) };
        refresh.Click += async (_, _) =>
        {
            refresh.IsEnabled = false;
            await state.Catalog.RefreshAsync(full: true);
            refresh.IsEnabled = true;
        };
        buttons.Children.Add(trashButton);
        buttons.Children.Add(refresh);
        head.Children.Add(Ui.Docked(buttons, Dock.Right));
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "Activity", FontSize = 28, FontWeight = FontWeights.SemiBold });
        titles.Children.Add(sub);
        head.Children.Add(titles);
        root.Children.Add(Ui.Docked(head, Dock.Top));
        root.Children.Add(Ui.Docked(status, Dock.Bottom));
        root.Children.Add(new ScrollViewer { Content = content, Style = (Style)Application.Current.FindResource("PageScroll"), Margin = new Thickness(0, 12, 0, 0) });
        Content = root;

        Loaded += (_, _) =>
        {
            watch = state.Catalog.Watch();
            state.Catalog.Changed += Render;
            state.Catalog.Notice += OnNotice;
            state.DriveCopy.Changed += Render;
            Render();
        };
        Unloaded += (_, _) =>
        {
            watch?.Dispose();
            state.Catalog.Changed -= Render;
            state.Catalog.Notice -= OnNotice;
            state.DriveCopy.Changed -= Render;
        };
    }

    void OnNotice(string text, bool ok)
    {
        status.Text = text;
        status.Foreground = Ui.Res(this, ok ? "OkBrush" : "FailBrush");
    }

    // ------------------------------------------------------------ data

    sealed record Running(ServerData Server, FogTask? Task, FogImage? Copy, CopyStatus? CopyStatus, BackupEntry? Entry, Presence? Pending);
    sealed record Done(DateTime? Time, string Kind, string Title, string Sub);

    List<Running> InProgress()
    {
        var list = new List<Running>();
        foreach (var s in state.Catalog.Servers.Where(s => s.Online))
        {
            foreach (var t in s.Active.Where(t => t.TypeId is FogClient.TaskCapture or FogClient.TaskDeploy or FogClient.TaskEnrollSecureBoot))
                list.Add(new(s, t, null, null, null, null));
            foreach (var c in s.Images.Where(i => i.IsInCopy && !i.CopyFailed))
                list.Add(new(s, null, c, s.Copies.GetValueOrDefault(c.Id), state.Catalog.Find(c.Name), null));
        }
        foreach (var e in state.Catalog.Entries)
            foreach (var c in e.Cells.Where(c => c.State is Presence.MovingToTrash or Presence.PuttingBack))
                if (state.Catalog.DataOf(c.Server) is { } s)
                    list.Add(new(s, null, null, null, e, c.State));
        return list;
    }

    List<(ServerData Server, BackupEntry Entry, FogImage Copy, CopyStatus? Status)> Failed() =>
        state.Catalog.Servers.Where(s => s.Online)
            .SelectMany(s => s.Images.Where(i => i.CopyFailed)
                .Select(i => (s, state.Catalog.Find(i.Name)!, i, s.Copies.GetValueOrDefault(i.Id))))
            .Where(x => x.Item2 != null).ToList();

    List<Done> Recent()
    {
        var all = new List<(DateTime? Time, string Server, string Kind, string Key, Done Item)>();
        foreach (var s in state.Catalog.Servers)
        {
            var where = s.Profile.DisplayName;
            foreach (var ev in s.Events.Where(ev => ev.State is "done" or "failed" or "cancelled"))
            {
                var mins = ev.Minutes is int m ? $" · {m} min" : "";
                var (title, detail) = (ev.Kind, ev.State) switch
                {
                    ("backup", "done") => ($"Backed up · {ev.Host}", $"To {where} · {ev.Image}{mins}"),
                    ("backup", _) => ($"Backup {ev.State} · {ev.Host}", $"On {where} · {ev.Image}"),
                    ("restore", "done") => ($"Restored · {ev.Host}", $"From {where} · {ev.Image}{mins}"),
                    ("restore", _) => ($"Restore {ev.State} · {ev.Host}", $"From {where} · {ev.Image}"),
                    ("copy", "done") => ($"Copied · {ev.Image}", $"{(ev.Source.Length > 0 ? ev.Source : "?")} → {where} · checked"),
                    ("copy", _) => ($"Copy {ev.State} · {ev.Image}", $"{(ev.Source.Length > 0 ? ev.Source : "?")} → {where}"),
                    ("shrink", "done") => ($"Copy for a smaller disk made · {ev.Image}", $"On {where}"),
                    _ => ($"{ev.Kind} {ev.State} · {ev.Image}", $"On {where}"),
                };
                all.Add((ev.Time, where, ev.Kind + ev.State, ev.Image, new(ev.Time, ev.State == "done" ? "ok" : ev.State == "failed" ? "failed" : "cancelled", title, detail)));
            }
            foreach (var a in s.Trash.Recent)
            {
                var (title, detail) = a.Action switch
                {
                    "trashed" => ($"Moved to trash · {a.Name}", $"On {where} · {Ui.Gb(a.Size)} · 30 days to put it back"),
                    "put_back" => ($"Put back · {a.Name}", $"On {where}"),
                    "purged" => ($"Deleted for good · {a.Name}", $"From {where} · {Ui.Gb(a.Size)}"),
                    _ => ($"Deleted after 30 days in the trash · {a.Name}", $"From {where} · {Ui.Gb(a.Size)}"),
                };
                all.Add((a.Time, where, a.Action, a.Name, new(a.Time, a.Action == "put_back" ? "ok" : "trash", title, detail)));
            }
        }
        // Copies to a drive of this PC since FogBackup started
        foreach (var j in state.DriveCopy.Recent)
        {
            var (kind, title) = j.State switch
            {
                DriveCopyState.Done => ("ok", $"Copied to {j.Drive.DisplayName} · {j.Name}"),
                DriveCopyState.Cancelled => ("cancelled", $"Copy to {j.Drive.DisplayName} cancelled · {j.Name}"),
                _ => ("failed", $"Copy to {j.Drive.DisplayName} failed · {j.Name}"),
            };
            all.Add((j.Finished, "this PC", "drive" + j.Started.Ticks, j.Name,
                     new(j.Finished, kind, title, $"From {j.Server.DisplayName} · {j.Message}")));
        }
        // The same event repeated (older relay) is shown only once
        return all.OrderByDescending(x => x.Time ?? DateTime.MinValue)
                  .DistinctBy(x => (x.Server, x.Kind, x.Key))
                  .Take(12).Select(x => x.Item).ToList();
    }

    // ------------------------------------------------------------ display

    void Render()
    {
        var cat = state.Catalog;
        var running = InProgress();
        var failed = Failed();
        var recent = Recent();
        var job = state.DriveCopy.Current;
        var key = $"{busy}|{job?.State}{job?.Percent}{job?.Step}{job?.EtaSeconds / 60}|{cat.Servers.Sum(s => s.Trash.Items.Count)}|"
                  + string.Join(";", cat.Servers.Select(s => $"{s.Profile.DisplayName}{s.Online}"))
                  + string.Join(";", running.Select(r => $"{r.Task?.Id}{r.Task?.StateId}{r.Task?.Percent:0}{r.Task?.DataCopied}{r.Copy?.Id}{r.CopyStatus?.Percent}{r.CopyStatus?.Step}{r.Pending}{r.Entry?.Name}"))
                  + string.Join(";", failed.Select(f => f.Copy.Id)) + string.Join(";", recent.Select(r => r.Title + r.Time));
        if (key == shown) return;
        shown = key;

        var trashCount = cat.Servers.Sum(s => s.Trash.Items.Count);
        trashButton.Content = trashCount > 0 ? $"Trash ({trashCount})" : "Trash";
        sub.Text = cat.LoadedAt == DateTime.MinValue ? "Reading the FOG servers…"
            : "All servers · " + string.Join(" · ", cat.Servers.Select(s => s.Profile.DisplayName + (s.Online ? "" : $" ({s.Why})")));

        content.Children.Clear();
        content.Children.Add(Section("In progress"));
        var rows = running.Select(RunningRow).ToList();
        if (job is { IsRunning: true }) rows.Insert(0, DriveRow(job));
        content.Children.Add(Card(rows.Count == 0 ? [Empty("Nothing in progress on the servers.")] : rows));
        if (failed.Count > 0)
        {
            content.Children.Add(Section("Needs attention"));
            content.Children.Add(Card(failed.Select(f => FailedRow(f.Server, f.Entry, f.Copy, f.Status)).ToList()));
        }
        content.Children.Add(Section("Recent"));
        content.Children.Add(Card(recent.Count == 0 ? [Empty("Nothing yet.")] : recent.Select(RecentRow).ToList()));
    }

    static TextBlock Section(string text) => new()
    {
        Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6),
    };

    static TextBlock Empty(string text) => new() { Text = text, FontSize = 13, Opacity = 0.7, Margin = new Thickness(16, 12, 16, 12) };

    Border Card(IReadOnlyList<FrameworkElement> rows)
    {
        var panel = new StackPanel();
        for (var i = 0; i < rows.Count; i++)
            panel.Children.Add(i == 0 ? rows[i] : new Border
            {
                Child = rows[i], BorderBrush = Ui.Res(this, "CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(0, 1, 0, 0),
            });
        return new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(0), Child = panel };
    }

    FrameworkElement Row(string glyph, Brush glyphColor, string title, string right, string detail, FrameworkElement? below, IEnumerable<Button> actions)
    {
        var g = new Grid { Margin = new Thickness(16, 10, 16, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Ui.Add(g, 0, new TextBlock
        {
            FontFamily = new FontFamily("Segoe Fluent Icons"), Text = glyph, FontSize = 18, Foreground = glyphColor,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var top = new DockPanel();
        if (right.Length > 0) top.Children.Add(Ui.Docked(Ui.Text(right, 12, 0.75, wrap: false), Dock.Right));
        top.Children.Add(Ui.Text(title, 14, bold: true));
        mid.Children.Add(top);
        if (detail.Length > 0) mid.Children.Add(Ui.Text(detail, 13, 0.75));
        if (below != null) mid.Children.Add(below);
        Ui.Add(g, 1, mid);
        var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in actions) { b.IsEnabled = b.IsEnabled && !busy; acts.Children.Add(b); }
        Ui.Add(g, 2, acts);
        return g;
    }

    FrameworkElement RunningRow(Running r)
    {
        var where = r.Server.Profile.DisplayName;
        var blue = Ui.Res(this, "WindowsBrush");
        if (r.Pending is Presence p)
            return Row(p == Presence.MovingToTrash ? Ui.GlyphTrash : Ui.GlyphSync, Brushes.Gray,
                p == Presence.MovingToTrash ? $"Moving to trash · {r.Entry!.Name}" : $"Putting back · {r.Entry!.Name}",
                "", $"On {where} · within 15 seconds", null, []);
        if (r.Copy is { } copy)
        {
            var source = copy.Description.Split('\n')[0] is var line && line.IndexOf(" from=", StringComparison.Ordinal) is var k and > 0
                ? line[(k + 6)..] : "another server";
            var st = r.CopyStatus;
            var started = st is { State: "running" };
            var left = st?.EtaSeconds is int s && s > 0 ? s < 60 ? "less than a minute left" : $"about {Math.Ceiling(s / 60.0):0} min left" : "";
            var bar = new ProgressBar { Height = 5, Maximum = 100, Value = started ? st!.Percent : 0, IsIndeterminate = false, Margin = new Thickness(0, 6, 0, 0), Foreground = blue };
            var cancel = Ui.Button("Cancel", () => Run(() => ConfirmCancelCopyAsync(r)));
            return Row(Ui.GlyphCopy, blue, $"Copy · {copy.Name}", started ? $"{st!.Percent} %{(left.Length > 0 ? " · " + left : "")}" : "queued",
                $"{source} → {where} · " + (started ? st!.Step : "waiting for the server (one copy at a time)"), bar, [cancel]);
        }
        var t = r.Task!;
        var host = r.Server.Hosts.FirstOrDefault(h => h.Id == t.HostId)?.Name ?? $"PC {t.HostId}";
        var image = r.Server.Images.FirstOrDefault(i => i.Id == t.ImageId)?.Name ?? "";
        var (glyph, title, route) = t.TypeId switch
        {
            FogClient.TaskCapture => (Ui.GlyphUp, $"Back up · {host}", $"To {where}"),
            FogClient.TaskDeploy => (Ui.GlyphDown, $"Restore · {host}", $"From {where}"),
            _ => (Ui.GlyphSync, $"Secure Boot step · {host}", $"On {where}"),
        };
        var begun = t.StateId == FogTask.InProgress && (t.Percent > 0 || t.DataCopied.Length > 0);
        var remaining = TimeSpan.TryParse(t.TimeRemaining, out var rem) && rem > TimeSpan.Zero
            ? rem.TotalMinutes < 1 ? "less than a minute left" : $"about {Math.Ceiling(rem.TotalMinutes):0} min left" : "";
        var step = t.StateId switch
        {
            FogTask.Queued => "waiting for the PC to start on the network",
            FogTask.CheckedIn => "the PC started, FOS is preparing the disk",
            _ when begun => $"{t.DataCopied} of {t.DataTotal} · the bar restarts for each partition",
            _ => "starting",
        };
        var bar2 = new ProgressBar
        {
            Height = 5, Maximum = 100, Value = begun ? t.Percent : 0, Margin = new Thickness(0, 6, 0, 0),
            IsIndeterminate = t.StateId != FogTask.Queued && !begun,
            Foreground = (Brush)FindResource(t.StateId == FogTask.Queued ? "WarnBrush" : "WindowsBrush"),
        };
        var cancelTask = Ui.Button("Cancel", () => Run(() => ConfirmCancelTaskAsync(r.Server, t, host)));
        return Row(glyph, blue, title, begun ? $"{t.Percent:0} %{(remaining.Length > 0 ? " · " + remaining : "")}" : "",
            $"{route}{(image.Length > 0 ? " · " + image : "")} · {step}", bar2, [cancelTask]);
    }

    // " · about 12 min left", empty without an estimate
    public static string Left(int? eta) =>
        eta is int s && s > 0 ? s < 60 ? " · less than a minute left" : $" · about {Math.Ceiling(s / 60.0):0} min left" : "";

    // Copy of a backup to a drive of this PC (Copy to drive, 0.12.0)
    FrameworkElement DriveRow(DriveCopyJob j)
    {
        var blue = Ui.Res(this, "WindowsBrush");
        var bar = new ProgressBar { Height = 5, Maximum = 100, Value = j.Percent, Margin = new Thickness(0, 6, 0, 0), Foreground = blue };
        var cancel = Ui.Button("Cancel", () => ConfirmCancelDrive(j));
        return Row(GlyphDrive, blue, $"Copy to drive · {j.Name}", $"{j.Percent} %{Left(j.EtaSeconds)}",
            $"{j.Server.DisplayName} → {j.Drive.DisplayName} · {j.Step}", bar, [cancel]);
    }

    const string GlyphDrive = "\uEDA2";

    void ConfirmCancelDrive(DriveCopyJob j)
    {
        if (MessageBox.Show(Owner!, $"Stop the copy of {j.Name} to {j.Drive.DisplayName}?\n\nThe files already checked stay in "
                                    + $"{DriveCopy.FolderName}\\{j.Name}.partial and are reused if you copy it again. The backup on the server is not touched.",
                "Stop the copy", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        state.DriveCopy.Cancel();
    }

    FrameworkElement FailedRow(ServerData s, BackupEntry e, FogImage copy, CopyStatus? st)
    {
        var warn = Ui.Res(this, "WarnBrush");
        var retry = Ui.Accent("Retry", () => Run(() => state.Catalog.RetryCopyAsync(e, s.Profile)));
        var discard = Ui.Button("Discard", () => Run(() => ConfirmDiscardAsync(s, e)));
        return Row(Ui.GlyphWarn, warn, $"Copy failed · {copy.Name}", Ui.When(st?.Updated),
            $"To {s.Profile.DisplayName} · " + (st?.Message is { Length: > 0 } m ? m : "the original is fine"), null, [retry, discard]);
    }

    FrameworkElement RecentRow(Done d)
    {
        var (glyph, color) = d.Kind switch
        {
            "ok" => (Ui.GlyphCheck, Ui.Res(this, "OkBrush")),
            "failed" => (Ui.GlyphWarn, Ui.Res(this, "WarnBrush")),
            "trash" => (Ui.GlyphTrash, (Brush)Brushes.Gray),
            _ => (Ui.GlyphCancel, (Brush)Brushes.Gray),
        };
        return Row(glyph, color, d.Title, Ui.When(d.Time), d.Sub, null, []);
    }

    // ------------------------------------------------------------ actions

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

    Window? Owner => Window.GetWindow(this);

    async Task ConfirmCancelTaskAsync(ServerData s, FogTask t, string host)
    {
        var text = t.TypeId switch
        {
            FogClient.TaskDeploy when t.StateId == FogTask.InProgress =>
                $"Cancel the restore of {host}?\n\nThe disk of {host} is being written: Windows will not start on it until a restore finishes.",
            FogClient.TaskDeploy => $"Cancel the restore of {host}?\n\nNothing was written yet: {host} starts Windows as before.",
            FogClient.TaskCapture => $"Cancel the backup of {host}?\n\nThe unfinished backup is thrown away. Earlier backups are not touched.",
            _ => $"Cancel the Secure Boot step of {host}?",
        };
        if (MessageBox.Show(Owner!, text, "Cancel", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await state.Catalog.CancelTaskAsync(s.Profile, t);
    }

    async Task ConfirmCancelCopyAsync(Running r)
    {
        if (r.Entry == null) return;
        var where = r.Server.Profile.DisplayName;
        if (MessageBox.Show(Owner!, $"Cancel the copy of {r.Copy!.Name} to {where}?\n\nWhat was already copied to {where} is removed. "
                                    + "The original is not touched.",
                "Cancel the copy", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await state.Catalog.CancelCopyAsync(r.Entry, r.Server.Profile);
    }

    async Task ConfirmDiscardAsync(ServerData s, BackupEntry e)
    {
        var where = s.Profile.DisplayName;
        if (MessageBox.Show(Owner!, $"Discard the failed copy of {e.Name} on {where}?\n\nThe leftovers on {where} are removed. "
                                    + "The original is not touched.",
                "Discard the failed copy", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await state.Catalog.CancelCopyAsync(e, s.Profile);
    }
}
