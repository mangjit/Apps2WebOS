using System.Text;
using System.Text.Json;
using Apps2WebOS.Core.Interfaces;
using Apps2WebOS.Core.Models;
using Apps2WebOS.Core.Packaging;
using Renci.SshNet;

namespace Apps2WebOS.Core.Transport;

public sealed class SshWebOsEngine : IWebOsDeviceEngine
{
    private readonly HttpClient _http;

    public SshWebOsEngine(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(WebOsConstants.Defaults.HttpTimeoutSeconds) };
    }

    public async Task<bool> TestConnectionAsync(WebOsDevice device, CancellationToken ct = default)
    {
        var output = await ExecuteShellAsync(device, "echo ok", ct).ConfigureAwait(false);
        return output.Contains("ok", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<WebOsSystemInfo> GetSystemInfoAsync(WebOsDevice device, CancellationToken ct = default)
    {
        const string cmd =
            "luna-send -n 1 luna://com.webos.service.tv.systemproperty/getSystemInfo " +
            "'{\"keys\":[\"modelName\",\"firmwareVersion\",\"sdkVersion\",\"boardType\",\"otaId\"]}'";

        var raw = await ExecuteShellAsync(device, cmd, ct).ConfigureAwait(false);
        var json = ExtractFirstJsonObject(raw);
        if (json is null)
            return new WebOsSystemInfo(null, null, null, null, null, raw);

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return new WebOsSystemInfo(
                GetString(root, "modelName"),
                GetString(root, "sdkVersion"),
                GetString(root, "firmwareVersion"),
                GetString(root, "boardType"),
                GetString(root, "otaId"),
                json);
        }
        catch
        {
            return new WebOsSystemInfo(null, null, null, null, null, raw);
        }
    }

    public async Task<IReadOnlyList<InstalledApp>> ListAppsAsync(WebOsDevice device, CancellationToken ct = default)
    {
        var raw = await ExecuteShellAsync(
            device,
            "luna-send -n 1 luna://com.webos.applicationManager/dev/listApps '{}'",
            ct).ConfigureAwait(false);

        var apps = ParseAppsJson(raw);
        if (apps.Count > 0)
            return apps;

        // Fallback for firmware/root contexts where listLaunchPoints is preferred
        var fallbackRaw = await ExecuteShellAsync(
            device,
            "luna-send -n 1 luna://com.webos.applicationManager/listLaunchPoints '{}'",
            ct).ConfigureAwait(false);

        return ParseLaunchPointsJson(fallbackRaw);
    }

    public async Task<InstallResult> InstallIpkAsync(
        WebOsDevice device,
        string localIpkPath,
        string? appIdHint = null,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(localIpkPath))
            return new InstallResult(false, appIdHint, $"Local IPK file not found: {localIpkPath}");

        var ipkInfo = IpkPackage.ReadInfo(localIpkPath);
        var appId = !string.IsNullOrWhiteSpace(appIdHint) ? appIdHint : ipkInfo.AppId;
        var remoteDir = device.ConnectionMode == WebOsConnectionMode.DevMode
            ? WebOsConstants.Paths.DevModeTempDir
            : WebOsConstants.Paths.RootTempDir;

        var safeName = $"a2w_{Guid.NewGuid():N}.ipk";
        var remotePath = $"{remoteDir}/{safeName}";

        progress?.Report(new InstallProgress(InstallStage.Uploading, 5, $"Uploading {Path.GetFileName(localIpkPath)} to TV..."));

        await UploadFileAsync(device, localIpkPath, remoteDir, remotePath, progress, ct).ConfigureAwait(false);

        progress?.Report(new InstallProgress(InstallStage.Installing, 75, $"Installing {appId} via webOS appInstallService..."));

        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                id = appId,
                ipkUrl = remotePath,
                subscribe = true
            });

            var escapedPayload = payload.Replace("'", "'\\''");
            var installCmd = $"luna-send -i -f luna://com.webos.appInstallService/dev/install '{escapedPayload}'";

            var result = await RunSubscribedLunaAsync(device, installCmd, appId, progress, ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            try
            {
                await ExecuteShellAsync(device, $"rm -f '{remotePath}'", CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort temp cleanup on TV
            }
        }
    }

    public async Task<InstallResult> UninstallAppAsync(WebOsDevice device, string appId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return new InstallResult(false, appId, "App ID is required.");

        var payload = JsonSerializer.Serialize(new { id = appId, subscribe = true }).Replace("'", "'\\''");
        var cmd = $"luna-send -i -f luna://com.webos.appInstallService/dev/remove '{payload}'";
        return await RunSubscribedLunaAsync(device, cmd, appId, progress: null, ct).ConfigureAwait(false);
    }

    public async Task<bool> LaunchAppAsync(WebOsDevice device, string appId, CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(new { id = appId }).Replace("'", "'\\''");
        var raw = await ExecuteShellAsync(
            device,
            $"luna-send -n 1 luna://com.webos.applicationManager/launch '{payload}'",
            ct).ConfigureAwait(false);
        return raw.Contains("\"returnValue\":true", StringComparison.OrdinalIgnoreCase) ||
               raw.Contains("\"returnValue\": true", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<bool> CloseAppAsync(WebOsDevice device, string appId, CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(new { id = appId }).Replace("'", "'\\''");
        var raw = await ExecuteShellAsync(
            device,
            $"luna-send -n 1 luna://com.webos.applicationManager/closeByAppId '{payload}'",
            ct).ConfigureAwait(false);
        return raw.Contains("\"returnValue\":true", StringComparison.OrdinalIgnoreCase) ||
               raw.Contains("\"returnValue\": true", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<DevModeStatus> GetDevModeStatusAsync(WebOsDevice device, CancellationToken ct = default)
    {
        try
        {
            var tokenRaw = (await ExecuteShellAsync(
                device,
                $"cat {WebOsConstants.Paths.DevModeSessionTokenFile} 2>/dev/null || true",
                ct).ConfigureAwait(false)).Trim();

            var token = string.IsNullOrWhiteSpace(tokenRaw) ? null : tokenRaw.Split('\n')[0].Trim();

            TimeSpan? remaining = null;
            var remRaw = await ExecuteShellAsync(
                device,
                "luna-send -n 1 luna://com.webos.service.devmode/getRemainingTime '{}' 2>/dev/null || true",
                ct).ConfigureAwait(false);

            var remJson = ExtractFirstJsonObject(remRaw);
            if (remJson is not null)
            {
                using var doc = JsonDocument.Parse(remJson);
                if (doc.RootElement.TryGetProperty("remaining", out var remEl) && remEl.ValueKind == JsonValueKind.String)
                {
                    if (TimeSpan.TryParse(remEl.GetString(), out var ts))
                        remaining = ts;
                }
            }

            return new DevModeStatus(token is not null || device.ConnectionMode == WebOsConnectionMode.DevMode, token, remaining, null);
        }
        catch (Exception ex)
        {
            return new DevModeStatus(false, null, null, ex.Message);
        }
    }

    public async Task<DevModeStatus> RenewDevModeSessionAsync(WebOsDevice device, CancellationToken ct = default)
    {
        var status = await GetDevModeStatusAsync(device, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(status.SessionToken))
        {
            return status with
            {
                ErrorMessage = "Could not read Dev Mode session token from /var/luna/preferences/devmode_enabled."
            };
        }

        var url = string.Format(
            WebOsConstants.Endpoints.DevModeResetUrlTemplate,
            Uri.EscapeDataString(status.SessionToken));

        using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            return status with
            {
                ErrorMessage = $"LG Dev Mode renewal returned HTTP {(int)resp.StatusCode}: {body}"
            };
        }

        // Refresh remaining time after renewal
        var updated = await GetDevModeStatusAsync(device, ct).ConfigureAwait(false);
        return updated with { ErrorMessage = null };
    }

    public async Task<string> ExecuteShellAsync(WebOsDevice device, string command, CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            using var conn = BuildConnectionInfo(device);
            using var client = new SshClient(conn);
            client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(WebOsConstants.Defaults.SshTimeoutSeconds);
            client.Connect();
            try
            {
                using var cmd = client.CreateCommand(command);
                cmd.CommandTimeout = TimeSpan.FromSeconds(30);
                using var reg = ct.Register(() =>
                {
                    try { cmd.CancelAsync(); } catch { }
                });
                var result = cmd.Execute();
                if (!string.IsNullOrWhiteSpace(cmd.Error) && string.IsNullOrWhiteSpace(result))
                    return cmd.Error;
                return result;
            }
            finally
            {
                if (client.IsConnected) client.Disconnect();
            }
        }, ct).ConfigureAwait(false);
    }

    private async Task UploadFileAsync(
        WebOsDevice device,
        string localPath,
        string remoteDir,
        string remotePath,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        await Task.Run(() =>
        {
            using var conn = BuildConnectionInfo(device);
            using var sftp = new SftpClient(conn);
            sftp.ConnectionInfo.Timeout = TimeSpan.FromSeconds(WebOsConstants.Defaults.SshTimeoutSeconds);
            sftp.Connect();
            try
            {
                if (!sftp.Exists(remoteDir))
                {
                    try { sftp.CreateDirectory(remoteDir); } catch { }
                }

                var totalBytes = new FileInfo(localPath).Length;
                using var fs = File.OpenRead(localPath);
                sftp.UploadFile(fs, remotePath, true, uploaded =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (totalBytes > 0)
                    {
                        var pct = 5 + (int)Math.Clamp(uploaded * 65.0 / totalBytes, 0, 65);
                        progress?.Report(new InstallProgress(
                            InstallStage.Uploading,
                            pct,
                            $"Uploading... {uploaded / 1024} / {totalBytes / 1024} KB"));
                    }
                });
            }
            finally
            {
                if (sftp.IsConnected) sftp.Disconnect();
            }
        }, ct).ConfigureAwait(false);
    }

    private async Task<InstallResult> RunSubscribedLunaAsync(
        WebOsDevice device,
        string lunaCommand,
        string appId,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            using var conn = BuildConnectionInfo(device);
            using var client = new SshClient(conn);
            client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(WebOsConstants.Defaults.SshTimeoutSeconds);
            client.Connect();
            try
            {
                using var cmd = client.CreateCommand(lunaCommand);
                var asyncResult = cmd.BeginExecute();
                using var reader = new StreamReader(cmd.OutputStream, Encoding.UTF8);
                var log = new StringBuilder();
                var deadline = DateTime.UtcNow.AddMinutes(3);

                while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
                {
                    var lineTask = reader.ReadLineAsync();
                    if (!lineTask.Wait(TimeSpan.FromMilliseconds(250)))
                    {
                        if (asyncResult.IsCompleted) break;
                        continue;
                    }

                    var line = lineTask.Result;
                    if (line is null) break;
                    log.AppendLine(line);

                    var status = TryParseLunaInstallLine(line);
                    if (status is not null)
                    {
                        if (status.ProgressPercent is int p)
                        {
                            progress?.Report(new InstallProgress(
                                InstallStage.Installing,
                                75 + (int)(p * 0.24),
                                status.StatusText ?? "Installing..."));
                        }

                        if (status.IsTerminal)
                        {
                            try { cmd.CancelAsync(); } catch { }
                            if (status.Succeeded)
                            {
                                progress?.Report(new InstallProgress(InstallStage.Completed, 100, $"Installed {appId} successfully."));
                                return new InstallResult(true, appId, status.StatusText ?? "Success", log.ToString());
                            }

                            var reason = status.ErrorReason ?? status.StatusText ?? "webOS install failed";
                            progress?.Report(new InstallProgress(InstallStage.Failed, 0, reason));
                            return new InstallResult(false, appId, reason, log.ToString());
                        }
                    }
                }

                var rawAll = log.ToString();
                if (rawAll.Contains("installed", StringComparison.OrdinalIgnoreCase) ||
                    rawAll.Contains("removed", StringComparison.OrdinalIgnoreCase))
                {
                    return new InstallResult(true, appId, "Completed", rawAll);
                }

                return new InstallResult(false, appId, "Operation timed out or ended without terminal Luna status.", rawAll);
            }
            finally
            {
                if (client.IsConnected) client.Disconnect();
            }
        }, ct).ConfigureAwait(false);
    }

    private sealed record LunaLineStatus(bool IsTerminal, bool Succeeded, int? ProgressPercent, string? StatusText, string? ErrorReason);

    private static LunaLineStatus? TryParseLunaInstallLine(string line)
    {
        var trimmed = line.Trim();
        if (!trimmed.StartsWith('{')) return null;

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;

            if (root.TryGetProperty("returnValue", out var rv) && rv.ValueKind == JsonValueKind.False)
            {
                var errText = GetString(root, "errorText") ?? "Luna call returned returnValue=false";
                return new LunaLineStatus(true, false, null, errText, errText);
            }

            if (root.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object)
            {
                var state = GetString(details, "state");
                var reason = GetString(details, "reason");
                int? pct = details.TryGetProperty("progress", out var pEl) && pEl.TryGetInt32(out var pv) ? pv : null;

                if (string.Equals(state, "installed", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(state, "removed", StringComparison.OrdinalIgnoreCase))
                {
                    return new LunaLineStatus(true, true, 100, state, null);
                }

                if (state is not null &&
                    (state.Contains("fail", StringComparison.OrdinalIgnoreCase) ||
                     state.Contains("error", StringComparison.OrdinalIgnoreCase)))
                {
                    return new LunaLineStatus(true, false, pct, state, reason ?? state);
                }

                if (state is not null || pct is not null)
                    return new LunaLineStatus(false, false, pct, state, null);
            }

            if (root.TryGetProperty("statusValue", out var sv) && sv.TryGetInt32(out var svInt))
            {
                // webOS appInstallService statusValue: 30 = installed, 31 = removed, < 0 = error
                if (svInt is 30 or 31)
                    return new LunaLineStatus(true, true, 100, "Installed", null);
                if (svInt < 0)
                    return new LunaLineStatus(true, false, null, $"Error {svInt}", $"webOS install error code {svInt}");
            }
        }
        catch
        {
            // Ignore partial/non-JSON output lines
        }

        return null;
    }

    private static ConnectionInfo BuildConnectionInfo(WebOsDevice device)
    {
        if (string.IsNullOrWhiteSpace(device.IpAddress))
            throw new InvalidOperationException("TV IP address is not configured.");

        var authMethods = new List<AuthenticationMethod>();

        if (!string.IsNullOrWhiteSpace(device.PrivateKeyPem))
        {
            var ms = new MemoryStream(Encoding.UTF8.GetBytes(device.PrivateKeyPem));
            var keyFile = string.IsNullOrEmpty(device.Passphrase)
                ? new PrivateKeyFile(ms)
                : new PrivateKeyFile(ms, device.Passphrase);
            authMethods.Add(new PrivateKeyAuthenticationMethod(device.Username, keyFile));
        }

        if (device.Password is not null)
        {
            authMethods.Add(new PasswordAuthenticationMethod(device.Username, device.Password));
        }
        else if (authMethods.Count == 0 && device.ConnectionMode == WebOsConnectionMode.RootSsh)
        {
            authMethods.Add(new PasswordAuthenticationMethod(device.Username, string.Empty));
        }

        if (authMethods.Count == 0)
            throw new InvalidOperationException("No SSH credentials configured. Pair with LG Developer Mode Key Server or configure Root SSH.");

        return new ConnectionInfo(device.IpAddress.Trim(), device.SshPort, device.Username, authMethods.ToArray());
    }

    private static List<InstalledApp> ParseAppsJson(string raw)
    {
        var result = new List<InstalledApp>();
        var json = ExtractFirstJsonObject(raw);
        if (json is null) return result;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("apps", out var appsEl) || appsEl.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var item in appsEl.EnumerateArray())
            {
                var id = GetString(item, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;

                result.Add(new InstalledApp(
                    Id: id,
                    Title: GetString(item, "title") ?? id,
                    Version: GetString(item, "version") ?? "0.0.0",
                    Type: GetString(item, "type") ?? "web",
                    Vendor: GetString(item, "vendor"),
                    Removable: item.TryGetProperty("removable", out var rem) && rem.ValueKind == JsonValueKind.True,
                    IconPath: GetString(item, "icon"),
                    FolderPath: GetString(item, "folderPath")));
            }
        }
        catch { }

        return result;
    }

    private static List<InstalledApp> ParseLaunchPointsJson(string raw)
    {
        var result = new List<InstalledApp>();
        var json = ExtractFirstJsonObject(raw);
        if (json is null) return result;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("launchPoints", out var lpEl) || lpEl.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var item in lpEl.EnumerateArray())
            {
                var id = GetString(item, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;

                result.Add(new InstalledApp(
                    Id: id,
                    Title: GetString(item, "title") ?? id,
                    Version: GetString(item, "version") ?? string.Empty,
                    Type: GetString(item, "appDescription") ?? "web",
                    Vendor: null,
                    Removable: item.TryGetProperty("removable", out var rem) && rem.ValueKind == JsonValueKind.True,
                    IconPath: GetString(item, "icon"),
                    FolderPath: null));
            }
        }
        catch { }

        return result;
    }

    private static string? ExtractFirstJsonObject(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        return raw[start..(end + 1)];
    }

    private static string? GetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
