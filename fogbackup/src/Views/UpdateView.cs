using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FogBackup.Views;

// Update screen (0.9.0): target version, download progress, then restart or
// failure (the current version then stays in place)
public sealed class UpdateView : UserControl
{
    readonly TextBlock title = new() { FontSize = 24, FontWeight = FontWeights.SemiBold };
    readonly TextBlock sub = new() { FontSize = 14, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 14) };
    readonly ProgressBar bar = new() { Height = 6, Minimum = 0, Maximum = 100 };
    readonly TextBlock pct = new() { FontSize = 13, Opacity = 0.75, Margin = new Thickness(0, 8, 0, 0) };

    public UpdateView(string current, string target, string server)
    {
        title.Text = $"Updating FogBackup to {target}";
        sub.Text = $"FogBackup {current} is replaced by the version published on {server}. It restarts by itself.";
        pct.Text = "Downloading…";
        var card = new Border
        {
            Style = (Style)FindResource("Card"), Width = 540, Padding = new Thickness(30, 26, 30, 26),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Children = { title, sub, bar, pct } },
        };
        Content = new Grid { Children = { card } };
    }

    public void Report(double part)
    {
        bar.Value = part * 100;
        pct.Text = $"Downloading… {part:P0}";
    }

    public void Done()
    {
        bar.Value = 100;
        pct.Text = "Installed. Restarting FogBackup…";
    }

    public void Failed(string message)
    {
        bar.Foreground = (Brush)FindResource("FailBrush");
        pct.Text = "Update failed, this version stays: " + message;
    }
}
