using System.Windows;
using System.Windows.Controls;
using FogBackup.Models;
using FogBackup.Services;

namespace FogBackup.Views;

public partial class RestoreView : UserControl
{
    // Backup chosen from the Backups screen
    public static int? Preselect { get; set; }

    readonly AppState state;
    readonly Action<string> navigate;
    FogImage? chosen;
    int? wanted;   // requested backup (Preselect), kept for the reread

    public RestoreView(AppState state, Action<string> navigate)
    {
        InitializeComponent();
        this.state = state;
        this.navigate = navigate;
        wanted = Preselect;
        Preselect = null;
        Render();
        // List reread on opening (0.11.4): the one read at start-up may miss a
        // copy or a put back made since
        Loaded += async (_, _) =>
        {
            try { await state.ReloadBackupsAsync(); }
            catch (Exception e) when (e is FogApiException or System.Net.Http.HttpRequestException or TaskCanceledException) { }
            Render();
            if (wanted is int id && chosen?.Id != id)
                MessageBox.Show(Window.GetWindow(this)!,
                    "The backup you chose is not in this PC's list on this server. Check the choice below before restoring.",
                    "Restore", MessageBoxButton.OK, MessageBoxImage.Warning);
            wanted = null;
        };
    }

    void Render()
    {
        Choices.Children.Clear();
        // "-small" copies are meant for another disk, not for this PC as it is
        var list = state.Backups.Where(b => !Operations.IsReducedCopy(b)).Take(6).ToList();
        if (list.Count == 0)
        {
            Choices.Children.Add(new TextBlock { Text = "No backup of this PC yet.", Opacity = 0.75 });
            ConfirmCard.Visibility = Visibility.Collapsed;
            SameDisk.Visibility = Visibility.Collapsed;
            return;
        }
        ConfirmCard.Visibility = Visibility.Visible;
        SameDisk.Visibility = Visibility.Visible;
        // The requested backup (until the reread), else the current choice, else the newest
        chosen = list.FirstOrDefault(b => b.Id == wanted) ?? list.FirstOrDefault(b => b.Id == chosen?.Id) ?? list[0];
        foreach (var b in list)
        {
            var rb = new RadioButton { GroupName = "backup", IsChecked = b == chosen, Margin = new Thickness(0, 4, 0, 4) };
            var tb = new TextBlock();
            tb.Inlines.Add(b.Created?.ToString("d MMM yyyy, HH:mm") ?? b.Name);
            tb.Inlines.Add(new System.Windows.Documents.Run("\n" + b.Name) { FontSize = 12, Foreground = System.Windows.Media.Brushes.Gray });
            rb.Content = tb;
            rb.Checked += (_, _) => { chosen = b; Update(); };
            Choices.Children.Add(rb);
        }
        Update();
    }

    void Update()
    {
        if (chosen == null || state.Pc?.WindowsDisk is not DiskInfo disk) return;
        var date = chosen.Created?.ToString("d MMM yyyy") ?? "the day of the backup";
        // Data partitions in the backup: restored only on request
        var hasData = Operations.HasData(chosen);
        if (!hasData) RestoreData.IsChecked = false;
        RestoreData.Visibility = hasData ? Visibility.Visible : Visibility.Collapsed;
        var withData = hasData && RestoreData.IsChecked == true;
        var dataNames = hasData ? Operations.DataSummary(chosen) : "";
        RestoreDataTitle.Text = $"Also put back {dataNames} as it was on {date}";
        RestoreDataSub.Text = withData
            ? "Its current contents are replaced by the backup."
            : "This backup also holds this data partition. Left unticked, the data stays as it is now (usual choice).";
        NowBar.Content = DiskBar.Build(disk, p => p.Role == PartitionRole.Windows ? "Windows today" : null);
        AfterBar.Content = DiskBar.Build(disk, p => p.Role switch
        {
            PartitionRole.Windows => $"Windows of {date}",
            PartitionRole.Data => withData ? $"Data of {date}" : "Data · kept",
            _ => null,
        });
        LossText.Text = $"Everything changed in Windows since {date} is lost: installed programs, settings, and any file kept on the {WinLetter(disk)} drive."
                        + (withData ? $" Everything changed on {dataNames} since {date} is lost too." : "");
        UnderstandText.Text = withData
            ? $"I understand that Windows and {dataNames} go back to {date}"
            : $"I understand that Windows goes back to {date}";
        Understand.IsChecked = false;
        StartButton.IsEnabled = false;
    }

    void RestoreData_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) Update();
    }

    static string WinLetter(DiskInfo d) => (d.Partitions.FirstOrDefault(p => p.Role == PartitionRole.Windows)?.DriveLetter ?? 'C') + ":";

    void Understand_Changed(object sender, RoutedEventArgs e) =>
        StartButton.IsEnabled = Understand.IsChecked == true && chosen != null && state.Host != null
                                && state.NetworkCheck().State != CheckState.Failed;

    void Cancel_Click(object sender, RoutedEventArgs e) => navigate("home");

    void Other_Click(object sender, RoutedEventArgs e) => navigate("restoreother");

    void Start_Click(object sender, RoutedEventArgs e)
    {
        var image = chosen!;
        var withData = Operations.HasData(image) && RestoreData.IsChecked == true;
        var date = image.Created?.ToString("d MMM yyyy, HH:mm") ?? image.Name;
        var warning = $"It goes back to the backup of {date}: programs, settings and files in Windows changed since then are lost."
                      + (withData ? $" {Operations.DataSummary(image)} goes back to that day too." : "");
        var view = new RestartingView(state, navigate, RestartingView.Kind.Restore,
            (ops, step) => ops.PrepareRestoreAsync(image, withData, step), warning);
        ((MainWindow)Window.GetWindow(this)).Show(view);
    }
}
