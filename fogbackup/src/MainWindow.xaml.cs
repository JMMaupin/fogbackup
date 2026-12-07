using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Services;
using FogBackup.Views;

namespace FogBackup;

public partial class MainWindow : Window
{
    readonly AppState state = new();

    public static string AppVersion =>
        typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "?";

    // (screen, PNG file): "--snapshot" mode of App
    public (string Page, string File)? SnapshotRequest { get; set; }

    // Folder of the user guide screenshots: "--screenshots" mode of App (demo)
    public string? ScreenshotFolder { get; set; }

    public MainWindow()
    {
        InitializeComponent();
        // Version x.y.z (<Version> tag of the project): title and bottom of the menu
        Title = $"FogBackup {AppVersion}";
        VersionText.Text = $"FogBackup {AppVersion}";
        state.Changed += UpdateServerStatus;
        Loaded += async (_, _) =>
        {
            Navigate("home");
            await state.RefreshAsync();
            if (ScreenshotFolder != null)
            {
                await DemoScreenshots.RunAsync(this, state, ScreenshotFolder);
                Application.Current.Shutdown();
                return;
            }
            if (SnapshotRequest is var (page, file))
            {
                Navigate(page);
                await Task.Delay(4000);   // screens that load from FOG
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                SaveSnapshot(file);
                Application.Current.Shutdown();
            }
        };
        Closed += (_, _) => state.Dispose();
        // Started by another program (busy Explorer, script), Windows opens the
        // window behind the others: bring it to the foreground
        ContentRendered += (_, _) =>
        {
            if (SnapshotRequest != null || ScreenshotFolder != null) return;
            Topmost = true;
            Topmost = false;
            Activate();
        };
    }

    // Screen change, from the menu or from a button of a screen
    public void Navigate(string page)
    {
        foreach (var list in new[] { Nav, NavBottom })
            foreach (ListBoxItem item in list.Items)
                if ((string)item.Tag == page && !item.IsSelected)
                {
                    item.IsSelected = true;   // triggers Nav_SelectionChanged again
                    return;
                }
        Host.Content = page switch
        {
            "backup" => new BackupView(state, Navigate),
            "restore" => new RestoreView(state, Navigate),
            "backups" => new BackupsView(state, Navigate),
            "settings" => new SettingsView(state),
            "restoreother" => new RestoreOtherView(state),
            "pcs" => new PcsView(state, Navigate),
            _ => new HomeView(state, Navigate),
        };
    }

    // Screen without a menu entry (countdown before restart)
    public void Show(UIElement view)
    {
        Nav.SelectedItem = null;
        NavBottom.SelectedItem = null;
        Host.Content = view;
    }

    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Host == null || sender is not ListBox list || list.SelectedItem is not ListBoxItem item) return;
        // A single entry selected across the top and bottom menus
        (list == Nav ? NavBottom : Nav).SelectedItem = null;
        Navigate((string)item.Tag);
    }

    internal void SaveSnapshot(string file)
    {
        var root = (FrameworkElement)Content;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle(TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush ?? Brushes.White, null,
                new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bmp.Render(bg);
        bmp.Render(root);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = System.IO.File.Create(file);
        enc.Save(fs);
    }

    void UpdateServerStatus()
    {
        var ok = state.ServerError == null && state.ServerVersion != null;
        ServerDot.Fill = ok ? (Brush)FindResource("OkBrush") : (Brush)FindResource("FailBrush");
        ServerText.Text = ok ? "FOG server connected" : "FOG server unavailable";
        // Server not set (built without a default address): no address to show
        ServerSub.Text = Uri.TryCreate(state.Settings.Server, UriKind.Absolute, out var uri) ? uri.Host : "Not set";
    }
}
