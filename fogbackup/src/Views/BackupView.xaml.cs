using System.Windows;
using System.Windows.Controls;
using FogBackup.Models;
using FogBackup.Services;

namespace FogBackup.Views;

public partial class BackupView : UserControl
{
    readonly AppState state;
    readonly Action<string> navigate;
    // Check boxes of the data partitions, built once (the checked state survives Render)
    readonly List<(CheckBox Box, TextBlock Sub, PartitionInfo Part)> dataBoxes = [];

    public BackupView(AppState state, Action<string> navigate)
    {
        InitializeComponent();
        this.state = state;
        this.navigate = navigate;
        // Windows starts from another disk: system partitions left out until
        // this is repaired (0.11.7)
        if (state.Pc?.StartsFromOtherDisk == true)
        {
            IncludeSystem.IsChecked = false;
            IncludeSystem.IsEnabled = false;
        }
        BuildDataList();
        Render();
    }

    bool WithSystem => IncludeSystem.IsChecked == true;

    // Checked data partitions (only with the system partitions: fogx)
    List<PartitionInfo> ChosenData => WithSystem
        ? dataBoxes.Where(d => d.Box.IsChecked == true && d.Box.IsEnabled).Select(d => d.Part).ToList()
        : [];

    void BuildDataList()
    {
        var disk = state.Pc?.WindowsDisk;
        if (disk == null) return;
        foreach (var p in disk.Partitions.Where(p => p.Role == PartitionRole.Data))
        {
            var sub = new TextBlock { FontSize = 13, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = p.DisplayName, FontWeight = FontWeights.SemiBold });
            panel.Children.Add(sub);
            var box = new CheckBox { IsChecked = false, Margin = new Thickness(0, 10, 0, 10), Content = panel };
            box.Checked += (_, _) => Render();
            box.Unchecked += (_, _) => Render();
            DataList.Children.Add(new Separator());
            DataList.Children.Add(box);
            dataBoxes.Add((box, sub, p));
        }
    }

    void Render()
    {
        var disk = state.Pc?.WindowsDisk;
        if (disk == null) return;
        var win = disk.Partitions.First(p => p.Role == PartitionRole.Windows);
        var used = win.Size - (win.FreeBytes ?? 0);
        WinTitle.Text = $"Windows ({win.DriveLetter}:)";
        WinSub.Text = $"{DiskBar.Gb(win.Size)} partition, {DiskBar.Gb(used)} in use · always included";
        var sys = disk.Partitions.Where(p => p.IsBackedUp && p.Role != PartitionRole.Windows).ToList();
        SysSub.Text = string.Join(" · ", sys.Select(p => $"{p.Role switch { PartitionRole.Efi => "EFI", PartitionRole.Msr => "MSR", PartitionRole.Recovery => "Recovery", _ => p.Role.ToString() }} {DiskBar.Gb(p.Size)}"))
                      + ". Needed to start Windows on a new or replaced disk.";
        if (state.Pc is { StartsFromOtherDisk: true, SystemDisk: { } start })
            SysSub.Text = $"Not possible: Windows starts from Disk {start.Number} ({start.FriendlyName}), not from this disk. "
                          + "Repair startup on the home screen first.";

        // Data partitions: exceptional, only possible with fogx (system partitions
        // checked) and on a GPT disk (found by their GUID)
        foreach (var (box, sub, p) in dataBoxes)
        {
            var dataUsed = p.Size - (p.FreeBytes ?? 0);
            var size = p.FreeBytes == null ? $"{DiskBar.Gb(p.Size)} partition" : $"{DiskBar.Gb(p.Size)} partition, {DiskBar.Gb(dataUsed)} in use";
            if (p.PartitionGuid == null || disk.PartitionStyle != "GPT")
            {
                box.IsEnabled = false;
                sub.Text = $"{size} · not backed up (only possible on a GPT disk)";
            }
            else if (!WithSystem)
            {
                box.IsEnabled = false;
                sub.Text = $"{size} · needs the system partitions";
            }
            else
            {
                box.IsEnabled = true;
                sub.Text = box.IsChecked == true
                    ? $"{size} · included in this backup only"
                    : $"{size} · not backed up (usual choice). Tick only in rare cases.";
            }
        }
        var data = ChosenData;
        DataNote.Visibility = data.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (data.Count > 0)
            DataNoteText.Text = $"Exceptional backup: {string.Join(", ", data.Select(p => p.DisplayName))} is copied too, which makes it much bigger and longer. "
                                + "A restore leaves the data as it is unless you ask, on the restore screen, to put it back.";

        // Estimates from tests: the image is ~40 % of the space used by Windows;
        // data compresses less (estimate: ~70 %)
        var dataBytes = data.Sum(p => (double)(p.Size - (p.FreeBytes ?? 0)));
        var bytes = used * 0.4 + (WithSystem ? sys.Sum(p => p.Size) * 0.5 : 0) + dataBytes * 0.7;
        SizeEstimate.Text = "~" + DiskBar.Gb((long)bytes);
        SizeWhere.Text = $"on {state.Storage}";
        var minutes = Math.Max(4, (int)Math.Ceiling(2 + bytes / 4e9));
        TimeEstimate.Text = minutes >= 120 ? $"~{minutes / 60} h {minutes % 60:00}" : $"~{minutes} min";
        var host = state.Host?.Name ?? Operations.FogHostName(state.Pc!.ComputerName);
        ImageName.Text = Operations.NewImageName(host, DateTime.Now, WithSystem, data.Count > 0);
        WinOnlyNote.Visibility = WithSystem ? Visibility.Collapsed : Visibility.Visible;
        StartButton.IsEnabled = state.ReadyToBackUp;
        Step1.Text = state.NeedsNetBootKey
            ? "The PC restarts: start it from the FogBackup NetBoot key (its USB network adapter cannot start on the network by itself)."
            : "The PC restarts on the network.";
    }

    void IncludeSystem_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) Render();
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => navigate("home");

    void Start_Click(object sender, RoutedEventArgs e)
    {
        var note = Note.Text;
        var withSystem = WithSystem;
        var data = ChosenData;
        var view = new RestartingView(state, navigate, RestartingView.Kind.Backup,
            (ops, step) => ops.PrepareBackupAsync(note, withSystem, data, step));
        ((MainWindow)Window.GetWindow(this)).Show(view);
    }
}
