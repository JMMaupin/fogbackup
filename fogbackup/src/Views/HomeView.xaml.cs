using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Models;
using FogBackup.Services;

namespace FogBackup.Views;

public partial class HomeView : UserControl
{
    readonly AppState state;
    readonly Action<string> navigate;

    public HomeView(AppState state, Action<string> navigate)
    {
        InitializeComponent();
        this.state = state;
        this.navigate = navigate;
        state.Changed += Render;
        // Follows the last FOG task while the home screen is shown
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += async (_, _) => await state.RefreshLastTaskAsync();
        Loaded += (_, _) => timer.Start();
        Unloaded += (_, _) =>
        {
            timer.Stop();
            state.Changed -= Render;
        };
        Render();
    }

    // Outcome banner: task pending (yellow), finished (green) or failed (red)
    void RenderOutcome()
    {
        var t = state.LastTask;
        var recent = t?.Changed is DateTime c && DateTime.Now - c < TimeSpan.FromHours(24);
        OutcomeRetry.Visibility = OutcomeCancel.Visibility = Visibility.Collapsed;
        if (t == null || (!t.IsActive && !recent) || t.StateId == FogTask.Cancelled)
        {
            OutcomeBox.Visibility = Visibility.Collapsed;
            return;
        }
        var backup = t.TypeId == FogClient.TaskCapture;
        var kind = backup ? "backup" : "restore";
        var image = state.Backups.FirstOrDefault(i => i.Id == t.ImageId);
        OutcomeBox.Visibility = Visibility.Visible;
        if (t.IsActive)
        {
            SetOutcome("#FFF4CE", "#7A4B00", "");
            OutcomeTitle.Text = $"A {kind} is waiting for this PC";
            OutcomeText.Text = t.StateId == FogTask.Queued
                ? $"Windows started without going through the network, so the {kind} has not happened yet. Restart now to do it, or cancel it. "
                  + "If this happens again, the firmware ignores the one-time network start: turn off “Legacy Support” (CSM) in the BIOS, "
                  + "or press F12 at the maker's logo and choose IPv4."
                : $"The FOG server still shows this {kind} as running, but Windows is running. Cancel it if it is stuck.";
            OutcomeRetry.Visibility = t.StateId == FogTask.Queued ? Visibility.Visible : Visibility.Collapsed;
            OutcomeCancel.Visibility = Visibility.Visible;
        }
        else if (t.StateId == FogTask.Complete)
        {
            SetOutcome("#DFF6DD", "#0F5D0F", "");
            OutcomeTitle.Text = $"{(backup ? "Backup" : "Restore")} finished {When(t.Changed)}";
            OutcomeText.Text = backup
                ? (image != null ? $"“{image.Name}” · {DiskBar.Gb(image.ServerBytes)} on {state.Storage}." : $"The backup is on {state.Storage}.")
                : $"Windows and its boot partitions were put back{(image != null ? $" from “{image.Name}”" : "")}. Data partitions were not touched.";
        }
        else
        {
            SetOutcome("#FDE7E9", "#A4262C", "");
            OutcomeTitle.Text = $"The last {kind} failed ({When(t.Changed)})";
            OutcomeText.Text = backup
                ? "No backup was made and Windows was not changed. Check the list below, then back up again."
                : "Check that Windows starts and works normally, then try again.";
        }
    }

    // Secure Boot on and FOG not trusted yet: steps to follow
    void RenderTrust()
    {
        var sb = state.SecureBoot;
        TrustBox.Visibility = sb is SecureBootStatus.NotTrusted or SecureBootStatus.Pending && state.HasAccessKey
            ? Visibility.Visible : Visibility.Collapsed;
        if (sb == SecureBootStatus.Pending)
        {
            TrustTitle.Text = "Did you confirm the blue screen?";
            TrustText.Text = "After the last restart, the blue “MOK management” screen should have shown: "
                             + "Enroll key from disk, MOK.der, Continue, Yes, then Reboot. If you did it, say so here; "
                             + "if it was missed, start again.";
            TrustStart.Content = "Start again…";
            TrustDone.Visibility = Visibility.Visible;
        }
        else
        {
            TrustTitle.Text = "Secure Boot is on: this PC must trust FOG once";
            TrustText.Text = "About 2 minutes. The PC restarts on the network; someone must be at its screen "
                             + "to choose a menu entry and confirm a blue screen. Secure Boot stays on.";
            TrustStart.Content = "Trust FOG…";
            TrustDone.Visibility = Visibility.Collapsed;
        }
    }

