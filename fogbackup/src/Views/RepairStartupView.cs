using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Services;

namespace FogBackup.Views;

// "Repair startup" (0.11.7): what will be done, confirmation, progress step
// by step, then an offer to restart. See StartupRepair.
public sealed class RepairStartupView : UserControl
{
    readonly AppState state;
    readonly Action<string> navigate;
    readonly StartupRepair.Plan plan;
    readonly TextBlock title = new() { FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock sub = new() { FontSize = 14, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 14) };
    readonly StackPanel steps = new();
    readonly TextBlock detail = new() { FontSize = 13, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    readonly Border note = new();
    readonly TextBlock noteText = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
    readonly Dictionary<string, Border> dots = [];
    bool running;

    public RepairStartupView(AppState state, Action<string> navigate, StartupRepair.Plan plan)
    {
        this.state = state;
        this.navigate = navigate;
        this.plan = plan;
        var w = plan.WindowsDisk;
        var s = plan.SourceDisk;
        title.Text = "Repair startup";
        sub.Text = $"Windows is on Disk {w.Number} ({w.FriendlyName}) but starts from Disk {s.Number} ({s.FriendlyName}). "
                   + $"This gives Disk {w.Number} its own startup partition, so that Windows starts without Disk {s.Number}.";
        foreach (var (id, text) in StartupRepair.StepsFor(plan))
            AddRow(id, text);
        AddRow("restart", "Restart the PC, then check here that the warning is gone");
        note.Style = (Style)FindResource("WarnBanner");
        note.Margin = new Thickness(0, 14, 0, 0);
        note.Child = noteText;
        noteText.Foreground = Ui.Hex("#7A4B00");
        noteText.Text = $"Disk {s.Number} keeps its files: if anything goes wrong, the PC still starts as it does today. "
                        + "Only the firmware's start entry is moved to the new partition. "
                        + (plan.Way == StartupRepair.Way.ShrinkWindows ? $"{plan.WindowsLetter}: becomes {plan.SizeMb} MB smaller. " : "")
                        + "Takes about a minute; no restart until you choose it.";
        buttons.Children.Add(Ui.Button("Cancel", () => navigate("home"), small: false));
        buttons.Children.Add(Ui.Accent("Repair", Start));
        var card = new Border
        {
            Style = (Style)FindResource("Card"), Width = 600, Padding = new Thickness(30, 26, 30, 26),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Children = { title, sub, steps, detail, note, buttons } },
        };
        Content = new ScrollViewer { Style = (Style)Application.Current.FindResource("PageScroll"), Content = new Grid { Children = { card } } };
    }

    void AddRow(string id, string text)
    {
        var dot = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 12, 0),
            BorderThickness = new Thickness(2), BorderBrush = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Top,
        };
        var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
        row.Children.Add(dot);
        row.Children.Add(Ui.Text(text));
        steps.Children.Add(row);
        dots[id] = dot;
    }

    void Mark(string id, bool ok)
    {
        if (!dots.TryGetValue(id, out var dot)) return;
        dot.Background = (Brush)FindResource(ok ? "OkBrush" : "FailBrush");
        dot.BorderBrush = dot.Background;
        dot.Child = new TextBlock
        {
            FontFamily = new FontFamily("Segoe Fluent Icons"), Text = ok ? "" : "", Foreground = Brushes.White,
            FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    // Step in progress: blue ring
    void Current(string id)
    {
        if (dots.TryGetValue(id, out var dot)) dot.BorderBrush = Ui.AccentText(this);
    }

    // Started by the Repair button (and by the guide's screenshots)
    public async void Start()
    {
        if (running) return;
        running = true;
        title.Text = "Repairing startup…";
        note.Visibility = Visibility.Collapsed;
        buttons.Children.Clear();
        var ids = StartupRepair.StepsFor(plan).Select(s => s.Id).ToList();
        Current(ids[0]);
        string? failedAt = ids[0];
        try
        {
            await Task.Run(() => StartupRepair.Run(plan,
                id => Dispatcher.Invoke(() =>
                {
                    Mark(id, ok: true);
                    var next = ids.IndexOf(id) + 1;
                    failedAt = next < ids.Count ? ids[next] : null;
                    if (failedAt != null) Current(failedAt);
                }),
                text => Dispatcher.Invoke(() => detail.Text = text)));
            Current("restart");
            title.Text = "Startup repaired";
            detail.Text = (Demo.On ? "Demo mode: nothing was changed on this PC. " : "")
                          + $"Restart the PC to finish. Windows then starts from Disk {plan.WindowsDisk.Number}; "
                          + "the warning on the home screen goes away and the system partitions can be backed up again.";
            buttons.Children.Add(Ui.Button("Later", () => navigate("home"), small: false));
            buttons.Children.Add(Ui.Accent("Restart now", Operations.RestartNow));
        }
        catch (Exception e)
        {
            if (failedAt != null) Mark(failedAt, ok: false);
            title.Text = "Repair stopped";
            detail.Text = e.Message + $"\nWindows still starts from Disk {plan.SourceDisk.Number}, as before.";
            detail.Foreground = (Brush)FindResource("FailBrush");
            detail.Opacity = 1;
            buttons.Children.Add(Ui.Button("Back", () => navigate("home"), small: false));
        }
        finally
        {
            // Partitions read again: the home screen shows the disk's new state
            await state.RefreshAsync();
        }
    }
}
