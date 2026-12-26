using Apps2WebOS.Core;
using Apps2WebOS.Core.Interfaces;
using Apps2WebOS.Core.Models;
using Apps2WebOS.Core.Transport;
using Apps2WebOS.Mobile.Services;

namespace Apps2WebOS.Mobile.Pages;

public partial class TvSetupPage : ContentPage
{
    private readonly MobileSessionState _session;
    private readonly INetworkDiscoveryService _discovery;
    private readonly WebOsKeyFetcher _keyFetcher;
    private readonly IWebOsDeviceEngine _engine;

    public TvSetupPage(
        MobileSessionState session,
        INetworkDiscoveryService discovery,
        WebOsKeyFetcher keyFetcher,
        IWebOsDeviceEngine engine)
    {
        InitializeComponent();
        _session = session;
        _discovery = discovery;
        _keyFetcher = keyFetcher;
        _engine = engine;
        ModePicker.SelectedIndex = 0;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _session.EnsureLoadedAsync();

        var tv = _session.ActiveDevice;
        if (tv is not null && string.IsNullOrWhiteSpace(IpEntry.Text))
        {
            TvNameEntry.Text = tv.Name;
            IpEntry.Text = tv.IpAddress;
            ModePicker.SelectedIndex = tv.ConnectionMode == WebOsConnectionMode.RootSsh ? 1 : 0;
            PassphraseEntry.Text = tv.Passphrase;
        }
    }

    private void OnModeChanged(object? sender, EventArgs e)
    {
        if (PassphraseEntry is null || RootPasswordEntry is null || PairButton is null) return;
        var isRoot = ModePicker.SelectedIndex == 1;
        PassphraseEntry.IsVisible = !isRoot;
        RootPasswordEntry.IsVisible = isRoot;
        PairButton.Text = isRoot ? "Test Root SSH & Save TV" : "Fetch Key & Connect TV";
    }

    private async void OnScanClicked(object? sender, EventArgs e)
    {
        try
        {
            ScanButton.IsEnabled = false;
            var statusProgress = new Progress<string>(msg => ScanStatusLabel.Text = msg);
            var found = await _discovery.DiscoverAsync(TimeSpan.FromSeconds(4), statusProgress);
            DiscoveredCollection.ItemsSource = found;
            if (found.Count == 0)
                ScanStatusLabel.Text = "No LG TVs replied to SSDP. You can still enter your TV's IP address manually below.";
        }
        catch (Exception ex)
        {
            ScanStatusLabel.Text = $"Scan error: {ex.Message}";
        }
        finally
        {
            ScanButton.IsEnabled = true;
        }
    }

