using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Services;

namespace FogBackup.Views;

// Details of a backup, server by server (0.11.0): a separate floating window,
// owned by the main window (Owner) so as not to hide the list. One at a time:
// a click on another backup updates it. It closes when the screen changes
// (MainWindow.Navigate). Placed against the right edge of FogBackup, then
// where it was left.
public sealed class BackupDetailsWindow : Window
{
    static BackupDetailsWindow? current;
    static Point? lastPosition;

    // Backup shown: the lists highlight it
    public static string? SelectedName => current?.name;
    public static event Action? SelectionChanged;

    // Restore from a given server (MainWindow: selects that server, opens the screen)
    public static Func<ServerProfile, BackupEntry, Task>? RestoreFrom { get; set; }

    readonly AppState state;
    readonly IDisposable watch;
    readonly StackPanel body = new();
    readonly TextBlock status = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    string name;
    bool busy;

    // Screenshots (--screenshots): beside the main window, itself off screen,
    // never activated (the user goes on working on their own screens)
    public static bool OffScreen { get; set; }

    public static void Open(Window owner, AppState state, string name)
    {
        if (current == null)
        {
            current = new BackupDetailsWindow(owner, state, name);
            current.Show();
        }
        else
        {
            current.name = name;
            current.status.Text = "";
            current.Render();
            if (!OffScreen) current.Activate();
        }
        SelectionChanged?.Invoke();
    }

    public static void CloseIfOpen() => current?.Close();

    BackupDetailsWindow(Window owner, AppState state, string name)
    {
        this.state = state;
        this.name = name;
        Owner = owner;
        ShowInTaskbar = false;
        ShowActivated = !OffScreen;
        Title = "Backup details · FogBackup";
        Width = 420;
        Height = Math.Min(660, owner.ActualHeight);
        MinWidth = 360;
        MinHeight = 400;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Place(owner);

        var root = new DockPanel { Margin = new Thickness(22, 18, 22, 16) };
        var foot = new StackPanel();
        foot.Children.Add(Ui.Text("Moving to the trash acts on one server only. The backup stays 30 days in that server's trash "
                                  + "and can be put back until then.", 12, 0.75));
        foot.Children.Add(status);
        root.Children.Add(Ui.Docked(foot, Dock.Bottom));
        root.Children.Add(new ScrollViewer { Content = body, Style = (Style)Application.Current.FindResource("PageScroll") });
        Content = root;

        watch = state.Catalog.Watch();
        state.Catalog.Changed += Render;
        state.Catalog.Notice += OnNotice;
        state.DriveCopy.Changed += Render;
        LocationChanged += (_, _) => lastPosition = new Point(Left, Top);
        Closed += (_, _) =>
        {
            state.Catalog.Changed -= Render;
            state.Catalog.Notice -= OnNotice;
            state.DriveCopy.Changed -= Render;
            watch.Dispose();
            current = null;
            SelectionChanged?.Invoke();
        };
        Render();
    }

    // Against the right edge of the main window if there is room on the screen,
    // otherwise over its right edge; afterwards, the last position chosen
    void Place(Window owner)
    {
        if (OffScreen)
        {
            (Left, Top) = (owner.Left + owner.ActualWidth + 8, owner.Top);
            return;
        }
        if (lastPosition is Point p)
        {
            (Left, Top) = (p.X, p.Y);
            return;
        }
        var area = SystemParameters.WorkArea;
        var right = owner.Left + owner.ActualWidth + 8;
        Left = right + Width <= area.Right ? right : Math.Max(area.Left, area.Right - Width - 8);
        Top = Math.Max(area.Top, owner.Top + 40);
    }

    void OnNotice(string text, bool ok)
    {
        status.Text = text;
        status.Foreground = Ui.Res(this, ok ? "OkBrush" : "FailBrush");
    }

    // ------------------------------------------------------------ display

