using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FogBackup.Services;
using Microsoft.Win32;

namespace FogBackup.Views;

// Connection to the FOG server: address, root authority, access key (encrypted).
public partial class SettingsView : UserControl
{
    readonly AppState state;
    Settings draft;

    public SettingsView(AppState state)
    {
        InitializeComponent();
        this.state = state;
        draft = state.Settings.Clone();
        ServerBox.Text = draft.Server;
        Render();
    }

    void Render()
    {
        // Built-in authority: the one embedded at build time (FogRootCa), if any
        CaText.Text = draft.RootCaBase64 != null ? $"From file: {draft.RootCaName}"
            : Settings.HasEmbeddedRootCa ? "Built-in: FOG Server CA embedded in FogBackup"
            : "Not set: choose the FOG root certificate (ca.cert.der)";
        BuiltInCaButton.IsEnabled = draft.RootCaBase64 != null && Settings.HasEmbeddedRootCa;

        var stored = draft.HasToken;
        var readable = stored && draft.ReadToken() != null;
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
            : "A plain-text key file (fogbackup.token) is next to FogBackup.exe.";
        PlainButton.Content = readable ? "Delete it" : "Import and delete it";
    }

    // Settings being entered, with the typed key if there is one
    bool ReadForm(out string? typedKey)
    {
        typedKey = KeyBox.Password.Length > 0 ? KeyBox.Password.Trim() : null;
        if (ServerBox.Text.Trim().Length == 0)
        {
            Show(Settings.ServerNotSet, ok: false);
            return false;
        }
        if (!Uri.TryCreate(ServerBox.Text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            Show("The server address must start with https://", ok: false);
            return false;
        }
        if (typedKey != null && !Settings.LooksLikeToken(typedKey))
        {
            Show("This is not a FOG access key: it must start with fog_", ok: false);
            return false;
        }
        draft.Server = uri.ToString().TrimEnd('/');
        return true;
    }

    async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (!ReadForm(out var typed)) return;
        TestButton.IsEnabled = false;
        Show("Testing…", ok: true);
        try
        {
            // No root authority (neither embedded nor chosen): nothing to test against
            if (!draft.HasRootCa) throw new InvalidOperationException(Settings.RootCaNotSet);
            using var fog = Demo.On ? Demo.Client(typed ?? Demo.AccessKey)
                : new FogClient(new Uri(draft.Server), typed ?? draft.ReadToken(), draft.LoadRootCa());
            var version = await fog.GetServerVersionAsync();
            if (typed == null && draft.ReadToken() == null)
                Show($"Server reached (FOG {version}). No access key yet.", ok: true);
            else
            {
                var images = await fog.ListImagesAsync();
                Show($"Connected to FOG {version}. Access key accepted ({images.Count} images).", ok: true);
            }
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

    async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!ReadForm(out var typed)) return;
        if (typed != null) draft.SetToken(typed);
        KeyBox.Clear();
        try
        {
            draft.Save();
        }
        catch (Exception ex)
        {
            Show("Could not save: " + ex.Message, ok: false);
            return;
        }
        SaveButton.IsEnabled = false;
        await state.ApplySettingsAsync(draft);
        draft = state.Settings.Clone();
        SaveButton.IsEnabled = true;
        Render();
        Show(state.ServerError ?? "Saved.", ok: state.ServerError == null);
    }

    void ChooseCa_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Certificate (*.cer;*.crt;*.der;*.pem)|*.cer;*.crt;*.der;*.pem", Title = "FOG root certificate" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            draft.SetRootCa(dlg.FileName);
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
        draft.ResetRootCa();
        Render();
    }

    void RemoveKey_Click(object sender, RoutedEventArgs e)
    {
        draft.ClearToken();
        Render();
        Show("Key removed. Save to confirm.", ok: true);
    }

    async void ImportPlain_Click(object sender, RoutedEventArgs e)
    {
        // Key already stored and readable: only the plain-text copy is deleted
        if (draft.ReadToken() != null)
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
            if (!draft.ImportPlainToken())
            {
                Show("The file does not contain a FOG access key (fog_…).", ok: false);
                return;
            }
            await state.ApplySettingsAsync(draft);
            draft = state.Settings.Clone();
            Render();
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
