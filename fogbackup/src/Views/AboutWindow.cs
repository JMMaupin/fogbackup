using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media.Imaging;

namespace FogBackup.Views;

// "About" box of the Settings screen (0.9.2): one sentence, the author, a
// summary, the link to the GitHub repository
public sealed class AboutWindow : Window
{
    public const string Repository = "https://github.com/JMMaupin/fogbackup";

    public AboutWindow(Window owner)
    {
        Owner = owner;
        Title = "About FogBackup";
        SizeToContent = SizeToContent.Height;
        Width = 520;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var panel = new StackPanel { Margin = new Thickness(28, 24, 28, 22) };

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var icon = new Image
        {
            Source = new BitmapImage(new Uri("pack://application:,,,/Assets/FogBackup.ico")),
            Width = 48, Height = 48, Margin = new Thickness(0, 0, 16, 0),
        };
        DockPanel.SetDock(icon, Dock.Left);
        head.Children.Add(icon);
        head.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = $"FogBackup {MainWindow.AppVersion}", FontSize = 22, FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = "Made by diJMedia · JMMaupin", FontSize = 13, Opacity = 0.75 },
            },
        });
        panel.Children.Add(head);

        panel.Children.Add(Para("Backs up and restores Windows PCs over the local network, with a FOG server.",
            semiBold: true));
        foreach (var line in new[]
        {
            "• Backs up Windows and its system partitions in one click: the PC restarts, is copied to the FOG server over the network, then comes back to Windows by itself.",
            "• Restores this PC, or another PC whose disk failed or was replaced, even onto a blank disk.",
            "• Works with Secure Boot (Trust FOG), with several FOG servers on the same network, and with older firmware that needs a particular network start.",
            "• Keeps itself up to date from the FOG server it is connected to.",
        })
            panel.Children.Add(Para(line));

        panel.Children.Add(new TextBlock
        {
            Margin = new Thickness(0, 12, 0, 0), FontSize = 13,
            Inlines = { new Run("Source code: "), Link(Repository.Replace("https://", ""), Repository) },
        });
        panel.Children.Add(new TextBlock
        {
            Margin = new Thickness(0, 4, 0, 0), FontSize = 13,
            Inlines =
            {
                new Run("User guide: "), Link("English", Repository + "/blob/main/docs/GUIDE.md"),
                new Run(" · "), Link("Français", Repository + "/blob/main/docs/GUIDE.fr.md"),
            },
        });

        var close = new Button
        {
            Content = "Close", Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 20, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true, IsCancel = true,
        };
        close.Click += (_, _) => Close();
        panel.Children.Add(close);

        Content = new Border { Child = panel };   // frame without margin: faithful capture (--screenshots)
    }

    // Link opened in the default browser
    static Hyperlink Link(string text, string url)
    {
        var link = new Hyperlink(new Run(text)) { NavigateUri = new Uri(url) };
        link.RequestNavigate += (_, e) =>
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            e.Handled = true;
        };
        return link;
    }

    static TextBlock Para(string text, bool semiBold = false) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13.5, Margin = new Thickness(0, 0, 0, 8),
        FontWeight = semiBold ? FontWeights.SemiBold : FontWeights.Normal,
    };
}
