using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Services;

namespace FogBackup.Views;

// Preparation in FOG, then wait for an explicit click: no countdown (since
// 0.6.3), for the backup as for the restore. The one-time network boot is only
// scheduled by the "Restart now" click (backup) or "Restart and restore"
// (restore, under a red banner: changes made in Windows since the backup are
// lost). Cancel, leaving the screen or closing FogBackup cancels the task (and
// removes the still-empty image of a backup): a wrong click starts nothing.
public partial class RestartingView : UserControl
{
    public enum Kind { Backup, Restore }

    readonly AppState state;
    readonly Action<string> navigate;
    readonly Kind kind;
    readonly Operations ops;
    readonly Dictionary<string, (Border Dot, TextBlock Text)> rows = [];
    Operations.Prepared? prepared;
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
        Title.Text = kind == Kind.Backup ? "Preparing the backup" : "Preparing the restore";
        Sub.Text = "Nothing happens to this PC until you confirm.";
        AddRow("registered", "PC registered on the FOG server");
        AddRow("image", kind == Kind.Backup ? "Backup created" : "Backup selected");
        AddRow("task", kind == Kind.Backup ? "Backup task queued" : "Restore task queued");
        AddRow("restart", "Restart: waiting for your confirmation");
        Loaded += async (_, _) => await RunAsync(prepare);
        Unloaded += (_, _) =>
        {
            Application.Current.Exit -= OnAppExit;
            // Task prepared but not confirmed: remove it
            if (!settled)
            {
                settled = true;
                _ = SafeCancelAsync();
            }
        };
        Application.Current.Exit += OnAppExit;
    }

    // FogBackup closed while waiting for confirmation: the task is removed
    // before the process ends (10 s at most: a backup also removes its image)
    void OnAppExit(object? sender, ExitEventArgs e)
    {
        if (settled) return;
        settled = true;
        try { Task.Run(SafeCancelAsync).Wait(TimeSpan.FromSeconds(10)); } catch (Exception) { }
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
            // Screen left during the preparation: nothing must stay pending
            if (!IsLoaded || settled)
            {
                settled = true;
                await SafeCancelAsync();
                return;
            }
            Ring.Visibility = Visibility.Collapsed;
            NowButton.IsEnabled = true;
            if (kind == Kind.Restore)
            {
                Title.Text = "Ready to restore";
                ConfirmText.Text = restoreWarning
                    ?? "Windows goes back to the backup: everything changed in Windows since then is lost.";
                ConfirmBox.Visibility = Visibility.Visible;
                Note.Text = (state.NeedsNetBootKey ? AppState.NetBootHowTo + " " : "")
                            + "Leaving this screen or closing FogBackup cancels the restore. Save your work before restarting.";
                NowButton.Content = "Restart and restore";
                NowButton.Background = Ui.Hex("#C42B1C");   // fixed dark red: white text readable in light and dark modes
                NowButton.Foreground = Brushes.White;
                return;
            }
            rows["image"].Text.Text = $"Backup “{prepared.ImageName}” created";
            Title.Text = "Ready to back up";
            Note.Text = (state.NeedsNetBootKey
                            ? AppState.NetBootHowTo + " It backs up, then comes back to Windows by itself (remove the key once the copy has started). "
                            : "The PC restarts on the network, backs up, then comes back to Windows by itself in about 5 minutes. ")
                        + "Leaving this screen or closing FogBackup cancels the backup. Save your work before restarting.";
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

    async Task SafeCancelAsync()
    {
        if ((prepared?.HostId ?? ops.HostId) is not int hostId) return;
        try { await ops.CancelAsync(hostId); } catch (Exception) { }
    }

    async void Cancel_Click(object sender, RoutedEventArgs e)
    {
        settled = true;
        CancelButton.IsEnabled = false;
        NowButton.IsEnabled = false;
        await SafeCancelAsync();
        await state.RefreshAsync();
        navigate(kind == Kind.Backup ? "backup" : "restore");
    }

    // The only place where the backup or restore of this PC takes effect:
    // fast startup off, one-time network boot, restart
    void Now_Click(object sender, RoutedEventArgs e)
    {
        settled = true;
        NowButton.IsEnabled = CancelButton.IsEnabled = false;
        try
        {
            Operations.RestartToNetwork(forBackup: kind == Kind.Backup, bootMac: state.BootMac);
        }
        catch (Exception ex) when (ex is FogApiException or InvalidOperationException)
        {
            settled = false;
            ErrorText.Text = "Could not restart on the network: " + ex.Message;
            ErrorBox.Visibility = Visibility.Visible;
            NowButton.IsEnabled = CancelButton.IsEnabled = true;
        }
    }
}
