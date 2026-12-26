using System.Text.Json;
using System.Text.Json.Serialization;

namespace Apps2WebOS.Core.Models;

public enum RootRequirement
{
    None,
    Optional,
    Required
}

public sealed class HomebrewRepoSource
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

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

    [JsonPropertyName("category")]
    public string? Category { get; set; }

    [JsonPropertyName("shortDescription")]
    public string? ShortDescription { get; set; }

    [JsonPropertyName("variant")]
    public string? Variant { get; set; }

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

    /// <summary>
    /// Polymorphic across repos: boolean (true/false), null, or string ("optional").
    /// </summary>
    [JsonPropertyName("rootRequired")]
    public JsonElement? RootRequiredRaw { get; set; }

    [JsonPropertyName("ipkUrl")]
    public string? IpkUrl { get; set; }

    [JsonPropertyName("ipkSize")]
    public long? IpkSize { get; set; }

    [JsonPropertyName("ipkHash")]
    public WebOsBrewHash? IpkHash { get; set; }

    public RootRequirement GetRootRequirement()
    {
        if (RootRequiredRaw is not { } el) return RootRequirement.None;
        return el.ValueKind switch
        {
            JsonValueKind.True => RootRequirement.Required,
            JsonValueKind.False => RootRequirement.None,
            JsonValueKind.String => el.GetString()?.Trim().ToLowerInvariant() switch
            {
                "true" or "required" or "yes" => RootRequirement.Required,
                "optional" => RootRequirement.Optional,
                _ => RootRequirement.None
            },
            _ => RootRequirement.None
        };
    }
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
    public string? Variant { get; set; }
    public string Version { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = "Community";
    public string Type { get; set; } = "web";
    public string? IconUrl { get; set; }
    public string? SourceUrl { get; set; }
    public string DownloadUrl { get; set; } = string.Empty;
    public string? ExpectedSha256 { get; set; }
    public long? PackageSizeBytes { get; set; }
    public RootRequirement RootRequirement { get; set; } = RootRequirement.None;
    public string ProviderName { get; set; } = "webOS Homebrew Repo";
    public string? InstalledVersion { get; set; }

    [JsonIgnore]
    public bool RootRequired => RootRequirement == RootRequirement.Required;

    [JsonIgnore]
    public bool IsNative => string.Equals(Type, "native", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string TypeBadge => IsNative ? "Native" : "Web";

    [JsonIgnore]
    public string RootBadge => RootRequirement switch
    {
        RootRequirement.Required => "Root Only",
        RootRequirement.Optional => "Root Optional",
        _ => "No Root"
    };

    [JsonIgnore]
    public string MetaSummary
    {
        get
        {
            var parts = new List<string> { Category, TypeBadge, RootBadge };
            if (!string.IsNullOrWhiteSpace(Version)) parts.Add($"v{Version}");
            if (!string.IsNullOrWhiteSpace(Variant)) parts.Add(Variant);
            return string.Join(" • ", parts);
        }
    }

    [JsonIgnore]
    public bool IsInstalled => !string.IsNullOrWhiteSpace(InstalledVersion);

    [JsonIgnore]
    public bool HasUpdate =>
        IsInstalled &&
        !string.IsNullOrWhiteSpace(Version) &&
        !string.Equals(InstalledVersion, Version, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string StatusBadge =>
        HasUpdate ? "Update" :
        IsInstalled ? "Reinstall" :
        RootRequired ? "Root Only" : "Install";
}

public sealed class UserGitHubSource
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = string.Empty;
    public string OwnerRepo { get; set; } = string.Empty;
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
