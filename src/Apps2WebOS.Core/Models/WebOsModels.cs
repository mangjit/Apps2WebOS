using System.Text.Json.Serialization;

namespace Apps2WebOS.Core.Models;

public enum WebOsConnectionMode
{
    DevMode,
    RootSsh
}

public sealed class WebOsDevice
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "LG webOS TV";
    public string IpAddress { get; set; } = string.Empty;
    public string? ModelName { get; set; }
    public string? WebOsVersion { get; set; }
    public string? FirmwareVersion { get; set; }
    public string? MacAddress { get; set; }
    public WebOsConnectionMode ConnectionMode { get; set; } = WebOsConnectionMode.DevMode;
    public int SshPort { get; set; } = WebOsConstants.Ports.DevModeSsh;
    public string Username { get; set; } = WebOsConstants.Users.DevMode;
    public string? Passphrase { get; set; }
    public string? Password { get; set; }
    public string? PrivateKeyPem { get; set; }
    public string? SsapClientKey { get; set; }
    public bool UseSecureSsap { get; set; } = true;
    public DateTimeOffset? LastConnectedUtc { get; set; }

    [JsonIgnore]
    public bool HasSshCredentials =>
        !string.IsNullOrWhiteSpace(PrivateKeyPem) ||
        !string.IsNullOrWhiteSpace(Password);

    [JsonIgnore]
    public string DisplaySubtitle =>
        string.IsNullOrWhiteSpace(ModelName)
            ? $"{IpAddress} • {(ConnectionMode == WebOsConnectionMode.DevMode ? "Dev Mode" : "Root SSH")}"
            : $"{ModelName} ({IpAddress})";
}

public sealed record DiscoveredWebOsTv(
    string IpAddress,
    string FriendlyName,
    string? ModelName,
    string? Usn,
    string? MacAddress,
    bool SsapReachable,
    bool DevModeSshOpen,
    bool DevModeKeyServerOpen,
    bool RootSshOpen);

public sealed record WebOsSystemInfo(
    string? ModelName,
    string? SdkVersion,
    string? FirmwareVersion,
    string? BoardType,
    string? OtaId,
    string? RawJson);

public sealed record DevModeStatus(
    bool IsEnabled,
    string? SessionToken,
    TimeSpan? RemainingTime,
    string? ErrorMessage);

public sealed record InstalledApp(
    string Id,
    string Title,
    string Version,
    string Type,
    string? Vendor,
    bool Removable,
    string? IconPath,
    string? FolderPath);
