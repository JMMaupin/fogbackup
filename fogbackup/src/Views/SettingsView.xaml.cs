using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Services;
using Microsoft.Win32;

namespace FogBackup.Views;

// FOG servers (0.8.0: several): name, address, root authority, encrypted
// access key. The screen works on a draft, stored by Save.
public partial class SettingsView : UserControl
{
    readonly AppState state;
    Settings draft;
    ServerProfile cur;
    // Server chosen in the left bar: followed by object, its name can change here
    ServerProfile? selected;
    bool loading;

    public SettingsView(AppState state)
    {
        InitializeComponent();
        this.state = state;
        draft = state.Settings.Clone();
        cur = selected = draft.Current;
        FillProfiles();
    }

    // Server list, with the server being edited selected
    void FillProfiles()
    {
        loading = true;
        ProfileBox.ItemsSource = null;
        ProfileBox.ItemsSource = draft.Servers;
        ProfileBox.SelectedItem = cur;
        loading = false;
        LoadForm();
    }

    void LoadForm()
    {
        loading = true;
        NameBox.Text = cur.Name;
        ServerBox.Text = cur.Url;
        KeyBox.Clear();
        loading = false;
        NetCard.Visibility = Visibility.Collapsed;
        Render();
    }

    void Render()
    {
        // Built-in authority: the one embedded at build time (FogRootCa), only
        // for the build's default server
        CaText.Text = cur.RootCaBase64 != null ? $"From the server or a file: {cur.RootCaName}"
            : cur.UsesBuiltInCa ? "Built-in: FOG Server CA embedded in FogBackup"
            : "Not set: use “Get from server”";
        CaText.Foreground = cur.HasRootCa ? (TryFindResource("TextFillColorPrimaryBrush") as Brush ?? SystemColors.ControlTextBrush) : (Brush)FindResource("FailBrush");
        CaFingerprint.Text = cur.HasRootCa ? "SHA-256 " + cur.RootCaFingerprint : "";
        BuiltInCaButton.Visibility = Settings.HasEmbeddedRootCa && Settings.DefaultServer.Length > 0
                                     && ServerProfile.HostOf(cur.Url) == ServerProfile.HostOf(Settings.DefaultServer)
            ? Visibility.Visible : Visibility.Collapsed;
        BuiltInCaButton.IsEnabled = cur.RootCaBase64 != null;
        RemoveServerButton.IsEnabled = draft.Servers.Count > 1;

        var stored = cur.HasToken;
        var readable = stored && cur.ReadToken() != null;
        KeyStatus.Text = !stored ? "Not set"
            : readable ? "Stored, encrypted for this PC"
            : "Stored on another PC: it cannot be read here, enter it again";
        KeyStatus.Foreground = new SolidColorBrush(readable ? Color.FromRgb(0x0F, 0x7B, 0x0F) : Color.FromRgb(0x9D, 0x5D, 0x00));
        KeyLabel.Text = stored ? "Replace with a new access key" : "Paste the access key";
        RemoveKeyButton.IsEnabled = stored;
        PlainFileBanner.Visibility = Settings.PlainTokenExists ? Visibility.Visible : Visibility.Collapsed;
        // Key already stored: the plain-text file is only a copy to delete
        PlainText.Text = readable
            ? "Your key is already stored. A plain-text copy (fogbackup.token) is still next to FogBackup.exe: anyone can read it."
            : $"A plain-text key file (fogbackup.token) is next to FogBackup.exe. It can be imported for {cur.DisplayName}.";
        PlainButton.Content = readable ? "Delete it" : "Import and delete it";
    }

    // ------------------------------------------------------------ server list

