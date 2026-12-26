using System.Text.Json.Serialization;

namespace Apps2WebOS.Core.Models;

public sealed class WebOsBrewRepositoryResponse
{
    [JsonPropertyName("paging")]
    public WebOsBrewPaging? Paging { get; set; }

    [JsonPropertyName("packages")]
    public List<WebOsBrewPackage> Packages { get; set; } = [];
}

public sealed class WebOsBrewPaging
{
    [JsonPropertyName("page")]
    public int Page { get; set; }

    [JsonPropertyName("count")]
    public int Count { get; set; }

    [JsonPropertyName("maxPage")]
    public int MaxPage { get; set; }

    [JsonPropertyName("itemsTotal")]
    public int ItemsTotal { get; set; }

    [JsonPropertyName("nextUrl")]
    public string? NextUrl { get; set; }
}

public sealed class WebOsBrewPackage
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("iconUri")]
    public string? IconUri { get; set; }

    [JsonPropertyName("manifestUrl")]
    public string? ManifestUrl { get; set; }

    [JsonPropertyName("manifest")]
    public WebOsBrewManifest? Manifest { get; set; }
}

public sealed class WebOsBrewManifest
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; set; } = "web";

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("appDescription")]
    public string? AppDescription { get; set; }

    [JsonPropertyName("iconUri")]
    public string? IconUri { get; set; }

    [JsonPropertyName("sourceUrl")]
    public string? SourceUrl { get; set; }

    [JsonPropertyName("rootRequired")]
    public bool? RootRequired { get; set; }

    [JsonPropertyName("ipkUrl")]
    public string? IpkUrl { get; set; }

    [JsonPropertyName("ipkSize")]
    public long? IpkSize { get; set; }

    [JsonPropertyName("ipkHash")]
    public WebOsBrewHash? IpkHash { get; set; }
}

public sealed class WebOsBrewHash
{
    [JsonPropertyName("sha256")]
    public string? Sha256 { get; set; }
}

public sealed class AppCatalogEntry
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = "Community";
    public string Type { get; set; } = "web";
    public string? IconUrl { get; set; }
    public string? SourceUrl { get; set; }
    public string DownloadUrl { get; set; } = string.Empty;
    public string? ExpectedSha256 { get; set; }
    public long? PackageSizeBytes { get; set; }
    public bool RootRequired { get; set; }
    public string ProviderName { get; set; } = "webOS Homebrew Repo";
    public string? InstalledVersion { get; set; }

    [JsonIgnore]
    public bool IsInstalled => !string.IsNullOrWhiteSpace(InstalledVersion);

    [JsonIgnore]
    public bool HasUpdate =>
        IsInstalled &&
        !string.IsNullOrWhiteSpace(Version) &&
        !string.Equals(InstalledVersion, Version, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string StatusBadge =>
        HasUpdate ? $"Update ({InstalledVersion} -> {Version})" :
        IsInstalled ? $"Installed ({InstalledVersion})" :
        RootRequired ? "Root Required" : "Install";
}

public sealed class UserGitHubSource
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = string.Empty;
    public string OwnerRepo { get; set; } = string.Empty; // e.g. "jellyfin/jellyfin-webos"
    public string Category { get; set; } = "Custom";
}

public sealed record IpkPackageInfo(
    string AppId,
    string Version,
    string Title,
    string Type,
    string? Main,
    string? Vendor,
    string? Icon,
    string Architecture,
    IReadOnlyDictionary<string, string> ControlFields);

public enum InstallStage
{
    Downloading,
    Verifying,
    Patching,
    Uploading,
    Installing,
    Completed,
    Failed
}

public sealed record InstallProgress(
    InstallStage Stage,
    int Percent,
    string Message);

public sealed record InstallResult(
    bool Succeeded,
    string? AppId,
    string Message,
    string? RawOutput = null);
