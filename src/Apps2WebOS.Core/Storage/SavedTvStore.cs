using System.Text.Json;
using Apps2WebOS.Core.Catalog;
using Apps2WebOS.Core.Models;

namespace Apps2WebOS.Core.Storage;

public sealed class SavedTvStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _devicesPath;
    private readonly string _sourcesPath;
    private readonly string _reposPath;

    public SavedTvStore(string appDataDirectory)
    {
        Directory.CreateDirectory(appDataDirectory);
        _devicesPath = Path.Combine(appDataDirectory, "webos-tvs.json");
        _sourcesPath = Path.Combine(appDataDirectory, "custom-sources.json");
        _reposPath = Path.Combine(appDataDirectory, "homebrew-repos.json");
    }

    public async Task<List<HomebrewRepoSource>> LoadHomebrewReposAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_reposPath)) return WebOsCatalogService.DefaultHomebrewRepos();
        var json = await File.ReadAllTextAsync(_reposPath, ct).ConfigureAwait(false);
        var loaded = JsonSerializer.Deserialize<List<HomebrewRepoSource>>(json);
        return loaded is { Count: > 0 } ? loaded : WebOsCatalogService.DefaultHomebrewRepos();
    }

    public async Task SaveHomebrewReposAsync(IEnumerable<HomebrewRepoSource> repos, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(repos.ToList(), JsonOpts);
        await File.WriteAllTextAsync(_reposPath, json, ct).ConfigureAwait(false);
    }

    public async Task<List<WebOsDevice>> LoadDevicesAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_devicesPath)) return [];
        var json = await File.ReadAllTextAsync(_devicesPath, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<List<WebOsDevice>>(json) ?? [];
    }

    public async Task SaveDevicesAsync(IEnumerable<WebOsDevice> devices, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(devices.ToList(), JsonOpts);
        await File.WriteAllTextAsync(_devicesPath, json, ct).ConfigureAwait(false);
    }

    public async Task<List<UserGitHubSource>> LoadCustomSourcesAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_sourcesPath)) return DefaultCustomSources();
        var json = await File.ReadAllTextAsync(_sourcesPath, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<List<UserGitHubSource>>(json) ?? DefaultCustomSources();
    }

    public async Task SaveCustomSourcesAsync(IEnumerable<UserGitHubSource> sources, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(sources.ToList(), JsonOpts);
        await File.WriteAllTextAsync(_sourcesPath, json, ct).ConfigureAwait(false);
    }

    public static string ExportTvProfileJson(WebOsDevice device, IEnumerable<InstalledApp> installedApps)
    {
        var profile = new
        {
            schemaVersion = 1,
            exportedUtc = DateTimeOffset.UtcNow,
            tv = new
            {
                device.Name,
                device.IpAddress,
                device.ModelName,
                device.WebOsVersion,
                device.ConnectionMode,
                device.SshPort,
                device.Username
            },
            apps = installedApps.Select(a => new { a.Id, a.Title, a.Version, a.Type }).ToList()
        };
        return JsonSerializer.Serialize(profile, JsonOpts);
    }

    private static List<UserGitHubSource> DefaultCustomSources() =>
    [
        new UserGitHubSource { DisplayName = "Jellyfin webOS", OwnerRepo = "jellyfin/jellyfin-webos", Category = "Media" },
        new UserGitHubSource { DisplayName = "YouTube AdFree webOS", OwnerRepo = "webosbrew/youtube-webos", Category = "Streaming" },
        new UserGitHubSource { DisplayName = "Moonlight TV", OwnerRepo = "mariotaku/moonlight-tv", Category = "Gaming" }
    ];
}
