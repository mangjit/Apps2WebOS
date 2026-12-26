using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Apps2WebOS.Core.Models;

namespace Apps2WebOS.Core.Catalog;

public sealed class WebOsCatalogService
{
    private readonly HttpClient _http;
    private readonly string? _cacheDir;

    public WebOsCatalogService(HttpClient? http = null, string? cacheDirectory = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(WebOsConstants.Defaults.HttpTimeoutSeconds) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(WebOsConstants.Defaults.UserAgent);

        if (!string.IsNullOrWhiteSpace(cacheDirectory))
        {
            Directory.CreateDirectory(cacheDirectory);
            _cacheDir = cacheDirectory;
        }
    }

    public async Task<IReadOnlyList<AppCatalogEntry>> LoadCatalogAsync(
        IEnumerable<HomebrewRepoSource>? homebrewRepos = null,
        IEnumerable<UserGitHubSource>? customGitHubSources = null,
        IReadOnlyList<InstalledApp>? installedApps = null,
        CancellationToken ct = default)
    {
        var repos = (homebrewRepos ?? DefaultHomebrewRepos()).Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Url)).ToList();
        var entries = new List<AppCatalogEntry>();

        var repoTasks = repos.Select(r => FetchHomebrewRepoSafeAsync(r, ct)).ToList();
        var repoResults = await Task.WhenAll(repoTasks).ConfigureAwait(false);
        foreach (var batch in repoResults)
            entries.AddRange(batch);

        if (customGitHubSources is not null)
        {
            foreach (var src in customGitHubSources)
            {
                try
                {
                    var ghEntries = await FetchGitHubIpkReleasesAsync(src, ct).ConfigureAwait(false);
                    entries.AddRange(ghEntries);
                }
                catch
                {
                    // Individual custom source failures should not break the catalog
                }
            }
        }

        // Deduplicate by (Id + DownloadUrl) while preserving multi-variant packages (e.g. Nuvio 4K/8K vs Full HD)
        var deduped = entries
            .GroupBy(e => $"{e.Id}|{e.DownloadUrl}", StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        if (installedApps is not null && installedApps.Count > 0)
        {
            var installedMap = installedApps
                .GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Version, StringComparer.OrdinalIgnoreCase);

            foreach (var entry in deduped)
            {
                if (installedMap.TryGetValue(entry.Id, out var ver))
                    entry.InstalledVersion = ver;
            }
        }

        return deduped
            .OrderByDescending(e => e.HasUpdate)
            .ThenBy(e => e.RootRequirement)
            .ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static List<HomebrewRepoSource> DefaultHomebrewRepos() =>
    [
        new HomebrewRepoSource
        {
            Id = "webosbrew-official",
            Name = "webOS Homebrew Repo",
            Url = WebOsConstants.Endpoints.WebOsBrewRepoUrl,
            Enabled = true
        },
        new HomebrewRepoSource
        {
            Id = "awesome-webos",
            Name = "Awesome webOS Catalog",
            Url = WebOsConstants.Endpoints.AwesomeWebOsRepoUrl,
            Enabled = true
        }
    ];

    public static IReadOnlyList<AppCatalogEntry> ParseWebOsBrewJson(string json, string providerName = "webOS Homebrew Repo")
    {
        var repo = JsonSerializer.Deserialize<WebOsBrewRepositoryResponse>(json);
        if (repo?.Packages is null) return [];

        var list = new List<AppCatalogEntry>();
        foreach (var pkg in repo.Packages)
        {
            var m = pkg.Manifest;
            var ipkUrl = m?.IpkUrl;
            if (string.IsNullOrWhiteSpace(ipkUrl)) continue;

            var id = !string.IsNullOrWhiteSpace(pkg.Id) ? pkg.Id : (m?.Id ?? string.Empty);
            // Prefer outer package title because multi-variant entries put the variant in outer title (e.g. "Nuvio (4K/8K)")
            var title = !string.IsNullOrWhiteSpace(pkg.Title) ? pkg.Title : (m?.Title ?? id);
            var desc = !string.IsNullOrWhiteSpace(pkg.ShortDescription)
                ? pkg.ShortDescription
                : (m?.AppDescription ?? string.Empty);

            var category = !string.IsNullOrWhiteSpace(pkg.Category)
                ? NormalizeCategory(pkg.Category)
                : InferCategory(id, title, desc);

            list.Add(new AppCatalogEntry
            {
                Id = id,
                Title = title,
                Variant = pkg.Variant,
                Version = m?.Version ?? string.Empty,
                Description = desc,
                Category = category,
                Type = m?.Type ?? "web",
                IconUrl = pkg.IconUri ?? m?.IconUri,
                SourceUrl = m?.SourceUrl,
                DownloadUrl = ipkUrl,
                ExpectedSha256 = m?.IpkHash?.Sha256,
                PackageSizeBytes = m?.IpkSize,
                RootRequirement = m?.GetRootRequirement() ?? RootRequirement.None,
                ProviderName = providerName
            });
        }

        return list;
    }

    private async Task<IReadOnlyList<AppCatalogEntry>> FetchHomebrewRepoSafeAsync(HomebrewRepoSource repo, CancellationToken ct)
    {
        var cachePath = _cacheDir is not null
            ? Path.Combine(_cacheDir, $"repo_{HashKey(repo.Url)}.json")
            : null;

        try
        {
            var allEntries = new List<AppCatalogEntry>();
            string? nextUrl = repo.Url;
            var pageGuard = 0;

            while (!string.IsNullOrWhiteSpace(nextUrl) && pageGuard++ < 10)
            {
                var json = await _http.GetStringAsync(nextUrl, ct).ConfigureAwait(false);
                if (pageGuard == 1 && cachePath is not null)
                {
                    try { await File.WriteAllTextAsync(cachePath, json, ct).ConfigureAwait(false); } catch { }
                }

                allEntries.AddRange(ParseWebOsBrewJson(json, repo.Name));
                var parsed = JsonSerializer.Deserialize<WebOsBrewRepositoryResponse>(json);
                nextUrl = parsed?.Paging?.NextUrl;
            }

            return allEntries;
        }
        catch when (cachePath is not null && File.Exists(cachePath))
        {
            var cached = await File.ReadAllTextAsync(cachePath, ct).ConfigureAwait(false);
            return ParseWebOsBrewJson(cached, repo.Name);
        }
        catch
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<AppCatalogEntry>> FetchGitHubIpkReleasesAsync(
        UserGitHubSource source,
        CancellationToken ct)
    {
        var apiUrl = $"https://api.github.com/repos/{source.OwnerRepo.Trim().Trim('/')}/releases?per_page=3";
        var json = await _http.GetStringAsync(apiUrl, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];

        var results = new List<AppCatalogEntry>();
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (!rel.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                continue;

            var tag = rel.TryGetProperty("tag_name", out var t) ? t.GetString() ?? string.Empty : string.Empty;
            var htmlUrl = rel.TryGetProperty("html_url", out var hu) ? hu.GetString() : null;
            var body = rel.TryGetProperty("body", out var b) ? b.GetString() ?? string.Empty : string.Empty;

            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                if (!name.EndsWith(".ipk", StringComparison.OrdinalIgnoreCase)) continue;

                var dl = asset.TryGetProperty("browser_download_url", out var d) ? d.GetString() : null;
                if (string.IsNullOrWhiteSpace(dl)) continue;

                long? size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var sv) ? sv : null;
                var guessedId = Path.GetFileNameWithoutExtension(name).Split('_')[0];

                results.Add(new AppCatalogEntry
                {
                    Id = guessedId,
                    Title = string.IsNullOrWhiteSpace(source.DisplayName) ? name : $"{source.DisplayName} ({tag})",
                    Version = tag.TrimStart('v'),
                    Description = body.Length > 240 ? body[..240] + "..." : body,
                    Category = source.Category,
                    DownloadUrl = dl,
                    SourceUrl = htmlUrl,
                    PackageSizeBytes = size,
                    RootRequirement = RootRequirement.None,
                    ProviderName = $"GitHub: {source.OwnerRepo}"
                });
            }

            if (results.Count > 0) break;
        }

        return results;
    }

    private static string NormalizeCategory(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "multimedia" or "media" or "video" => "Media",
        "streaming" => "Streaming",
        "game" or "games" or "gaming" => "Gaming",
        "amblight" or "ambilight" or "lighting" => "Ambilight",
        "screensaver" or "screensavers" => "Screensavers",
        "utility" or "utilities" => "Utilities",
        "launcher" or "launchers" => "Launchers",
        "internet" or "browser" or "browsers" => "Browsers",
        "system" => "System",
        _ => "Community"
    };

    private static string InferCategory(string id, string title, string? desc)
    {
        var text = $"{id} {title} {desc}".ToLowerInvariant();
        if (text.Contains("jellyfin") || text.Contains("plex") || text.Contains("kodi") || text.Contains("emby") || text.Contains("media"))
            return "Media";
        if (text.Contains("youtube") || text.Contains("twitch") || text.Contains("iptv") || text.Contains("stream"))
            return "Streaming";
        if (text.Contains("moonlight") || text.Contains("retroarch") || text.Contains("doom") || text.Contains("game") || text.Contains("2048"))
            return "Gaming";
        if (text.Contains("piccap") || text.Contains("hyperion") || text.Contains("ambilight"))
            return "Ambilight";
        if (text.Contains("homebrew") || text.Contains("hbchannel") || text.Contains("devmode") || text.Contains("root"))
            return "System";
        return "Utilities";
    }

    private static string HashKey(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)))[..12].ToLowerInvariant();
}
