using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using FogBackup.Services;

namespace FogBackup.Views;

// Interface parts shared by the 0.11.0 screens (Backups, PCs, Activity, Trash,
// details window), built in code
static class Ui
{
    public static Brush Hex(string hex) => (Brush)new BrushConverter().ConvertFrom(hex)!;

    public static Brush Res(FrameworkElement e, string key) => (Brush)e.FindResource(key);

    // Colours readable in light and dark themes: highlight of a selected row
    // (translucent blue) and the theme's accent text
    public static readonly Brush SelectedFill = new SolidColorBrush(Color.FromArgb(0x38, 0x00, 0x78, 0xD4));
    public static Brush AccentText(FrameworkElement e) =>
        e.TryFindResource("AccentTextFillColorPrimaryBrush") as Brush ?? Hex("#0078D4");

    public static Border Chip(string text, string bg, string fg, double left = 8) => new()
    {
        Background = Hex(bg), CornerRadius = new CornerRadius(9),
        Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(left, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 12, Foreground = Hex(fg) },
    };

    public static TextBlock Text(string text, double size = 14, double opacity = 1, bool bold = false, bool wrap = true) => new()
    {
        Text = text, FontSize = size, Opacity = opacity, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center,
    };

    public static TextBlock Colored(string text, Brush color, double size = 13, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
    };

    // Two lines: main text in bold, detail in grey
    public static TextBlock TwoLines(string top, string bottom, double size = 14)
    {
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        tb.Inlines.Add(new Run(top) { FontWeight = FontWeights.SemiBold, FontSize = size });
        if (bottom.Length > 0) tb.Inlines.Add(new Run("\n" + bottom) { FontSize = 13, Foreground = Brushes.Gray });
        return tb;
    }

    public static Button Button(string text, Action click, bool small = true, string? tip = null)
    {
        var b = new Button
        {
            Content = text, Padding = small ? new Thickness(12, 3, 12, 3) : new Thickness(14, 5, 14, 5),
            Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        if (tip != null) b.ToolTip = tip;
        b.Click += (_, _) => click();
        return b;
    }

    public static Button Accent(string text, Action click)
    {
        var b = Button(text, click);
        if (Application.Current.TryFindResource("AccentButtonStyle") is Style st) b.Style = st;
        return b;
    }

    // Link button (blue text, no frame): "+ Copy here", name of a backup
    public static Button Link(UIElement content, Action click, string? name = null)
    {
        var b = new Button
        {
            Content = content, Padding = new Thickness(0, 2, 0, 2), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand,
        };
        if (name != null) System.Windows.Automation.AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    // Icon (Segoe Fluent Icons) followed by a text
    public static StackPanel Icon(string glyph, string text, Brush? color = null, double size = 13)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var i = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons"), Text = glyph, FontSize = size, Margin = new Thickness(0, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var t = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        if (color != null) i.Foreground = t.Foreground = color;
        p.Children.Add(i);
        p.Children.Add(t);
        return p;
    }

    public const string GlyphCheck = "", GlyphAdd = "", GlyphWarn = "", GlyphTrash = "",
                        GlyphCopy = "", GlyphUp = "", GlyphDown = "", GlyphPc = "",
                        GlyphSync = "", GlyphCancel = "";

    // Segmented switch (All / By PC / This PC): toggle buttons
    public static Border Segmented(IReadOnlyList<string> labels, int selected, Action<int> pick, string name)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        System.Windows.Automation.AutomationProperties.SetName(row, name);
        for (var i = 0; i < labels.Count; i++)
        {
            var k = i;
            var b = new ToggleButton
            {
                Content = labels[i], IsChecked = i == selected, Padding = new Thickness(14, 4, 14, 4),
                Margin = new Thickness(i == 0 ? 0 : 4, 0, 0, 0), FontWeight = i == selected ? FontWeights.SemiBold : FontWeights.Normal,
            };
            b.Click += (_, _) => pick(k);
            row.Children.Add(b);
        }
        return new Border { Child = row, VerticalAlignment = VerticalAlignment.Center };
    }

    // Small dot of a server (PCs): OFF, TRA… coloured by state
    public static Border ServerPill(ServerCell c)
    {
        var (bg, fg, border, dash) = c.State switch
        {
            Presence.Stored => ("#0F7B0F", "#FFFFFF", "#0F7B0F", false),
            Presence.Copying or Presence.PuttingBack or Presence.Capturing => ("#005FB8", "#FFFFFF", "#005FB8", false),
            Presence.CopyFailed => ("#B35C00", "#FFFFFF", "#B35C00", false),
            Presence.InTrash or Presence.MovingToTrash => ("#E3E3E3", "#5F5F5F", "#E3E3E3", false),
            Presence.Offline => ("#FFFFFF", "#6B6B6B", "#9A9A9A", true),
            _ => ("#FFFFFF", "#5F5F5F", "#9A9A9A", false),
        };
        var label = Short(c.Server.DisplayName);
        var tb = new TextBlock
        {
            Text = label, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Hex(fg), HorizontalAlignment = HorizontalAlignment.Center,
            TextDecorations = c.State is Presence.InTrash ? TextDecorations.Strikethrough : null,
        };
        var pill = new Border
        {
            Child = tb, Background = Hex(bg), BorderBrush = Hex(border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            MinWidth = 34, Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(4, 0, 0, 0), ToolTip = $"{c.Server.DisplayName}: {c.Label}",
        };
        if (dash) pill.Opacity = 0.7;
        System.Windows.Automation.AutomationProperties.SetName(pill, $"{c.Server.DisplayName}: {c.Label}");
        return pill;
    }

    // Three letters for a dot: "Office" → "OFF", "Travel server" → "TRA"; a name of
    // four letters or less is kept whole
    public static string Short(string name)
    {
        var letters = new string(name.Where(char.IsLetterOrDigit).ToArray());
        return (letters.Length <= 4 ? letters : letters[..3]).ToUpperInvariant();
    }

    public static string When(DateTime? d) => d is not DateTime x ? ""
        : x.Date == DateTime.Today ? $"Today {x:HH:mm}"
        : x.Date == DateTime.Today.AddDays(-1) ? $"Yesterday {x:HH:mm}"
        : x.Year == DateTime.Today.Year ? $"{x:d MMM HH:mm}" : $"{x:d MMM yyyy HH:mm}";

    public static T Docked<T>(T e, Dock side) where T : UIElement
    {
        DockPanel.SetDock(e, side);
        return e;
    }

    public static void Add(Grid g, int col, UIElement e)
    {
        Grid.SetColumn(e, col);
        g.Children.Add(e);
    }

    public static string Gb(long bytes) => DiskBar.Gb(bytes);
}
