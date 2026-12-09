using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Services;

namespace FogBackup.Views;

public partial class BackupsView : UserControl
{
    readonly AppState state;
    readonly Action<string> navigate;

    public BackupsView(AppState state, Action<string> navigate)
    {
        InitializeComponent();
        this.state = state;
        this.navigate = navigate;
        state.Changed += Render;
        Unloaded += (_, _) => state.Changed -= Render;
        Render();
    }

    void Render()
    {
        Rows.Children.Clear();
        if (state.Backups.Count == 0)
        {
            Rows.Children.Add(new TextBlock
            {
                Margin = new Thickness(18, 16, 18, 16), FontSize = 14, Opacity = 0.75, TextWrapping = TextWrapping.Wrap,
                Text = state.HasAccessKey ? "No backup of this PC yet." : "Connect FogBackup to the FOG server to see backups.",
            });
            return;
        }
        Sub.Text = $"Kept on {state.Storage} · {state.Backups.Count} backups of this PC";
        foreach (var b in state.Backups)
            Rows.Children.Add(Row(b));
    }

    FrameworkElement Row(FogImage b)
    {
        var grid = new Grid { Margin = new Thickness(18, 12, 18, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Add(grid, 0, new TextBlock { Text = b.Created?.ToString("d MMM yyyy HH:mm") ?? "", FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        var name = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        name.Inlines.Add(new System.Windows.Documents.Run(b.Name) { FontWeight = FontWeights.SemiBold });
        var note = NoteOf(b.Description);
        if (note.Length > 0)
            name.Inlines.Add(new System.Windows.Documents.Run("\n" + note) { FontSize = 13, Foreground = Brushes.Gray });
        Add(grid, 1, name);
        Add(grid, 2, new TextBlock { Text = DiskBar.Gb(b.ServerBytes), FontSize = 14, VerticalAlignment = VerticalAlignment.Center });

        var (kind, bg, fg) = b.Name.EndsWith("-small", StringComparison.OrdinalIgnoreCase)
            ? ("Smaller disk", "#FFF4CE", "#7A4B00")
            : Operations.HasData(b) ? ("Windows + boot + data", "#E5F1FB", "#004A91")
            : Operations.IsSystemImage(b) ? ("Windows + boot", "#E5F1FB", "#004A91") : ("Windows only", "#EDEDED", "#444444");
        Add(grid, 3, new Border
        {
            Background = (Brush)new BrushConverter().ConvertFrom(bg)!, CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 1, 8, 1), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = kind, FontSize = 12, Foreground = (Brush)new BrushConverter().ConvertFrom(fg)! },
        });
        var restore = new Button { Content = "Restore", Padding = new Thickness(14, 4, 14, 4), VerticalAlignment = VerticalAlignment.Center };
        restore.Click += (_, _) =>
        {
            RestoreView.Preselect = b.Id;
            navigate("restore");
        };
        Add(grid, 4, restore);

        return new Border
        {
            BorderBrush = (Brush)FindResource("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = grid,
        };
    }

    static void Add(Grid g, int col, UIElement e)
    {
        Grid.SetColumn(e, col);
        g.Children.Add(e);
    }

    // The description starts with the user's note, followed by a full stop
    static string NoteOf(string desc)
    {
        var i = desc.IndexOf(". ", StringComparison.Ordinal);
        return i > 0 && !desc.StartsWith("Windows", StringComparison.Ordinal) ? desc[..i] : "";
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await state.RefreshAsync();
}
