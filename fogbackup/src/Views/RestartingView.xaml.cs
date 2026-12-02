using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FogBackup.Services;

namespace FogBackup.Views;

// Preparation (FOG + network boot), then countdown and restart.
// Cancel removes the task from FOG and the scheduled network boot.
public partial class RestartingView : UserControl
{
    public enum Kind { Backup, Restore }

    readonly AppState state;
    readonly Action<string> navigate;
    readonly Kind kind;
    readonly Operations ops;
    readonly Dictionary<string, (Border Dot, TextBlock Text)> rows = [];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    Operations.Prepared? prepared;
    int seconds = 15;

    public RestartingView(AppState state, Action<string> navigate, Kind kind,
        Func<Operations, Action<string>, Task<Operations.Prepared>> prepare)
    {
        InitializeComponent();
        this.state = state;
        this.navigate = navigate;
        this.kind = kind;
        ops = new Operations(state);
        Title.Text = kind == Kind.Backup ? "Restarting to back up" : "Restarting to restore";
        Sub.Text = kind == Kind.Backup
            ? "Windows comes back by itself in about 5 minutes."
            : "Windows comes back by itself, as it was on the day of the backup.";
        AddRow("registered", "PC registered on the FOG server");
        AddRow("image", kind == Kind.Backup ? "Backup created" : "Backup selected");
        AddRow("task", kind == Kind.Backup ? "Backup task queued" : "Restore task queued");
        AddRow("netboot", "Next start set to the network, once");
        AddRow("restart", "Restarting");
        timer.Tick += Tick;
        Loaded += async (_, _) => await RunAsync(prepare);
        Unloaded += (_, _) => timer.Stop();
    }

    void AddRow(string id, string text)
    {
        var dot = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 12, 0),
            BorderThickness = new Thickness(2), BorderBrush = Brushes.LightGray,
        };
        var tb = new TextBlock { Text = text, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        row.Children.Add(dot);
        row.Children.Add(tb);
        Steps.Children.Add(row);
        rows[id] = (dot, tb);
    }

    void Done(string id)
    {
        var (dot, _) = rows[id];
        dot.Background = (Brush)FindResource("OkBrush");
        dot.BorderBrush = dot.Background;
        dot.Child = new TextBlock
        {
            FontFamily = new FontFamily("Segoe Fluent Icons"), Text = "", Foreground = Brushes.White,
            FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    async Task RunAsync(Func<Operations, Action<string>, Task<Operations.Prepared>> prepare)
    {
        try
        {
            prepared = await Task.Run(() => prepare(ops, id => Dispatcher.Invoke(() => Done(id))));
            if (kind == Kind.Backup)
                rows["image"].Text.Text = $"Backup “{prepared.ImageName}” created";
            Countdown.Visibility = Visibility.Visible;
            NowButton.IsEnabled = true;
            Tick(null, EventArgs.Empty);
            timer.Start();
        }
        catch (Exception e)
        {
            Ring.Visibility = Visibility.Collapsed;
            Title.Text = "Nothing was started";
            ErrorText.Text = e.Message;
            ErrorBox.Visibility = Visibility.Visible;
            CancelButton.Content = "Back";
            // Whatever could be prepared in FOG is removed
            await SafeCancelAsync();
        }
    }

    void Tick(object? sender, EventArgs e)
    {
        rows["restart"].Text.Text = $"Restarting in {seconds} s";
        Countdown.Value = 15 - seconds;
        if (seconds-- <= 0)
        {
            timer.Stop();
            Operations.RestartNow();
        }
    }

    async Task SafeCancelAsync()
    {
        if ((prepared?.HostId ?? ops.HostId) is not int hostId) return;
        try { await ops.CancelAsync(hostId); } catch (Exception) { }
    }

    async void Cancel_Click(object sender, RoutedEventArgs e)
    {
        timer.Stop();
        CancelButton.IsEnabled = false;
        NowButton.IsEnabled = false;
        await SafeCancelAsync();
        await state.RefreshAsync();
        navigate(kind == Kind.Backup ? "backup" : "restore");
    }

    void Now_Click(object sender, RoutedEventArgs e)
    {
        timer.Stop();
        Operations.RestartNow();
    }
}