    // Windows starts from another disk (0.11.7): the risk is explained, and a
    // repair is offered when possible (UEFI, GPT, BitLocker off)
    void RenderStartup()
    {
        var pc = state.Pc;
        if (pc is not { StartsFromOtherDisk: true, WindowsDisk: { } w, SystemDisk: { } s })
        {
            StartupBox.Visibility = Visibility.Collapsed;
            return;
        }
        StartupBox.Visibility = Visibility.Visible;
        var plan = StartupRepair.MakePlan(pc, out var refusal);
        StartupText.Text = $"Windows is on Disk {w.Number} ({w.FriendlyName}) but starts from Disk {s.Number} ({s.FriendlyName}). "
                           + $"If Disk {s.Number} is removed, replaced or wiped, this PC no longer starts. "
                           + "Until this is repaired, only C: can be backed up."
                           + (plan == null && refusal != null ? " " + refusal : "");
        RepairButton.Visibility = plan != null ? Visibility.Visible : Visibility.Collapsed;
    }

    void Repair_Click(object sender, RoutedEventArgs e)
    {
        if (state.Pc is { } pc && StartupRepair.MakePlan(pc, out _) is { } plan)
            (Window.GetWindow(this) as MainWindow)?.Show(new RepairStartupView(state, navigate, plan));
    }

    void TrustStart_Click(object sender, RoutedEventArgs e) =>
        (Window.GetWindow(this) as MainWindow)?.Show(new TrustView(state, navigate));

    async void TrustDone_Click(object sender, RoutedEventArgs e)
    {
        if (state.Fog == null || state.Host == null) return;
        TrustDone.IsEnabled = false;
        try
        {
            await state.Fog.MarkSecureBootConfirmedAsync(state.Host.Id);
            await state.RefreshAsync();
        }
        catch (FogApiException ex)
        {
            TrustText.Text = "Could not record it on the FOG server: " + ex.Message;
        }
        finally
        {
            TrustDone.IsEnabled = true;
        }
    }

    // Update that has just happened (0.11.8): announced until OK is clicked
    void RenderUpdated()
    {
        if (App.UpdatedFrom is not { } from)
        {
            UpdatedBox.Visibility = Visibility.Collapsed;
            return;
        }
        UpdatedBox.Visibility = Visibility.Visible;
        UpdatedTitle.Text = $"FogBackup was updated to {MainWindow.AppVersion}";
        UpdatedText.Text = $"It was {from}. The new version came from the FOG server “{state.Server.DisplayName}” "
                           + "and was checked against the fingerprint the server publishes.";
    }

    void UpdatedOk_Click(object sender, RoutedEventArgs e)
    {
        App.UpdatedFrom = null;
        RenderUpdated();
    }

    void SetOutcome(string back, string fore, string glyph)
    {
        OutcomeBox.Background = (Brush)new BrushConverter().ConvertFromString(back)!;
        var f = (Brush)new BrushConverter().ConvertFromString(fore)!;
        OutcomeTitle.Foreground = OutcomeText.Foreground = OutcomeGlyph.Foreground = f;
        OutcomeGlyph.Text = glyph;
    }

