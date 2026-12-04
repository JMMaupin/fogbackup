using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FogBackup.Services;

namespace FogBackup.Views;

// Preparation (FOG + network boot), then countdown and restart.
// Cancel removes the task from FOG and the scheduled network boot.
// Restore of this PC: no countdown. Once the task is ready, the screen waits
// for an explicit click ("Restart and restore"); the network boot is only
// scheduled then. Leaving the screen or closing FogBackup cancels the task:
// a wrong click never brings back an old Windows.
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
    readonly string? restoreWarning;
    // Task settled: restart confirmed, or already cancelled
    bool settled;

    public RestartingView(AppState state, Action<string> navigate, Kind kind,
        Func<Operations, Action<string>, Task<Operations.Prepared>> prepare, string? restoreWarning = null)
    {
        InitializeComponent();
        this.state = state;
        this.navigate = navigate;
        this.kind = kind;
        this.restoreWarning = restoreWarning;
        ops = new Operations(state);
        Title.Text = kind == Kind.Backup ? "Restarting to back up" : "Preparing the restore";
        Sub.Text = kind == Kind.Backup
            ? "Windows comes back by itself in about 5 minutes."
            : "Nothing happens to this PC until you confirm.";
        AddRow("registered", "PC registered on the FOG server");
        AddRow("image", kind == Kind.Backup ? "Backup created" : "Backup selected");
        AddRow("task", kind == Kind.Backup ? "Backup task queued" : "Restore task queued");
        if (kind == Kind.Backup)
        {
            AddRow("netboot", "Next start set to the network, once");
            AddRow("restart", "Restarting");
        }
        else
        {
            AddRow("restart", "Restart: waiting for your confirmation");
        }
        timer.Tick += Tick;
        Loaded += async (_, _) => await RunAsync(prepare);
        Unloaded += (_, _) =>
        {
            timer.Stop();
            Application.Current.Exit -= OnAppExit;
            // Restore prepared but not confirmed: remove it
            if (kind == Kind.Restore && !settled)
            {
                settled = true;
                _ = SafeCancelAsync();
            }
        };
        Application.Current.Exit += OnAppExit;
    }

    // FogBackup closed while waiting for confirmation: the task is removed
    // before the process ends (5 s at most)
    void OnAppExit(object? sender, ExitEventArgs e)
    {
        if (kind != Kind.Restore || settled) return;
        settled = true;
        try { Task.Run(SafeCancelAsync).Wait(TimeSpan.FromSeconds(5)); } catch (Exception) { }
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
            if (kind == Kind.Restore)
            {
                // Screen left during the preparation: nothing must stay pending
                if (!IsLoaded || settled)
                {
                    settled = true;
                    await SafeCancelAsync();
                    return;
                }
                Ring.Visibility = Visibility.Collapsed;
                Title.Text = "Ready to restore";
                Sub.Text = "Nothing happens to this PC until you confirm.";
                ConfirmText.Text = restoreWarning
                    ?? "Windows goes back to the backup: everything changed in Windows since then is lost.";
                ConfirmBox.Visibility = Visibility.Visible;
                Note.Text = "Leaving this screen or closing FogBackup cancels the restore. Save your work before restarting.";
                NowButton.Content = "Restart and restore";
                NowButton.Background = (Brush)FindResource("FailBrush");
                NowButton.Foreground = Brushes.White;
                NowButton.IsEnabled = true;
                return;
            }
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
            settled = true;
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
        settled = true;
        CancelButton.IsEnabled = false;
        NowButton.IsEnabled = false;
        await SafeCancelAsync();
        await state.RefreshAsync();
        navigate(kind == Kind.Backup ? "backup" : "restore");
    }

    void Now_Click(object sender, RoutedEventArgs e)
    {
        timer.Stop();
        if (kind == Kind.Restore)
        {
            // The only place where the restore of this PC takes effect:
            // network boot scheduled, then restart
            settled = true;
            NowButton.IsEnabled = CancelButton.IsEnabled = false;
            try
            {
                Operations.RestartToNetwork();
            }
            catch (Exception ex) when (ex is FogApiException or InvalidOperationException)
            {
                settled = false;
                ErrorText.Text = "Could not restart on the network: " + ex.Message;
                ErrorBox.Visibility = Visibility.Visible;
                NowButton.IsEnabled = CancelButton.IsEnabled = true;
            }
            return;
        }
        Operations.RestartNow();
    }
}
