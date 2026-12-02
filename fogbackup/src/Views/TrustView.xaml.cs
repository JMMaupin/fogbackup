using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Services;

namespace FogBackup.Views;

// Have a PC with Secure Boot on trust FOG: signed chain, network restart, then
// the "Enroll Secure Boot Key" entry of FOG's menu and the blue MokManager
// screen (see Operations.PrepareTrustAsync). No countdown: the user must be in
// front of the PC's screen before restarting.
public partial class TrustView : UserControl
{
    readonly AppState state;
    readonly Action<string> navigate;
    readonly Operations ops;
    int? prepared;   // FOG host once ready

    static readonly (string Key, string Text)[] Steps =
    [
        ("registered", "This PC registered on the FOG server"),
        ("image", "Network start switched to the signed (Secure Boot) chain"),
        ("task", "Signed chain in service on the FOG server"),
        ("netboot", "Next start set to the network (once)"),
    ];

    public TrustView(AppState state, Action<string> navigate)
    {
        InitializeComponent();
        this.state = state;
        this.navigate = navigate;
        ops = new Operations(state);
    }

    async void Main_Click(object sender, RoutedEventArgs e)
    {
        if (prepared != null)
        {
            Operations.RestartNow();
            return;
        }
        MainButton.IsEnabled = false;
        ProgressCard.Visibility = Visibility.Visible;
        StepsPanel.Children.Clear();
        var lines = Steps.ToDictionary(s => s.Key, s => AddLine(s.Text));
        Show("Preparing…", ok: true);
        try
        {
            prepared = await ops.PrepareTrustAsync(k =>
            {
                if (lines.TryGetValue(k, out var t)) Done(t);
            });
            MainButton.Content = "Restart now";
            MainButton.IsEnabled = true;
            Show("Ready. Go to the PC's screen, then restart.", ok: true);
        }
        catch (Exception ex) when (ex is FogApiException or InvalidOperationException)
        {
            Show(ex.Message, ok: false);
            MainButton.IsEnabled = true;
        }
    }

    async void Cancel_Click(object sender, RoutedEventArgs e)
    {
        // Nothing prepared: simply go back; otherwise the scheduled network boot is
        // cancelled (the "secureboot" profile stays: backups use it too)
        if (prepared != null || ops.HostId != null)
        {
            try { await ops.CancelAsync(prepared ?? ops.HostId!.Value); }
            catch (FogApiException ex) { Show(ex.Message, ok: false); return; }
        }
        navigate("home");
    }

    TextBlock AddLine(string text)
    {
        var t = new TextBlock { Text = "○  " + text, Margin = new Thickness(0, 2, 0, 2), Opacity = 0.6 };
        StepsPanel.Children.Add(t);
        return t;
    }

    static void Done(TextBlock t)
    {
        t.Text = "✓  " + t.Text[3..];
        t.Opacity = 1;
    }

    void Show(string text, bool ok)
    {
        Result.Text = text;
        Result.Foreground = ok ? (Brush)FindResource("OkBrush") : (Brush)FindResource("FailBrush");
    }
}
