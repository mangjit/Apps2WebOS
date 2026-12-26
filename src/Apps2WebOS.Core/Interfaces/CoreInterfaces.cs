using Apps2WebOS.Core.Models;

namespace Apps2WebOS.Core.Interfaces;

public interface IWebOsDeviceEngine
{
    Task<bool> TestConnectionAsync(WebOsDevice device, CancellationToken ct = default);
    Task<WebOsSystemInfo> GetSystemInfoAsync(WebOsDevice device, CancellationToken ct = default);
    Task<IReadOnlyList<InstalledApp>> ListAppsAsync(WebOsDevice device, CancellationToken ct = default);
    Task<InstallResult> InstallIpkAsync(
        WebOsDevice device,
        string localIpkPath,
        string? appIdHint = null,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default);
    Task<InstallResult> UninstallAppAsync(WebOsDevice device, string appId, CancellationToken ct = default);
    Task<bool> LaunchAppAsync(WebOsDevice device, string appId, CancellationToken ct = default);
    Task<bool> CloseAppAsync(WebOsDevice device, string appId, CancellationToken ct = default);
    Task<DevModeStatus> GetDevModeStatusAsync(WebOsDevice device, CancellationToken ct = default);
    Task<DevModeStatus> RenewDevModeSessionAsync(WebOsDevice device, CancellationToken ct = default);
    Task<string> ExecuteShellAsync(WebOsDevice device, string command, CancellationToken ct = default);
}

public interface INetworkDiscoveryService
{
    Task<IReadOnlyList<DiscoveredWebOsTv>> DiscoverAsync(
        TimeSpan? timeout = null,
        IProgress<string>? status = null,
        CancellationToken ct = default);

    Task<DiscoveredWebOsTv?> ProbeHostAsync(string ipAddress, CancellationToken ct = default);
}

public interface IPackagePatcher
{
    string Name { get; }
    bool CanPatch(IpkPackageInfo info, PackagePatchOptions options);
    Task PatchAsync(string extractedDataRoot, IpkPackageInfo info, PackagePatchOptions options, CancellationToken ct = default);
}

public sealed class PackagePatchOptions
{
    public string? OverrideAppId { get; set; }
    public string? OverrideTitle { get; set; }
    public string? CustomCss { get; set; }
    public string? CustomScript { get; set; }
    public bool RandomizeAppId { get; set; }

    public bool HasAnyPatch =>
        !string.IsNullOrWhiteSpace(OverrideAppId) ||
        !string.IsNullOrWhiteSpace(OverrideTitle) ||
        !string.IsNullOrWhiteSpace(CustomCss) ||
        !string.IsNullOrWhiteSpace(CustomScript) ||
        RandomizeAppId;
}

public interface IRemoteCredentialStore
{
    Task<string?> GetClientKeyAsync(string tvIp, CancellationToken ct = default);
    Task SaveClientKeyAsync(string tvIp, string clientKey, CancellationToken ct = default);
}
