using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Models;

namespace FogBackup.Views;

// Bar of a disk: one cell per partition, width proportional to its size
// (the small system partitions keep a minimum width).
// With showUsage, each cell shows its used space (dark shade, on the left)
// and its free space (light shade), like Disk Management.
public static class DiskBar
{
    public static FrameworkElement Build(DiskInfo disk, Func<PartitionInfo, string?>? labelOf = null, bool showUsage = false)
    {
        var grid = new Grid { Height = 34, ClipToBounds = true };
        var total = (double)disk.Partitions.Sum(p => p.Size);
        var col = 0;
        foreach (var p in disk.Partitions)
        {
            var weight = Math.Max(p.Size / total, 0.025);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
            var corner = new CornerRadius(col == 0 ? 4 : 0, 0, 0, col == 0 ? 4 : 0);
            var cell = new Grid
            {
                Margin = new Thickness(col == 0 ? 0 : 2, 0, 0, 0),
                ToolTip = Describe(p),
            };
            var ratio = showUsage ? UsedRatio(p) : null;
            if (ratio is double r)
            {
                // used on the left, free on the right
                cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(r, 0.0001), GridUnitType.Star) });
                cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - r, 0.0001), GridUnitType.Star) });
                var usedPart = new Border { Background = UsedBrushOf(p.Role), CornerRadius = corner };
                var freePart = new Border { Background = FreeBrushOf(p.Role), CornerRadius = r < 0.001 ? corner : new CornerRadius(0) };
                Grid.SetColumn(freePart, 1);
                if (r < 0.001) Grid.SetColumnSpan(freePart, 2);
                cell.Children.Add(freePart);
                if (r >= 0.001) cell.Children.Add(usedPart);
            }
            else
            {
                cell.Children.Add(new Border { Background = BrushOf(p.Role), CornerRadius = corner });
            }
            var label = labelOf?.Invoke(p) ?? DefaultLabel(p, showUsage);
            if (label != null && weight > 0.12)
            {
                var text = new TextBlock
                {
                    Text = label,
                    Foreground = p.Role == PartitionRole.Windows ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)),
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 4, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                if (cell.ColumnDefinitions.Count > 0) Grid.SetColumnSpan(text, cell.ColumnDefinitions.Count);
                cell.Children.Add(text);
            }
            Grid.SetColumn(cell, col++);
            grid.Children.Add(cell);
        }
        return grid;
    }

    // Table under the bar: one row per partition, with its size, its used
    // space (value and gauge) and what the backup does with it
    public static FrameworkElement BuildTable(DiskInfo disk)
    {
        var grid = new Grid();
        foreach (var w in new[] { 22.0, double.NaN, 64, 96, 96, 150, 120 })
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = double.IsNaN(w) ? new GridLength(1, GridUnitType.Star) : new GridLength(w),
            });
        var row = 0;
        AddRow(grid, row++, null, "Partition", "File sys.", "Size", "Used", null, "Backup", header: true);
        foreach (var p in disk.Partitions)
        {
            var used = p.UsedBytes is long u ? Gb(u) : "—";
            AddRow(grid, row++, p, $"{p.Number} · {NameOf(p)}", p.FileSystem ?? "—", Gb(p.Size), used,
                UsedRatio(p), p.IsBackedUp ? "backed up" : "never touched", header: false);
        }
        return grid;
    }

    static void AddRow(Grid grid, int row, PartitionInfo? p, string name, string fs, string size, string used,
        double? ratio, string backup, bool header)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var margin = new Thickness(0, header ? 0 : 3, 12, header ? 4 : 3);
        TextBlock Cell(string text, int column, bool right = false, double opacity = 1)
        {
            var t = new TextBlock
            {
                Text = text,
                FontSize = header ? 12 : 13,
                Opacity = header ? 0.6 : opacity,
                Margin = margin,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetRow(t, row);
            Grid.SetColumn(t, column);
            grid.Children.Add(t);
            return t;
        }
        if (p != null)
        {
            var swatch = new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(2),
                Background = BrushOf(p.Role),
                BorderBrush = p.IsBackedUp ? null : new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)),
                BorderThickness = new Thickness(p.IsBackedUp ? 0 : 1),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetRow(swatch, row);
            grid.Children.Add(swatch);
        }
        Cell(name, 1);
        Cell(fs, 2, opacity: 0.75);
        Cell(size, 3, right: true);
        Cell(used, 4, right: true);
        if (!header)
        {
            // usage gauge + percentage
            var gauge = new Grid { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            gauge.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            gauge.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            var track = new Border
            {
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80)),
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (ratio is double r && p != null)
            {
                var bar = new Grid();
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(r, 0.0001), GridUnitType.Star) });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - r, 0.0001), GridUnitType.Star) });
                bar.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = GaugeBrushOf(p.Role) });
                track.Child = bar;
            }
            gauge.Children.Add(track);
            var pct = new TextBlock
            {
                Text = ratio is double rr ? $"{rr * 100:0}%" : "",
                FontSize = 12,
                Opacity = 0.75,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(pct, 1);
            gauge.Children.Add(pct);
            Grid.SetRow(gauge, row);
            Grid.SetColumn(gauge, 5);
            grid.Children.Add(gauge);
        }
        Cell(backup, 6, opacity: p?.IsBackedUp == false ? 0.6 : 0.9);
    }

    static double? UsedRatio(PartitionInfo p) =>
        p.UsedBytes is long u && p.Size > 0 ? Math.Clamp(u / (double)p.Size, 0, 1) : null;

    public static string NameOf(PartitionInfo p) => p.Role switch
    {
        PartitionRole.Efi => "EFI system",
        PartitionRole.Msr => "MSR (reserved)",
        PartitionRole.Windows => $"Windows{(p.DriveLetter is char c ? $" ({c}:)" : "")}",
        PartitionRole.Recovery => "Recovery (WinRE)",
        PartitionRole.Data => p.DisplayName,
        _ => string.IsNullOrWhiteSpace(p.Label) ? "Other" : p.Label!.Trim(),
    };

    static string? DefaultLabel(PartitionInfo p, bool showUsage)
    {
        // "613.5 / 688.5 GB": used / size, short to fit in the cell
        var size = showUsage && p.UsedBytes is long u
            ? (u >= 1_000_000_000 ? $"{u / 1e9:0.#} / {Gb(p.Size)}" : $"{Gb(u)} / {Gb(p.Size)}")
            : Gb(p.Size);
        return p.Role switch
        {
            PartitionRole.Windows => $"Windows ({p.DriveLetter}:) · {size}",
            PartitionRole.Data => $"{(string.IsNullOrEmpty(p.Label) ? "Data" : p.Label)}{(p.DriveLetter is char c ? $" ({c}:)" : "")} · {size}",
            _ => null,
        };
    }

    static string Describe(PartitionInfo p) => $"Partition {p.Number} · {NameOf(p)} · {Gb(p.Size)}" +
        (p.UsedBytes is long u ? $" · {Gb(u)} used" : "") +
        (p.IsBackedUp ? " · backed up" : " · never touched");

    public static string Gb(long bytes) => bytes >= 1_000_000_000
        ? $"{bytes / 1e9:0.#} GB"
        : $"{bytes / 1e6:0} MB";

    public static Brush BrushOf(PartitionRole role) => role switch
    {
        PartitionRole.Windows => new SolidColorBrush(Color.FromRgb(0x00, 0x5F, 0xB8)),
        PartitionRole.Data or PartitionRole.Other => Hatched(0xE4, 0xF5),
        _ => new SolidColorBrush(Color.FromRgb(0x5B, 0x6B, 0x7B)),
    };

    // Used space: shade of the partition
    static Brush UsedBrushOf(PartitionRole role) => role switch
    {
        PartitionRole.Data or PartitionRole.Other => Hatched(0xC4, 0xD6),
        _ => BrushOf(role),
    };

    // Free space: same shade, lightened
    static Brush FreeBrushOf(PartitionRole role) => role switch
    {
        PartitionRole.Windows => new SolidColorBrush(Color.FromRgb(0x5E, 0x97, 0xD3)),
        PartitionRole.Data or PartitionRole.Other => Hatched(0xEC, 0xFA),
        _ => new SolidColorBrush(Color.FromRgb(0x95, 0xA1, 0xAD)),
    };

    // Table gauge: full shade, readable on a light as well as a dark background
    static Brush GaugeBrushOf(PartitionRole role) => role switch
    {
        PartitionRole.Windows => new SolidColorBrush(Color.FromRgb(0x2B, 0x88, 0xD8)),
        PartitionRole.Data or PartitionRole.Other => new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xA8)),
        _ => new SolidColorBrush(Color.FromRgb(0x8A, 0x97, 0xA4)),
    };

    // Hatching: data never read nor written
    static Brush Hatched(byte dark, byte light)
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(10, 10),
            MappingMode = BrushMappingMode.Absolute,
            SpreadMethod = GradientSpreadMethod.Repeat,
        };
        b.GradientStops.Add(new GradientStop(Color.FromRgb(dark, dark, dark), 0));
        b.GradientStops.Add(new GradientStop(Color.FromRgb(dark, dark, dark), 0.5));
        b.GradientStops.Add(new GradientStop(Color.FromRgb(light, light, light), 0.5));
        b.GradientStops.Add(new GradientStop(Color.FromRgb(light, light, light), 1));
        return b;
    }
}
