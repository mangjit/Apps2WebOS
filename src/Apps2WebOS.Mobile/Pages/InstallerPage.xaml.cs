using Apps2WebOS.Core.Catalog;
using Apps2WebOS.Core.Interfaces;
using Apps2WebOS.Core.Models;
using Apps2WebOS.Core.Packaging;
using Apps2WebOS.Mobile.Services;

namespace Apps2WebOS.Mobile.Pages;

public partial class InstallerPage : ContentPage
{
    private readonly MobileSessionState _session;
    private readonly WebOsCatalogService _catalog;
    private readonly PackageInstallCoordinator _installer;
    private readonly IWebOsDeviceEngine _engine;

    private List<AppCatalogEntry> _allEntries = [];
    private bool _isBusy;
    private bool _initialized;

    public InstallerPage(
        MobileSessionState session,
        WebOsCatalogService catalog,
        PackageInstallCoordinator installer,
        IWebOsDeviceEngine engine)
    {
        InitializeComponent();
        _session = session;
        _catalog = catalog;
        _installer = installer;
        _engine = engine;
        CategoryPicker.SelectedIndex = 0;
        NoRootOnlySwitch.IsToggled = true;
        _initialized = true;
        _session.StateChanged += () => MainThread.BeginInvokeOnMainThread(RefreshTvCard);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        try
        {
            await _session.EnsureLoadedAsync();
            RefreshTvCard();

            if (_allEntries.Count == 0)
                await LoadCatalogAsync();
        }
        catch (Exception ex)
        {
            EmptyCatalogLabel.Text = $"Startup error: {ex.Message}";
        }
    }

    private void RefreshTvCard()
    {
        if (!_initialized) return;

        var tv = _session.ActiveDevice;
        if (tv is null)
        {
            TvNameLabel.Text = "No LG TV Selected";
            TvDetailLabel.Text = "Open TV Setup tab to discover & pair your LG webOS TV";
            RenewDevModeButton.IsVisible = false;
        }
        else
        {
            TvNameLabel.Text = tv.Name;
            TvDetailLabel.Text = tv.DisplaySubtitle;
            RenewDevModeButton.IsVisible = tv.ConnectionMode == WebOsConnectionMode.DevMode;
            if (tv.ConnectionMode == WebOsConnectionMode.RootSsh)
                NoRootOnlySwitch.IsToggled = false;
        }
    }

    private async Task LoadCatalogAsync()
    {
        try
        {
            EmptyCatalogLabel.Text = "Loading webOS Homebrew & Awesome webOS catalogs...";
            var list = await _catalog.LoadCatalogAsync(
                _session.HomebrewRepos,
                _session.CustomSources,
                _session.CachedInstalledApps);
            _allEntries = list.ToList();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            EmptyCatalogLabel.Text = $"Failed to load catalog: {ex.Message}";
        }
    }

