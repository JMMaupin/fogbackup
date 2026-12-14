using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Services;

namespace FogBackup.Views;

// "Copy to drive…" (0.12.0): choice of the drive to copy a backup of a server
// to, to restore it while travelling without a server (FogBackup Rescue).
// Drives that do not fit stay listed, greyed out, with the reason.
public sealed class CopyToDriveWindow : Window
{
    readonly AppState state;
    readonly BackupEntry entry;
    readonly ServerProfile server;
    readonly BackupEntry? small;
    readonly StackPanel drives = new();
    readonly CheckBox withSmall = new() { Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBlock status = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    readonly Button copy;
    IReadOnlyList<DriveTarget> targets = [];
    IReadOnlyList<ExportList> lists = [];
    // Copies already there, per drive: image id → folder
    IReadOnlyDictionary<char, IReadOnlyDictionary<int, string>> copiesOn = new Dictionary<char, IReadOnlyDictionary<int, string>>();
    DriveTarget? chosen;

    public static void Open(Window owner, AppState state, BackupEntry e, ServerProfile p)
    {
        var w = new CopyToDriveWindow(owner, state, e, p);
        w.ShowDialog();
    }

    internal CopyToDriveWindow(Window owner, AppState state, BackupEntry e, ServerProfile p)
    {
        this.state = state;
        entry = e;
        server = p;
        Owner = owner;
        ShowInTaskbar = false;
        Title = "Copy to a drive · FogBackup";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        // 768 px screen (laptop, older desktop PC): the window fits in the work area
        MaxHeight = Math.Min(760, SystemParameters.WorkArea.Height - 16);
        ResizeMode = ResizeMode.NoResize;
        if (BackupDetailsWindow.OffScreen)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top) = (owner.Left + owner.ActualWidth + 8, owner.Top);
            ShowActivated = false;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // Copy for a smaller disk (fogx-shrink) kept on the same server
        small = state.Catalog.Find(e.Name + "-small") is { } s && s.On(p)?.State == Presence.Stored ? s : null;

        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 18) };
        root.Children.Add(new TextBlock { Text = "Copy to a drive", FontSize = 22, FontWeight = FontWeights.SemiBold });
        root.Children.Add(Ui.Text($"{(e.Pc.Length > 0 ? e.Pc + " · " : "")}backup of {e.Created:d MMM yyyy, HH:mm} · {Ui.Gb(e.Size)} · from {p.DisplayName}", 13, 0.8));
        root.Children.Add(new TextBlock
        {
            Text = e.Name, FontFamily = new FontFamily("Consolas"), FontSize = 12, Opacity = 0.75, Margin = new Thickness(0, 2, 0, 0),
        });
        if (!state.Catalog.IsNewestOn(e, p) && e.Owner != null)
            root.Children.Add(Warn("A newer backup of this PC exists on this server: copy that one to restore the latest state."));
        root.Children.Add(Ui.Text("To restore this PC without a server (travel, NAS down): start it from the Medicat stick, "
                                  + "choose FogBackup Rescue, and keep this drive plugged in.", 13, 0.85));
        ((FrameworkElement)root.Children[^1]).Margin = new Thickness(0, 12, 0, 0);
        root.Children.Add(new TextBlock { Text = "Drive", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4) });
        drives.Children.Add(Ui.Text($"Reading the drives of this PC and the files on {p.DisplayName}…", 13, 0.75));
        root.Children.Add(new ScrollViewer
        {
            Content = drives, MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height - 470, 150, 330),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        if (small != null)
        {
            withSmall.Content = $"Also copy its copy for a smaller disk ({Ui.Gb(small.Size)})";
            withSmall.IsChecked = true;
            withSmall.Checked += (_, _) => RenderDrives();
            withSmall.Unchecked += (_, _) => RenderDrives();
            root.Children.Add(withSmall);
        }
        root.Children.Add(Ui.Text($"Written to {DriveCopy.FolderName}\\ on the drive. Each file is read back from the drive and checked. "
                                  + "Nothing is overwritten; an interrupted copy goes on where it stopped.", 12, 0.75));
        ((FrameworkElement)root.Children[^1]).Margin = new Thickness(0, 12, 0, 0);
        root.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        copy = Ui.Accent("Copy", StartCopy);
        copy.IsEnabled = false;
        var cancel = Ui.Button("Cancel", Close, small: false);
        cancel.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(copy);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Content = root;
        Loaded += async (_, _) => await LoadAsync();
    }

    static TextBlock Warn(string text)
    {
        var t = Ui.Colored(text, (Brush)Application.Current.FindResource("WarnBrush"), 12);
        t.Margin = new Thickness(0, 8, 0, 0);
        return t;
    }

    IEnumerable<int> ImageIds()
    {
        yield return entry.On(server)!.Image!.Id;
        if (small != null && withSmall.IsChecked == true) yield return small.On(server)!.Image!.Id;
    }

    async Task LoadAsync()
    {
        try
        {
            var read = Task.Run(DriveCopy.ListDrives);
            using var fog = AppState.ClientFor(server);
            var ids = new List<int> { entry.On(server)!.Image!.Id };
            if (small != null) ids.Add(small.On(server)!.Image!.Id);
            lists = await DriveCopy.PlanAsync(fog, ids);
            var markers = await DriveCopy.MarkersAsync(fog, lists);
            targets = await read;
            // Copies already put on the usable drives, under any folder name
            // (same search as FogBackup Rescue)
            var plan = lists;
            copiesOn = await Task.Run(() => (IReadOnlyDictionary<char, IReadOnlyDictionary<int, string>>)targets
                .Where(t => t.Refusal == null)
                .ToDictionary(t => t.Letter, t => DriveCopy.FindCopies(t, plan, markers)));
            RenderDrives();
        }
        catch (Exception ex) when (ex is FogApiException or DriveCopyException or System.Net.Http.HttpRequestException
                                     or System.Management.ManagementException or System.IO.IOException)
        {
            drives.Children.Clear();
            drives.Children.Add(Warn(ex.Message));
        }
    }

    // Lists of files kept (without the "-small" copy if unchecked)
    IReadOnlyList<ExportList> Chosen()
    {
        var ids = ImageIds().ToHashSet();
        return lists.Where(l => ids.Contains(l.ImageId)).ToList();
    }

    void RenderDrives()
    {
        drives.Children.Clear();
        if (targets.Count == 0)
        {
            drives.Children.Add(Ui.Text("No drive found. Plug in a USB SSD (exFAT or NTFS), then open this window again.", 13, 0.75));
            copy.IsEnabled = false;
            return;
        }
        var want = Chosen();
        DriveTarget? first = null;
        foreach (var t in targets)
        {
            var need = DriveCopy.BytesStillNeeded(t, want);
            var found = copiesOn.TryGetValue(t.Letter, out var c)
                ? want.Select(l => c.GetValueOrDefault(l.ImageId)).FirstOrDefault(d => d != null) : null;
            var why = t.Refusal
                      ?? (found != null ? $"Already on this drive ({found})" : null)
                      ?? (want.Any(l => DriveCopy.AlreadyThere(t, l.Name)) ? $"Already on this drive ({DriveCopy.FolderName}\\{entry.Name})" : null)
                      ?? (t.Free < need + (64L << 20) ? $"Not enough room: {Ui.Gb(need)} needed, {Ui.Gb(t.Free)} free" : null);
            var radio = new RadioButton { GroupName = "drive", IsEnabled = why == null, Margin = new Thickness(0, 6, 0, 0), Tag = t };
            var text = new StackPanel();
            text.Children.Add(Ui.Text($"{t.DisplayName} · {Ui.Gb(t.Free)} free of {Ui.Gb(t.Size)}", 14, bold: true, wrap: false));
            var kind = string.Join(" · ", new[] { t.Disk, t.Bus, t.FileSystem }.Where(x => x.Length > 0));
            if (kind.Length > 0) text.Children.Add(Ui.Text(kind, 12, 0.75));
            if (why != null) text.Children.Add(Ui.Colored(why, (Brush)FindResource("WarnBrush"), 12));
            radio.Content = text;
            radio.Checked += (_, _) => { chosen = t; copy.IsEnabled = true; };
            drives.Children.Add(radio);
            if (why == null && (first == null || t.Bus == "USB" && first.Bus != "USB")) first = t;
        }
        // Drive offered: the first one that fits, USB preferred
        chosen = null;
        copy.IsEnabled = false;
        var keep = drives.Children.OfType<RadioButton>().FirstOrDefault(r => ReferenceEquals(r.Tag, first));
        if (keep != null) keep.IsChecked = true;
        if (first == null)
            status.Text = "No drive fits. Plug in a USB SSD formatted as exFAT or NTFS, then open this window again.";
    }

    void StartCopy()
    {
        if (chosen == null) return;
        try
        {
            state.DriveCopy.Start(entry, server, chosen, Chosen());
            Close();
        }
        catch (DriveCopyException ex)
        {
            status.Text = ex.Message;
            status.Foreground = (Brush)FindResource("FailBrush");
        }
    }
}