    void Render()
    {
        body.Children.Clear();
        var e = state.Catalog.Find(name);
        if (e == null)
        {
            body.Children.Add(Ui.Text(state.Catalog.LoadedAt == DateTime.MinValue ? "Loading…" : "This backup is no longer on any server.", 14, 0.75));
            return;
        }
        var head = new WrapPanel();
        head.Children.Add(Ui.Text(e.Pc.Length > 0 ? e.Pc : "Not linked to a PC", 13, 0.75, wrap: false));
        if (e.IsThisPc) head.Children.Add(Ui.Chip("This PC", "#E5F1FB", "#004A91"));
        body.Children.Add(head);
        body.Children.Add(new TextBlock
        {
            Text = e.Created is DateTime c ? $"Backup of {c:d MMM yyyy, HH:mm}" : e.Name,
            FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 6), TextWrapping = TextWrapping.Wrap,
        });
        var meta = string.Join(" · ", new[] { e.Note, Ui.Gb(e.Size), e.Kind }.Where(x => x.Length > 0));
        body.Children.Add(Ui.Text(meta, 13, 0.8));
        body.Children.Add(new TextBlock
        {
            Text = e.Name, FontFamily = new FontFamily("Consolas"), FontSize = 12, Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 14),
        });
        if (DriveCopyBox(e) is { } drive) body.Children.Add(drive);
        body.Children.Add(Ui.Text("On each server", 13, bold: true));
        foreach (var cell in e.Cells)
            body.Children.Add(ServerCard(e, cell));
    }

    FrameworkElement ServerCard(BackupEntry e, ServerCell c)
    {
        var p = c.Server;
        var data = state.Catalog.DataOf(p);
        var card = new StackPanel();
        var top = new DockPanel();
        top.Children.Add(Ui.Docked(Ui.Colored(c.Label, StateBrush(c.State), 13, bold: true), Dock.Right));
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        title.Inlines.Add(new System.Windows.Documents.Run(p.DisplayName) { FontWeight = FontWeights.SemiBold, FontSize = 14 });
        title.Inlines.Add(new System.Windows.Documents.Run("  " + ServerProfile.HostOf(p.Url)) { FontSize = 12, Foreground = Brushes.Gray });
        if (p == state.Server) title.Inlines.Add(new System.Windows.Documents.Run("  · new backups go here") { FontSize = 12, Foreground = Brushes.Gray });
        top.Children.Add(title);
        card.Children.Add(top);

        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        switch (c.State)
        {
            case Presence.Stored:
                actions.Children.Add(Ui.Button(e.IsThisPc ? "Restore this PC…" : "Restore…", () => Run(() => RestoreFrom?.Invoke(p, e) ?? Task.CompletedTask)));
                var blocker = state.Catalog.TrashBlocker(e, p);
                var trash = Ui.Button("Move to trash…", () => Run(() => ConfirmTrashAsync(e, p)));
                trash.IsEnabled = blocker == null && !busy;
                actions.Children.Add(trash);
                // Copy to a drive of the PC, to restore without a server (0.12.0)
                var toDrive = Ui.Button("Copy to drive…", () => CopyToDriveWindow.Open(this, state, e, p),
                    tip: "Copy this backup to a USB SSD or another disk of this PC, to restore it without a server (FogBackup Rescue)");
                toDrive.IsEnabled = !busy && data?.HasExportService == true && !state.DriveCopy.Busy;
                actions.Children.Add(toDrive);
                card.Children.Add(actions);
                if (blocker != null) card.Children.Add(Why(blocker));
                if (data is { Online: true, HasExportService: false })
                    card.Children.Add(Note($"Copy to drive: update fogx on {p.DisplayName} first (fogx-export)."));
                break;
            case Presence.Missing:
                var source = e.Cells.FirstOrDefault(x => x.Server == state.Server && x.State == Presence.Stored)
                             ?? e.Cells.FirstOrDefault(x => x.State == Presence.Stored);
                if (source == null) { card.Children.Add(Note("No server has this backup to copy it from.")); break; }
                var copy = Ui.Accent("Copy here", () => Run(() => state.Catalog.CopyAsync(e, p)));
                copy.IsEnabled = !busy && data?.HasCopyService == true;
                actions.Children.Add(copy);
                actions.Children.Add(Ui.Text($"from {source.Server.DisplayName}, each file checked", 12, 0.75));
                card.Children.Add(actions);
                if (data?.HasCopyService != true) card.Children.Add(Why($"{p.DisplayName} cannot receive copies: fogx-copy is not installed there"));
                break;
            case Presence.Copying:
                card.Children.Add(CopyProgress(c.Copy));
                actions.Children.Add(Ui.Button("Cancel copy", () => Run(() => ConfirmCancelCopyAsync(e, p))));
                card.Children.Add(actions);
                break;
            case Presence.CopyFailed:
                card.Children.Add(Why(c.Copy?.Message is { Length: > 0 } m ? m : "The copy could not be finished. The original is fine."));
                actions.Children.Add(Ui.Accent("Retry", () => Run(() => state.Catalog.RetryCopyAsync(e, p))));
                actions.Children.Add(Ui.Button("Discard", () => Run(() => ConfirmDiscardAsync(e, p))));
                card.Children.Add(actions);
                break;
            case Presence.InTrash when c.Trash is { } t:
                actions.Children.Add(Ui.Button("Put back", () => Run(() => state.Catalog.PutBackAsync(p, t))));
                actions.Children.Add(Ui.Text(DaysLeft(t), 12, 0.75));
                card.Children.Add(actions);
                break;
            case Presence.MovingToTrash:
                card.Children.Add(Note($"{p.DisplayName} moves the files to its trash within 15 seconds."));
                break;
            case Presence.PuttingBack:
                card.Children.Add(Note($"{p.DisplayName} puts the files back within 15 seconds."));
                break;
            case Presence.Capturing:
                card.Children.Add(Note("The backup is being written: it can be copied, restored or moved to the trash once finished."));
                break;
            case Presence.Offline:
                card.Children.Add(Note(data?.Error == ServerData.NoKey ? "Can't be read: this PC has no access key for this server (Settings)."
                    : "Can't be read while the server is unreachable" + (data?.Error is { Length: > 0 } err ? $": {err}" : ".")));
                break;
        }
        return new Border
        {
            Child = card, BorderBrush = Ui.Res(this, "CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 8, 0, 0),
        };
    }

    // Copy of this backup to a drive of the PC: running, or its last outcome
    FrameworkElement? DriveCopyBox(BackupEntry e)
    {
        var job = state.DriveCopy.Current is { } c && c.Names.Contains(e.Name, StringComparer.OrdinalIgnoreCase) ? c : null;
        if (job == null) return null;
        var box = new StackPanel();
        var title = job.State switch
        {
            DriveCopyState.Running => $"Copying to {job.Drive.DisplayName}",
            DriveCopyState.Done => $"Copied to {job.Drive.DisplayName}",
            DriveCopyState.Cancelled => $"Copy to {job.Drive.DisplayName} cancelled",
            _ => $"Copy to {job.Drive.DisplayName} failed",
        };
        var color = job.State switch
        {
            DriveCopyState.Running => Ui.Res(this, "WindowsBrush"),
            DriveCopyState.Done => Ui.Res(this, "OkBrush"),
            _ => Ui.Res(this, "WarnBrush"),
        };
        box.Children.Add(Ui.Colored(title, color, 14, bold: true));
        if (job.IsRunning)
        {
            box.Children.Add(Ui.Text($"{job.Percent} % · {job.Step}{ActivityView.Left(job.EtaSeconds)}", 12, 0.85));
            box.Children.Add(new ProgressBar { Height = 6, Maximum = 100, Value = job.Percent, Margin = new Thickness(0, 5, 0, 0), Foreground = color });
            var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            actions.Children.Add(Ui.Button("Cancel copy", () => state.DriveCopy.Cancel()));
            box.Children.Add(actions);
        }
        else box.Children.Add(Ui.Text(job.Message, 12, 0.85));
        box.Children.Add(Ui.Text(job.Where, 12, 0.7));
        return new Border
        {
            Child = box, BorderBrush = color, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 14),
        };
    }

    public static string DaysLeft(TrashItem t)
    {
        if (t.PurgeAfter is not DateTime d) return "";
        var days = Math.Max(0, (int)Math.Ceiling((d - DateTime.Now).TotalDays));
        return days == 0 ? "deleted for good today" : $"{days} days left in the trash";
    }

    FrameworkElement CopyProgress(CopyStatus? st)
    {
        var box = new StackPanel();
        if (st is not { State: "running" })
        {
            box.Children.Add(Note("Waiting for the server to start the copy (one copy at a time)…"));
            return box;
        }
        var left = st.EtaSeconds is int s && s > 0 ? s < 60 ? " · less than a minute left" : $" · about {Math.Ceiling(s / 60.0):0} min left" : "";
        box.Children.Add(Ui.Text($"{st.Percent} % · {st.Step}{left}", 12, 0.85));
        box.Children.Add(new ProgressBar { Height = 6, Maximum = 100, Value = st.Percent, Margin = new Thickness(0, 5, 0, 0), Foreground = Ui.Res(this, "WindowsBrush") });
        if (st.Updated is DateTime u && DateTime.Now - u > TimeSpan.FromMinutes(5))
            box.Children.Add(Why($"No progress since {u:HH:mm}: the copy may be stuck (network or storage)."));
        return box;
    }

    Brush StateBrush(Presence s) => s switch
    {
        Presence.Stored => Ui.Res(this, "OkBrush"),
        Presence.Copying or Presence.PuttingBack or Presence.Capturing => Ui.Res(this, "WindowsBrush"),
        Presence.CopyFailed => Ui.Res(this, "WarnBrush"),
        _ => Brushes.Gray,
    };

    TextBlock Why(string text)
    {
        var t = Ui.Colored(text, Ui.Res(this, "WarnBrush"), 12);
        t.Margin = new Thickness(0, 6, 0, 0);
        return t;
    }

    static TextBlock Note(string text)
    {
        var t = Ui.Text(text, 12, 0.75);
        t.Margin = new Thickness(0, 6, 0, 0);
        return t;
    }

    // ------------------------------------------------------------ actions

    async void Run(Func<Task> act)
    {
        if (busy) return;
        busy = true;
        Render();
        try { await act(); }
        catch (FogApiException ex) { OnNotice(ex.Message, false); }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ArgumentException or InvalidOperationException
                                     or System.Net.Http.HttpRequestException)
        {
            OnNotice(ex.Message, false);
        }
        finally
        {
            busy = false;
            Render();
        }
    }

    // Trash, one server at a time; the most recent backup of a PC on that server
    // asks for a second confirmation (PC sold, scrapped)
    async Task ConfirmTrashAsync(BackupEntry e, ServerProfile p) =>
        await ConfirmTrashAsync(this, state.Catalog, e, p);

    public static async Task ConfirmTrashAsync(Window owner, Catalog catalog, BackupEntry e, ServerProfile p)
    {
        var where = p.DisplayName;
        var others = catalog.StoredElsewhere(e, p);
        var keep = others.Count > 0 ? $"The copy on {string.Join(" and ", others)} is not touched."
                                    : "No other server has this backup.";
        var newest = catalog.IsNewestOn(e, p);
        var item = $"{(e.Pc.Length > 0 ? e.Pc + " · " : "")}backup of {e.Created:d MMM yyyy, HH:mm}\n{e.Name} · {Ui.Gb(e.Size)} · on {where}";
        var step1 = MessageBox.Show(owner,
            $"Move this backup to the trash of {where}?\n\n{item}\n\nOnly the copy on {where} is moved. It stays 30 days in "
            + $"that server's trash and can be put back until then.\n{keep}",
            newest ? "Move to trash · step 1 of 2" : "Move to trash", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (step1 != MessageBoxResult.Yes) return;
        if (newest)
        {
            var step2 = MessageBox.Show(owner,
                $"This is the NEWEST backup of {e.Pc} on {where}.\n\n{item}\n\nMove it to the trash only if this PC is gone "
                + "(sold, scrapped) or a newer backup exists elsewhere.\n"
                + (others.Count > 0 ? keep : "No other server has it: after 30 days in the trash it is gone for good.")
                + "\n\nMove the newest backup to the trash?",
                "Move to trash · step 2 of 2 · newest backup", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (step2 != MessageBoxResult.Yes) return;
        }
        await catalog.MoveToTrashAsync(e, p);
    }

    async Task ConfirmCancelCopyAsync(BackupEntry e, ServerProfile p)
    {
        if (MessageBox.Show(this, $"Cancel the copy of {e.Name} to {p.DisplayName}?\n\nWhat was already copied to {p.DisplayName} "
                                  + "is removed. The original is not touched.",
                "Cancel the copy", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await state.Catalog.CancelCopyAsync(e, p);
    }

    async Task ConfirmDiscardAsync(BackupEntry e, ServerProfile p)
    {
        if (MessageBox.Show(this, $"Discard the failed copy of {e.Name} on {p.DisplayName}?\n\nThe leftovers on {p.DisplayName} "
                                  + "are removed. The original is not touched.",
                "Discard the failed copy", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await state.Catalog.CancelCopyAsync(e, p);
    }
}
