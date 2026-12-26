using Apps2WebOS.Core.Interfaces;
using Apps2WebOS.Core.Models;
using Apps2WebOS.Core.Storage;
using Apps2WebOS.Mobile.Services;

namespace Apps2WebOS.Mobile.Pages;

public partial class InstalledAppsPage : ContentPage
{
    private readonly MobileSessionState _session;
    private readonly IWebOsDeviceEngine _engine;

    public InstalledAppsPage(MobileSessionState session, IWebOsDeviceEngine engine)
    {
        InitializeComponent();
        _session = session;
        _engine = engine;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _session.EnsureLoadedAsync();
        if (_session.CachedInstalledApps.Count > 0)
            InstalledCollection.ItemsSource = _session.CachedInstalledApps.ToList();
    }

    private async void OnRefreshClicked(object? sender, EventArgs e)
    {
        var tv = _session.ActiveDevice;
        if (tv is null || !tv.HasSshCredentials)
        {
            await DisplayAlertAsync("TV Not Ready", "Pair your LG TV in the TV Setup tab first.", "OK");
            return;
        }

        try
        {
            RefreshButton.IsEnabled = false;
            EmptyLabel.Text = $"Querying apps on {tv.Name}...";
            var apps = await _engine.ListAppsAsync(tv);
            _session.UpdateInstalledCache(apps);
            InstalledCollection.ItemsSource = apps;
            if (apps.Count == 0)
                EmptyLabel.Text = "No apps returned from Luna applicationManager.";
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Query Failed", ex.Message, "OK");
        }
        finally
        {
            RefreshButton.IsEnabled = true;
        }
    }

    private async void OnLaunchClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: InstalledApp app } || _session.ActiveDevice is null) return;
        try
        {
            var ok = await _engine.LaunchAppAsync(_session.ActiveDevice, app.Id);
            if (!ok)
                await DisplayAlertAsync("Launch", $"TV did not confirm launch for {app.Id}.", "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Launch Error", ex.Message, "OK");
        }
    }

    private async void OnRemoveClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: InstalledApp app } || _session.ActiveDevice is null) return;

        var confirm = await DisplayAlertAsync("Uninstall App", $"Remove {app.Title} ({app.Id}) from TV?", "Uninstall", "Cancel");
        if (!confirm) return;

        try
        {
            var result = await _engine.UninstallAppAsync(_session.ActiveDevice, app.Id);
            if (result.Succeeded)
            {
                var updated = _session.CachedInstalledApps.Where(a => a.Id != app.Id).ToList();
                _session.UpdateInstalledCache(updated);
                InstalledCollection.ItemsSource = updated;
            }
            else
            {
                await DisplayAlertAsync("Uninstall Failed", result.Message, "OK");
            }
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Uninstall Error", ex.Message, "OK");
        }
    }

    private async void OnExportBackupClicked(object? sender, EventArgs e)
    {
        var tv = _session.ActiveDevice;
        if (tv is null)
        {
            await DisplayAlertAsync("No TV", "Select a TV first.", "OK");
            return;
        }

        var json = SavedTvStore.ExportTvProfileJson(tv, _session.CachedInstalledApps);
        var fileName = $"a2w-tv-{tv.IpAddress}-{DateTime.Now:yyyyMMdd-HHmmss}.a2wtv";
        var path = Path.Combine(FileSystem.CacheDirectory, fileName);
        await File.WriteAllTextAsync(path, json);

        await Share.Default.RequestAsync(new ShareFileRequest
        {
            Title = "Export Apps2WebOS TV Profile",
            File = new ShareFile(path)
        });
    }
}
