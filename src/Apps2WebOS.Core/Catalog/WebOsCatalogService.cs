using System.Text.Json;
using Apps2WebOS.Core.Models;

namespace Apps2WebOS.Core.Catalog;

public sealed class WebOsCatalogService
{
    private readonly HttpClient _http;
    private readonly string? _cachePath;

    public WebOsCatalogService(HttpClient? http = null, string? cacheDirectory = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(WebOsConstants.Defaults.HttpTimeoutSeconds) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(WebOsConstants.Defaults.UserAgent);

        if (!string.IsNullOrWhiteSpace(cacheDirectory))
        {
            Directory.CreateDirectory(cacheDirectory);
            _cachePath = Path.Combine(cacheDirectory, "webosbrew-catalog-cache.json");
        }
    }

    public async Task<IReadOnlyList<AppCatalogEntry>> LoadCatalogAsync(
        IEnumerable<UserGitHubSource>? customGitHubSources = null,
        IReadOnlyList<InstalledApp>? installedApps = null,
        CancellationToken ct = default)
    {
        var entries = new List<AppCatalogEntry>();

        var brewEntries = await FetchWebOsBrewAsync(ct).ConfigureAwait(false);
        entries.AddRange(brewEntries);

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

        if (installedApps is not null && installedApps.Count > 0)
        {
            var installedMap = installedApps
                .GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Version, StringComparer.OrdinalIgnoreCase);

            foreach (var entry in entries)
            {
                if (installedMap.TryGetValue(entry.Id, out var ver))
                    entry.InstalledVersion = ver;
            }
        }

        return entries
            .OrderByDescending(e => e.HasUpdate)
            .ThenBy(e => e.RootRequired)
            .ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<AppCatalogEntry> ParseWebOsBrewJson(string json)
    {
        var repo = JsonSerializer.Deserialize<WebOsBrewRepositoryResponse>(json);
        if (repo?.Packages is null) return [];

        var list = new List<AppCatalogEntry>();
        foreach (var pkg in repo.Packages)
        {
            var m = pkg.Manifest;
            var ipkUrl = m?.IpkUrl;
            if (string.IsNullOrWhiteSpace(ipkUrl)) continue;

            var id = !string.IsNullOrWhiteSpace(m?.Id) ? m.Id : pkg.Id;
            var title = !string.IsNullOrWhiteSpace(m?.Title) ? m.Title : pkg.Title;

            list.Add(new AppCatalogEntry
            {
                Id = id,
                Title = title,
                Version = m?.Version ?? string.Empty,
                Description = m?.AppDescription ?? string.Empty,
                Category = InferCategory(id, title, m?.AppDescription),
                Type = m?.Type ?? "web",
                IconUrl = m?.IconUri ?? pkg.IconUri,
                SourceUrl = m?.SourceUrl,
                DownloadUrl = ipkUrl,
                ExpectedSha256 = m?.IpkHash?.Sha256,
                PackageSizeBytes = m?.IpkSize,
                RootRequired = m?.RootRequired == true,
                ProviderName = "webOS Homebrew Repo"
            });
        }

        return list;
    }

    private async Task<IReadOnlyList<AppCatalogEntry>> FetchWebOsBrewAsync(CancellationToken ct)
    {
        try
        {
            var allEntries = new List<AppCatalogEntry>();
            string? nextUrl = WebOsConstants.Endpoints.WebOsBrewRepoUrl;
            var pageGuard = 0;

            while (!string.IsNullOrWhiteSpace(nextUrl) && pageGuard++ < 10)
            {
                var json = await _http.GetStringAsync(nextUrl, ct).ConfigureAwait(false);
                if (pageGuard == 1 && _cachePath is not null)
                {
                    try { await File.WriteAllTextAsync(_cachePath, json, ct).ConfigureAwait(false); } catch { }
                }

                allEntries.AddRange(ParseWebOsBrewJson(json));
                var parsed = JsonSerializer.Deserialize<WebOsBrewRepositoryResponse>(json);
                nextUrl = parsed?.Paging?.NextUrl;
            }

            return allEntries;
        }
        catch when (_cachePath is not null && File.Exists(_cachePath))
        {
            var cached = await File.ReadAllTextAsync(_cachePath, ct).ConfigureAwait(false);
            return ParseWebOsBrewJson(cached);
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
                    ProviderName = $"GitHub: {source.OwnerRepo}"
                });
            }

            if (results.Count > 0) break;
        }

        return results;
    }

    private static string InferCategory(string id, string title, string? desc)
    {
        var text = $"{id} {title} {desc}".ToLowerInvariant();
        if (text.Contains("jellyfin") || text.Contains("plex") || text.Contains("kodi") || text.Contains("emby") || text.Contains("media"))
            return "Media";
        if (text.Contains("youtube") || text.Contains("twitch") || text.Contains("iptv") || text.Contains("stream"))
            return "Streaming";
        if (text.Contains("moonlight") || text.Contains("retroarch") || text.Contains("doom") || text.Contains("game") || text.Contains("2048"))
            return "Gaming";
        if (text.Contains("homebrew") || text.Contains("hbchannel") || text.Contains("piccap") || text.Contains("hyperion") || text.Contains("root"))
            return "System";
        return "Community";
    }
}