    private void ApplyFilter()
    {
        if (!_initialized || CatalogCollection is null || EmptyCatalogLabel is null)
            return;

        var query = SearchInput.Text?.Trim() ?? string.Empty;
        var selectedCategory = CategoryPicker.SelectedItem as string;
        var noRootOnly = NoRootOnlySwitch.IsToggled;

        IEnumerable<AppCatalogEntry> filtered = _allEntries;

        if (noRootOnly)
            filtered = filtered.Where(e => !e.RootRequired);

        if (!string.IsNullOrWhiteSpace(selectedCategory) && selectedCategory != "All Categories")
            filtered = filtered.Where(e => string.Equals(e.Category, selectedCategory, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(e =>
                e.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (e.Variant?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        var items = filtered.ToList();
        CatalogCollection.ItemsSource = items;
        if (items.Count == 0 && _allEntries.Count > 0)
            EmptyCatalogLabel.Text = "No matching webOS apps found. Try clearing search or toggling No-Root.";
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnFilterChanged(object? sender, EventArgs e) => ApplyFilter();

    private void OnNoRootToggled(object? sender, ToggledEventArgs e) => ApplyFilter();

    private async void OnRefreshCatalogClicked(object? sender, EventArgs e) => await LoadCatalogAsync();

    private async void OnInstallCatalogAppClicked(object? sender, EventArgs e)
    {
        if (_isBusy) return;
        if (sender is not Button { CommandParameter: AppCatalogEntry entry }) return;

        var tv = _session.ActiveDevice;
        if (tv is null || !tv.HasSshCredentials)
        {
            await DisplayAlertAsync("TV Not Ready", "Please discover and pair your LG webOS TV in the TV Setup tab first.", "OK");
            return;
        }

        var warnings = WebOsInstallGuards.Evaluate(entry, tv, _session.CachedInstalledApps);
        foreach (var warn in warnings)
        {
            if (!string.IsNullOrWhiteSpace(warn.ConflictingAppIdToUninstall))
            {
                var action = await DisplayAlertAsync(
                    warn.Title,
                    warn.Message,
                    "Uninstall & Install",
                    "Cancel");
                if (!action) return;

                var rmResult = await _engine.UninstallAppAsync(tv, warn.ConflictingAppIdToUninstall);
                if (!rmResult.Succeeded)
                {
                    await DisplayAlertAsync("Conflict Uninstall Failed", rmResult.Message, "OK");
                    return;
                }
            }
            else
            {
                var proceed = await DisplayAlertAsync(warn.Title, warn.Message, "Continue", "Cancel");
                if (!proceed) return;
            }
        }

        await RunInstallWithProgressAsync(progress =>
            _installer.InstallCatalogEntryAsync(tv, entry, _session.DefaultPatchOptions, progress));
    }

    private async void OnInstallLocalIpkClicked(object? sender, EventArgs e)
    {
        if (_isBusy) return;

        var tv = _session.ActiveDevice;
        if (tv is null || !tv.HasSshCredentials)
        {
            await DisplayAlertAsync("TV Not Ready", "Please pair your LG webOS TV in the TV Setup tab first.", "OK");
            return;
        }

        try
        {
            var pick = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Select a webOS .ipk package"
            });

            if (pick is null) return;

            var localCopy = Path.Combine(FileSystem.CacheDirectory, $"picked_{Guid.NewGuid():N}.ipk");
            await using (var src = await pick.OpenReadAsync())
            await using (var dst = File.Create(localCopy))
                await src.CopyToAsync(dst);

            try
            {
                await RunInstallWithProgressAsync(progress =>
                    _installer.InstallLocalIpkAsync(tv, localCopy, _session.DefaultPatchOptions, progress));
            }
            finally
            {
                try { File.Delete(localCopy); } catch { }
            }
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("File Picker Error", ex.Message, "OK");
        }
    }

    private async void OnRenewDevModeClicked(object? sender, EventArgs e)
    {
        var tv = _session.ActiveDevice;
        if (tv is null) return;

        try
        {
            RenewDevModeButton.IsEnabled = false;
            var status = await _engine.RenewDevModeSessionAsync(tv);
            if (!string.IsNullOrWhiteSpace(status.ErrorMessage))
            {
                await DisplayAlertAsync("Renewal Notice", status.ErrorMessage, "OK");
            }
            else
            {
                var rem = status.RemainingTime is { } ts ? $" Remaining: {(int)ts.TotalHours}h {ts.Minutes}m." : string.Empty;
                await DisplayAlertAsync("Dev Mode Renewed", $"Successfully reset LG Developer Mode timer!{rem}", "OK");
            }
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Renewal Failed", ex.Message, "OK");
        }
        finally
        {
            RenewDevModeButton.IsEnabled = true;
        }
    }

    private async Task RunInstallWithProgressAsync(Func<IProgress<InstallProgress>, Task<InstallResult>> action)
    {
        _isBusy = true;
        ProgressCard.IsVisible = true;
        InstallProgressBar.Progress = 0;
        ProgressLabel.Text = "Preparing installation...";

        var progress = new Progress<InstallProgress>(p =>
        {
            ProgressLabel.Text = p.Message;
            InstallProgressBar.Progress = Math.Clamp(p.Percent / 100.0, 0, 1);
        });

        try
        {
            var result = await action(progress);
            if (result.Succeeded)
            {
                await DisplayAlertAsync("Installed", $"{result.AppId} installed on {_session.ActiveDevice?.Name}.", "OK");
            }
            else
            {
                await DisplayAlertAsync("Install Failed", result.Message, "OK");
            }
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Install Error", ex.Message, "OK");
        }
        finally
        {
            _isBusy = false;
            ProgressCard.IsVisible = false;
        }
    }
}