    void Profile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading || ProfileBox.SelectedItem is not ServerProfile p || p == cur) return;
        // Key typed for the server being left: kept in the draft
        if (!KeepTypedKey())
        {
            loading = true;
            ProfileBox.SelectedItem = cur;
            loading = false;
            return;
        }
        cur = p;
        LoadForm();
        Show("", ok: true);
    }

    void AddServer_Click(object sender, RoutedEventArgs e)
    {
        if (!KeepTypedKey()) return;
        var n = 2;
        while (draft.Servers.Any(s => s.DisplayName == $"Server {n}")) n++;
        cur = new ServerProfile { Name = $"Server {n}", Url = "https://" };
        draft.Servers.Add(cur);
        FillProfiles();
        ServerBox.Focus();
        ServerBox.CaretIndex = ServerBox.Text.Length;
        Show("Enter the address, then Get from server, the access key, and Save.", ok: true);
    }

    void RemoveServer_Click(object sender, RoutedEventArgs e)
    {
        if (draft.Servers.Count < 2) return;
        if (MessageBox.Show(Window.GetWindow(this),
                $"Remove {cur.DisplayName} from this PC's settings? Nothing is changed on the server; its access key is forgotten here.",
                "Remove server", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        draft.Servers.Remove(cur);
        cur = draft.Servers[0];
        FillProfiles();
        Show("Server removed. Save to confirm.", ok: true);
    }

    void Name_Changed(object sender, TextChangedEventArgs e)
    {
        if (loading) return;
        cur.Name = NameBox.Text.Trim();
        RefreshProfileNames();
    }

    void Address_Changed(object sender, TextChangedEventArgs e)
    {
        if (loading) return;
        cur.Url = ServerBox.Text.Trim().TrimEnd('/');
        RefreshProfileNames();
        Render();
    }

    // The names shown in the list follow the typing
    void RefreshProfileNames()
    {
        // Items.Refresh does not redraw the item shown when closed: reload the list
        loading = true;
        ProfileBox.ItemsSource = null;
        ProfileBox.ItemsSource = draft.Servers;
        ProfileBox.SelectedItem = cur;
        loading = false;
    }

    // ------------------------------------------------------------ checks

    // Key typed in the field: checked, then encrypted in the draft
    bool KeepTypedKey()
    {
        var typed = KeyBox.Password.Length > 0 ? KeyBox.Password.Trim() : null;
        if (typed == null) return true;
        if (!Settings.LooksLikeToken(typed))
        {
            Show("This is not a FOG access key: it must start with fog_", ok: false);
            return false;
        }
        cur.SetToken(typed);
        KeyBox.Clear();
        return true;
    }

    // Whole draft valid: https addresses, distinct names
    bool Validate(ServerProfile p, out string error)
    {
        error = "";
        if (!p.HasServer)
            error = draft.Servers.Count > 1 ? $"{p.DisplayName}: {Settings.ServerNotSet}" : Settings.ServerNotSet;
        else if (!Uri.TryCreate(p.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0)
            error = $"{p.DisplayName}: the server address must start with https://";
        else if (draft.Servers.Count(s => s.DisplayName.Equals(p.DisplayName, StringComparison.OrdinalIgnoreCase)) > 1)
            error = $"Two servers are named {p.DisplayName}: give each a different name";
        return error.Length == 0;
    }

    void About_Click(object sender, RoutedEventArgs e) => new AboutWindow(Window.GetWindow(this)).ShowDialog();

    async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (!Validate(cur, out var err)) { Show(err, ok: false); return; }
        var typed = KeyBox.Password.Length > 0 ? KeyBox.Password.Trim() : null;
        if (typed != null && !Settings.LooksLikeToken(typed))
        {
            Show("This is not a FOG access key: it must start with fog_", ok: false);
            return;
        }
        TestButton.IsEnabled = false;
        Show("Testing…", ok: true);
        try
        {
            using var fog = Demo.On ? Demo.Client(typed ?? Demo.AccessKey, cur.Url)
                : new FogClient(new Uri(cur.Url), typed ?? cur.ReadToken(), cur.LoadRootCa());
            var version = await fog.GetServerVersionAsync();
            if (typed == null && cur.ReadToken() == null)
                Show($"Server reached (FOG {version}). No access key yet.", ok: true);
            else
            {
                var images = await fog.ListImagesAsync();
                Show($"Connected to FOG {version}. Access key accepted ({images.Count} images).", ok: true);
            }
            await ShowNetworkStartAsync(fog);
        }
        catch (Exception ex)
        {
            Show(ex.Message, ok: false);
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    // Network start of the server: filter, tasks left out, other servers seen
    // on the network (fogx status files, read without the key)
    async Task ShowNetworkStartAsync(FogClient fog)
    {
        var pxe = await fog.GetPxeStatusAsync();
        var probe = await fog.GetProxyProbeAsync();
        var lines = new List<string>();
        lines.Add(pxe == null ? "This server does not publish its network start status (fogx older than December 2026)."
            : pxe.Filter == "tasks" ? "Answers only the PCs that have a backup or restore waiting. Other PCs start normally."
            : pxe.Filter == "all" ? "Answers every PC registered in FOG (filter off)."
            : "Answers every PC (fogx older than December 2026).");
        if (pxe is { Hosts.Count: > 0 })
            lines.Add("Served now: " + string.Join(", ", pxe.Hosts.Select(h => h.Host)));
        if (pxe is { StaleTasks.Count: > 0 })
            lines.Add("Waiting for more than a day, no longer served: " + string.Join(", ", pxe.StaleTasks) + ". Cancel them or start again.");
        if (probe != null)
            lines.Add(probe.OtherProxies.Count == 0
                ? $"No other network start server seen on the network (checked {probe.Updated:HH:mm})."
                : $"Other network start servers seen: {string.Join(", ", probe.OtherProxies)} (checked {probe.Updated:HH:mm}). A PC with tasks on two servers goes to the first one that answers.");
        NetInfo.Text = string.Join("\n", lines);
        NetCard.Visibility = Visibility.Visible;
    }

    async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!KeepTypedKey()) return;
        foreach (var p in draft.Servers)
            if (!Validate(p, out var err))
            {
                cur = p;
                FillProfiles();
                Show(err, ok: false);
                return;
            }
        draft.Selected = (selected != null && draft.Servers.Contains(selected) ? selected : draft.Servers[0]).DisplayName;
        try
        {
            draft.Save();
        }
        catch (Exception ex)
        {
            Show("Could not save: " + ex.Message, ok: false);
            return;
        }
        var editing = cur.DisplayName;
        SaveButton.IsEnabled = false;
        await state.ApplySettingsAsync(draft);
        draft = state.Settings.Clone();
        cur = draft.Servers.FirstOrDefault(s => s.DisplayName == editing) ?? draft.Current;
        selected = draft.Current;
        SaveButton.IsEnabled = true;
        FillProfiles();
        Show(state.ServerError ?? "Saved.", ok: state.ServerError == null);
    }

    // ------------------------------------------------------------ authority

    // Gets the authority published by the server, then has it confirmed by its
    // fingerprint (like a first SSH connection)
    async void FetchCa_Click(object sender, RoutedEventArgs e)
    {
        if (!Uri.TryCreate(cur.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0)
        {
            Show("Enter the server address first (https://…)", ok: false);
            return;
        }
        FetchCaButton.IsEnabled = false;
        Show("Asking the server for its certificate authority…", ok: true);
        try
        {
            var ca = Demo.On ? throw new FogApiException("Demo mode: no server to ask") : await FogClient.FetchServerRootCaAsync(uri);
            var fp = Settings.Fingerprint(ca);
            var before = cur.RootCaBase64 != null || cur.UsesBuiltInCa ? cur.RootCaFingerprint : null;
            if (before == fp)
            {
                Show("The server gives the authority already saved: nothing to change.", ok: true);
                return;
            }
            var text = $"The server {uri.Host} gives this certificate authority:\n\n"
                       + $"{ca.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false)}\n"
                       + $"SHA-256 {fp}\n\n"
                       + (before != null ? $"It REPLACES the authority saved before (SHA-256 {before}). This is expected only if the FOG server was reinstalled.\n\n" : "")
                       + "Trust it if it is your server: on the FOG server, the command fogx-fingerprint shows the same fingerprint.";
            if (MessageBox.Show(Window.GetWindow(this), text, "Trust this FOG server?", MessageBoxButton.YesNo,
                    before != null ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                Show("Not trusted: nothing changed.", ok: false);
                return;
            }
            cur.SetRootCa(ca);
            Render();
            Show("Authority saved in the draft. Save to use it.", ok: true);
        }
        catch (FogApiException ex)
        {
            Show(ex.Message, ok: false);
        }
        finally
        {
            FetchCaButton.IsEnabled = true;
        }
    }

    void ChooseCa_Click(object sender, RoutedEventArgs e)
    {
        // Chrome saves FOG's authority as "ca.cert.der"
        var dlg = new OpenFileDialog
        {
            Filter = "Certificate (*.cer;*.crt;*.der;*.pem)|*.cer;*.crt;*.der;*.pem|All files (*.*)|*.*",
            Title = "FOG root certificate",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\Downloads",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            cur.SetRootCa(dlg.FileName);
            Render();
            Show("Certificate loaded. Save to use it.", ok: true);
        }
        catch (Exception ex)
        {
            Show("Not a certificate: " + ex.Message, ok: false);
        }
    }

    void BuiltInCa_Click(object sender, RoutedEventArgs e)
    {
        cur.ResetRootCa();
        Render();
    }

    void RemoveKey_Click(object sender, RoutedEventArgs e)
    {
        cur.ClearToken();
        Render();
        Show("Key removed. Save to confirm.", ok: true);
    }

    async void ImportPlain_Click(object sender, RoutedEventArgs e)
    {
        // Key already stored and readable: only the plain-text copy is deleted
        if (cur.ReadToken() != null)
        {
            try
            {
                System.IO.File.Delete(Settings.PlainTokenPath);
                Render();
                Show("The plain-text copy was deleted.", ok: true);
            }
            catch (Exception ex)
            {
                Show("Could not delete the file: " + ex.Message, ok: false);
            }
            return;
        }
        try
        {
            if (!draft.ImportPlainToken(cur))
            {
                Show("The file does not contain a FOG access key (fog_…).", ok: false);
                return;
            }
            var editing = cur.DisplayName;
            await state.ApplySettingsAsync(draft);
            draft = state.Settings.Clone();
            cur = draft.Servers.FirstOrDefault(s => s.DisplayName == editing) ?? draft.Current;
            selected = draft.Current;
            FillProfiles();
            Show("Key imported and encrypted; the plain-text file was deleted.", ok: true);
        }
        catch (Exception ex)
        {
            Show("Import failed: " + ex.Message, ok: false);
        }
    }

    void Show(string text, bool ok)
    {
        TestResult.Text = text;
        TestResult.Foreground = ok ? (Brush)FindResource("OkBrush") : (Brush)FindResource("FailBrush");
    }
}