    void OutcomeRetry_Click(object sender, RoutedEventArgs e)
    {
        var t = state.LastTask;
        var question = "The PC restarts now and starts on the network. Save your work first.\n\nRestart now?";
        if (t != null && t.TypeId != FogClient.TaskCapture)
        {
            var image = state.Backups.FirstOrDefault(i => i.Id == t.ImageId);
            var date = image?.Created?.ToString("d MMM yyyy, HH:mm") ?? image?.Name ?? "the backup";
            question = $"This RESTORES Windows on this PC to the backup of {date}: programs, settings and files in Windows "
                       + "changed since then are lost.\n\nSave your work first. Restart and restore now?";
        }
        if (MessageBox.Show(question, "FogBackup", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;
        try
        {
            Operations.RestartToNetwork(forBackup: t?.TypeId == FogClient.TaskCapture, bootMac: state.BootMac);
        }
        catch (Exception ex) when (ex is FogApiException or InvalidOperationException)
        {
            OutcomeText.Text = "Could not restart on the network: " + ex.Message;
        }
    }

    async void OutcomeCancel_Click(object sender, RoutedEventArgs e)
    {
        if (state.LastTask is not { } t) return;
        OutcomeCancel.IsEnabled = false;
        try
        {
            // Backup cancelled: its empty image is removed, the list is read again
            if (await new Operations(state).CancelAsync(t.HostId) != null)
                await state.RefreshAsync();
            else
                await state.RefreshLastTaskAsync();
        }
        catch (FogApiException ex)
        {
            OutcomeText.Text = ex.Message;
        }
        finally
        {
            OutcomeCancel.IsEnabled = true;
        }
    }

    void Render()
    {
        var pc = state.Pc;
        if (pc == null) return;
        // "HP HP ProDesk": the model sometimes repeats the manufacturer's name
        var model = pc.Model.StartsWith(pc.Manufacturer, StringComparison.OrdinalIgnoreCase) ? pc.Model : $"{pc.Manufacturer} {pc.Model}";
        PcLine.Text = $"{pc.ComputerName} · {model.Trim()} · {pc.OsName}";
        RenderUpdated();
        RenderOutcome();
        RenderTrust();
        RenderStartup();

        // Last backup
        // Shrunk copies excluded: they are dated from their creation on the server
        var real = state.Backups.Where(b => !Operations.IsReducedCopy(b)).ToList();
        var last = real.FirstOrDefault();
        if (last != null)
        {
            LastTitle.Text = "Windows is backed up";
            LastSub.Text = $"Last backup {When(last.Created)} · {DiskBar.Gb(last.ServerBytes)} on {state.Storage} · {real.Count} kept";
            SetIcon(ok: true);
        }
        else
        {
            LastTitle.Text = state.Host == null ? "No backup yet" : "No backup of Windows yet";
            LastSub.Text = state.HasAccessKey ? "Back up Windows once to be able to restore it." : "Connect FogBackup to the FOG server to see backups.";
            SetIcon(ok: false);
        }

        // Windows disk
        if (pc.WindowsDisk is { } d)
        {
            DiskTitle.Text = $"Disk {d.Number} · {d.FriendlyName} · {DiskBar.Gb(d.Size)}";
            DiskStyle.Text = $"{d.PartitionStyle} · {pc.Firmware}";
            DiskBarHost.Content = DiskBar.Build(d, showUsage: true);
            DiskTableHost.Content = DiskBar.BuildTable(d);
        }

        // Checks
        var checks = state.AllChecks().ToList();
        ChecksGrid.Children.Clear();
        foreach (var c in checks)
            ChecksGrid.Children.Add(CheckLine(c));
        ChecksTitle.Text = state.ReadyToBackUp ? "Ready to back up" : "Not ready to back up";
        BackupButton.IsEnabled = state.ReadyToBackUp;
    }

    void SetIcon(bool ok)
    {
        LastIcon.Background = new SolidColorBrush(ok ? Color.FromRgb(0xDF, 0xF6, 0xDD) : Color.FromRgb(0xFF, 0xF4, 0xCE));
        LastGlyph.Text = ok ? "" : "";
        LastGlyph.Foreground = new SolidColorBrush(ok ? Color.FromRgb(0x0F, 0x7B, 0x0F) : Color.FromRgb(0x9D, 0x5D, 0x00));
    }

    static FrameworkElement CheckLine(ReadinessCheck c)
    {
        var (glyph, brush) = c.State switch
        {
            CheckState.Ok => ("", (Brush)Application.Current.FindResource("OkBrush")),
            CheckState.Warning => ("", (Brush)Application.Current.FindResource("WarnBrush")),
            CheckState.Failed => ("", (Brush)Application.Current.FindResource("FailBrush")),
            _ => ("", (Brush)Brushes.Gray),
        };
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 16, 4) };
        sp.Children.Add(new TextBlock
        {
            FontFamily = new FontFamily("Segoe Fluent Icons"), Text = glyph, Foreground = brush,
            FontSize = 14, Margin = new Thickness(0, 2, 8, 0), VerticalAlignment = VerticalAlignment.Top,
        });
        var text = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap };
        text.Inlines.Add(c.Title);
        if (c.Detail != null && c.State != CheckState.Ok)
            text.Inlines.Add(new System.Windows.Documents.Run("\n" + c.Detail) { FontSize = 12, Foreground = Brushes.Gray });
        sp.Children.Add(text);
        sp.ToolTip = c.Detail;
        return sp;
    }

    static string When(DateTime? d)
    {
        if (d is not DateTime t) return "on an unknown date";
        if (t.Date == DateTime.Today) return $"today at {t:HH:mm}";
        if (t.Date == DateTime.Today.AddDays(-1)) return $"yesterday at {t:HH:mm}";
        return $"on {t:d MMM yyyy}";
    }

    void Backup_Click(object sender, RoutedEventArgs e) => navigate("backup");
    void Restore_Click(object sender, RoutedEventArgs e) => navigate("restore");
    void Backups_Click(object sender, RoutedEventArgs e) => navigate("backups");
}