    private void OnDiscoveredSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not DiscoveredWebOsTv tv) return;
        TvNameEntry.Text = tv.FriendlyName;
        IpEntry.Text = tv.IpAddress;
        ModePicker.SelectedIndex = tv.RootSshOpen && !tv.DevModeSshOpen ? 1 : 0;
    }

    private async void OnPairAndSaveClicked(object? sender, EventArgs e)
    {
        var ip = IpEntry.Text?.Trim();
        if (string.IsNullOrWhiteSpace(ip))
        {
            await DisplayAlertAsync("Missing IP", "Enter your LG TV's IP address.", "OK");
            return;
        }

        var isRoot = ModePicker.SelectedIndex == 1;
        PairButton.IsEnabled = false;

        try
        {
            var device = new WebOsDevice
            {
                Name = string.IsNullOrWhiteSpace(TvNameEntry.Text) ? $"LG webOS TV ({ip})" : TvNameEntry.Text.Trim(),
                IpAddress = ip,
                ConnectionMode = isRoot ? WebOsConnectionMode.RootSsh : WebOsConnectionMode.DevMode,
                SshPort = isRoot ? WebOsConstants.Ports.RootSsh : WebOsConstants.Ports.DevModeSsh,
                Username = isRoot ? WebOsConstants.Users.Root : WebOsConstants.Users.DevMode
            };

            if (!isRoot)
            {
                var passphrase = PassphraseEntry.Text?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(passphrase))
                {
                    await DisplayAlertAsync("Missing Passphrase", "Enter the 6-character passphrase shown in the LG Developer Mode app.", "OK");
                    return;
                }

                device.Passphrase = passphrase;
                device.PrivateKeyPem = await _keyFetcher.FetchAndValidateDevModeKeyAsync(ip, passphrase);
            }
            else
            {
                device.Password = RootPasswordEntry.Text ?? string.Empty;
            }

            var ok = await _engine.TestConnectionAsync(device);
            if (!ok)
            {
                await DisplayAlertAsync("Connection Failed", "SSH handshake succeeded but test command failed.", "OK");
                return;
            }

            try
            {
                var info = await _engine.GetSystemInfoAsync(device);
                device.ModelName = info.ModelName;
                device.WebOsVersion = info.SdkVersion;
                device.FirmwareVersion = info.FirmwareVersion;
            }
            catch { }

            device.LastConnectedUtc = DateTimeOffset.UtcNow;
            await _session.UpsertAndSelectDeviceAsync(device);

            await DisplayAlertAsync(
                "TV Connected",
                $"Paired with {device.Name} ({device.ModelName ?? device.IpAddress}) via {(isRoot ? "Root SSH" : "LG Developer Mode")}.",
                "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Pairing Failed", ex.Message, "OK");
        }
        finally
        {
            PairButton.IsEnabled = true;
        }
    }

    private async void OnSavePatchOptionsClicked(object? sender, EventArgs e)
    {
        _session.DefaultPatchOptions.OverrideTitle = string.IsNullOrWhiteSpace(OverrideTitleEntry.Text) ? null : OverrideTitleEntry.Text.Trim();
        _session.DefaultPatchOptions.OverrideAppId = string.IsNullOrWhiteSpace(OverrideIdEntry.Text) ? null : OverrideIdEntry.Text.Trim();
        _session.DefaultPatchOptions.CustomCss = string.IsNullOrWhiteSpace(CustomCssEditor.Text) ? null : CustomCssEditor.Text;
        await DisplayAlertAsync("Saved", "Patch options will be applied to future .ipk installations.", "OK");
    }

    private async void OnAddRepoClicked(object? sender, EventArgs e)
    {
        var url = RepoUrlEntry.Text?.Trim();
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            await DisplayAlertAsync("Invalid URL", "Enter a valid Homebrew repo URL (e.g. https://.../apps.json).", "OK");
            return;
        }

        await _session.AddHomebrewRepoAsync(new HomebrewRepoSource
        {
            Name = string.IsNullOrWhiteSpace(RepoNameEntry.Text) ? new Uri(url).Host : RepoNameEntry.Text.Trim(),
            Url = url,
            Enabled = true
        });

        RepoNameEntry.Text = string.Empty;
        RepoUrlEntry.Text = string.Empty;
        await DisplayAlertAsync("Repo Added", "Tap Refresh on the Catalog tab to load apps from this repository.", "OK");
    }

    private async void OnAddSourceClicked(object? sender, EventArgs e)
    {
        var repo = SourceRepoEntry.Text?.Trim();
        if (string.IsNullOrWhiteSpace(repo) || !repo.Contains('/'))
        {
            await DisplayAlertAsync("Invalid Repo", "Enter a GitHub repository in 'owner/repo' format.", "OK");
            return;
        }

        await _session.AddCustomSourceAsync(new UserGitHubSource
        {
            DisplayName = string.IsNullOrWhiteSpace(SourceNameEntry.Text) ? repo : SourceNameEntry.Text.Trim(),
            OwnerRepo = repo
        });

        SourceNameEntry.Text = string.Empty;
        SourceRepoEntry.Text = string.Empty;
        await DisplayAlertAsync("Source Added", $"Added {repo}. Tap Refresh on the Catalog tab to load its .ipk releases.", "OK");
    }
}
