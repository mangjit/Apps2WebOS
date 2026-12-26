using Apps2WebOS.Core.Interfaces;
using Apps2WebOS.Core.Models;
using Apps2WebOS.Core.Storage;

namespace Apps2WebOS.Mobile.Services;

public sealed class PreferencesRemoteCredentialStore : IRemoteCredentialStore
{
    private static string KeyFor(string tvIp) => $"ssap_client_key_{tvIp.Trim()}";

    public Task<string?> GetClientKeyAsync(string tvIp, CancellationToken ct = default)
    {
        var val = Preferences.Default.Get<string?>(KeyFor(tvIp), null);
        return Task.FromResult(val);
    }

    public Task SaveClientKeyAsync(string tvIp, string clientKey, CancellationToken ct = default)
    {
        Preferences.Default.Set(KeyFor(tvIp), clientKey);
        return Task.CompletedTask;
    }
}

public sealed class MobileSessionState
{
    private readonly SavedTvStore _store;
    private bool _loaded;

    public List<WebOsDevice> SavedDevices { get; } = [];
    public List<HomebrewRepoSource> HomebrewRepos { get; } = [];
    public List<UserGitHubSource> CustomSources { get; } = [];
    public List<InstalledApp> CachedInstalledApps { get; } = [];
    public PackagePatchOptions DefaultPatchOptions { get; } = new();
    public WebOsDevice? ActiveDevice { get; private set; }

    public event Action? StateChanged;

    public MobileSessionState(SavedTvStore store)
    {
        _store = store;
    }

    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        if (_loaded) return;

        var devices = await _store.LoadDevicesAsync(ct);
        SavedDevices.Clear();
        SavedDevices.AddRange(devices);

        var repos = await _store.LoadHomebrewReposAsync(ct);
        HomebrewRepos.Clear();
        HomebrewRepos.AddRange(repos);

        var sources = await _store.LoadCustomSourcesAsync(ct);
        CustomSources.Clear();
        CustomSources.AddRange(sources);

        var activeId = Preferences.Default.Get<string?>("active_tv_id", null);
        ActiveDevice = SavedDevices.FirstOrDefault(d => d.Id == activeId) ?? SavedDevices.FirstOrDefault();
        _loaded = true;
        StateChanged?.Invoke();
    }

    public async Task UpsertAndSelectDeviceAsync(WebOsDevice device, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct);
        var idx = SavedDevices.FindIndex(d =>
            d.Id == device.Id ||
            string.Equals(d.IpAddress, device.IpAddress, StringComparison.OrdinalIgnoreCase));

        if (idx >= 0)
            SavedDevices[idx] = device;
        else
            SavedDevices.Add(device);

        ActiveDevice = device;
        Preferences.Default.Set("active_tv_id", device.Id);
        await _store.SaveDevicesAsync(SavedDevices, ct);
        StateChanged?.Invoke();
    }

    public async Task SelectDeviceAsync(WebOsDevice device, CancellationToken ct = default)
    {
        ActiveDevice = device;
        Preferences.Default.Set("active_tv_id", device.Id);
        StateChanged?.Invoke();
        await Task.CompletedTask;
    }

    public async Task RemoveDeviceAsync(WebOsDevice device, CancellationToken ct = default)
    {
        SavedDevices.RemoveAll(d => d.Id == device.Id);
        if (ActiveDevice?.Id == device.Id)
            ActiveDevice = SavedDevices.FirstOrDefault();

        await _store.SaveDevicesAsync(SavedDevices, ct);
        StateChanged?.Invoke();
    }

    public async Task AddHomebrewRepoAsync(HomebrewRepoSource repo, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct);
        HomebrewRepos.Add(repo);
        await _store.SaveHomebrewReposAsync(HomebrewRepos, ct);
        StateChanged?.Invoke();
    }

    public async Task AddCustomSourceAsync(UserGitHubSource source, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct);
        CustomSources.Add(source);
        await _store.SaveCustomSourcesAsync(CustomSources, ct);
        StateChanged?.Invoke();
    }

    public void UpdateInstalledCache(IEnumerable<InstalledApp> apps)
    {
        CachedInstalledApps.Clear();
        CachedInstalledApps.AddRange(apps);
        StateChanged?.Invoke();
    }
}
