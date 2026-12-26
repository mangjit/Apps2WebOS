using System.Text.Json;
using System.Text.Json.Nodes;
using Apps2WebOS.Core.Interfaces;
using Apps2WebOS.Core.Models;

namespace Apps2WebOS.Core.Packaging;

public sealed class PackageIdPatcher : IPackagePatcher
{
    public string Name => "Package ID Rewriter";

    public bool CanPatch(IpkPackageInfo info, PackagePatchOptions options) =>
        !string.IsNullOrWhiteSpace(options.OverrideAppId) || options.RandomizeAppId;

    public async Task PatchAsync(string extractedDataRoot, IpkPackageInfo info, PackagePatchOptions options, CancellationToken ct = default)
    {
        var newId = !string.IsNullOrWhiteSpace(options.OverrideAppId)
            ? options.OverrideAppId.Trim()
            : $"{info.AppId}.{Guid.NewGuid().ToString("N")[..6]}";

        if (string.Equals(newId, info.AppId, StringComparison.Ordinal))
            return;

        var appInfoPath = IpkPackage.FindAppInfoFile(extractedDataRoot);
        if (appInfoPath is null) return;

        var json = JsonNode.Parse(await File.ReadAllTextAsync(appInfoPath, ct).ConfigureAwait(false))?.AsObject();
        if (json is not null)
        {
            json["id"] = newId;
            await File.WriteAllTextAsync(
                appInfoPath,
                json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                ct).ConfigureAwait(false);
        }

        // Rename usr/palm/applications/<oldId> -> usr/palm/applications/<newId>
        var appDir = Path.GetDirectoryName(appInfoPath)!;
        var parentDir = Path.GetDirectoryName(appDir);
        if (parentDir is not null && string.Equals(Path.GetFileName(appDir), info.AppId, StringComparison.Ordinal))
        {
            var destDir = Path.Combine(parentDir, newId);
            if (!Directory.Exists(destDir))
                Directory.Move(appDir, destDir);
        }
    }
}

public sealed class AppTitlePatcher : IPackagePatcher
{
    public string Name => "App Title Patcher";

    public bool CanPatch(IpkPackageInfo info, PackagePatchOptions options) =>
        !string.IsNullOrWhiteSpace(options.OverrideTitle);

    public async Task PatchAsync(string extractedDataRoot, IpkPackageInfo info, PackagePatchOptions options, CancellationToken ct = default)
    {
        var appInfoPath = IpkPackage.FindAppInfoFile(extractedDataRoot);
        if (appInfoPath is null) return;

        var json = JsonNode.Parse(await File.ReadAllTextAsync(appInfoPath, ct).ConfigureAwait(false))?.AsObject();
        if (json is null) return;

        json["title"] = options.OverrideTitle!.Trim();
        await File.WriteAllTextAsync(
            appInfoPath,
            json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            ct).ConfigureAwait(false);
    }
}

public sealed class WebAssetPatcher : IPackagePatcher
{
    public string Name => "Web Asset Injector (CSS / JS)";

    public bool CanPatch(IpkPackageInfo info, PackagePatchOptions options) =>
        string.Equals(info.Type, "web", StringComparison.OrdinalIgnoreCase) &&
        (!string.IsNullOrWhiteSpace(options.CustomCss) || !string.IsNullOrWhiteSpace(options.CustomScript));

    public async Task PatchAsync(string extractedDataRoot, IpkPackageInfo info, PackagePatchOptions options, CancellationToken ct = default)
    {
        var appInfoPath = IpkPackage.FindAppInfoFile(extractedDataRoot);
        if (appInfoPath is null) return;

        var appDir = Path.GetDirectoryName(appInfoPath)!;
        var mainFile = string.IsNullOrWhiteSpace(info.Main) ? "index.html" : info.Main;
        var htmlPath = Path.Combine(appDir, mainFile);
        if (!File.Exists(htmlPath))
            htmlPath = Directory.GetFiles(appDir, "index.html", SearchOption.AllDirectories).FirstOrDefault() ?? htmlPath;

        if (!File.Exists(htmlPath)) return;

        var html = await File.ReadAllTextAsync(htmlPath, ct).ConfigureAwait(false);
        var injection = string.Empty;

        if (!string.IsNullOrWhiteSpace(options.CustomCss))
        {
            await File.WriteAllTextAsync(Path.Combine(appDir, "a2w-custom.css"), options.CustomCss, ct).ConfigureAwait(false);
            injection += "\n<link rel=\"stylesheet\" href=\"a2w-custom.css\" />";
        }

        if (!string.IsNullOrWhiteSpace(options.CustomScript))
        {
            await File.WriteAllTextAsync(Path.Combine(appDir, "a2w-custom.js"), options.CustomScript, ct).ConfigureAwait(false);
            injection += "\n<script src=\"a2w-custom.js\" defer></script>";
        }

        if (string.IsNullOrEmpty(injection)) return;

        var headClose = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        html = headClose >= 0
            ? html.Insert(headClose, injection + "\n")
            : html + injection;

        await File.WriteAllTextAsync(htmlPath, html, ct).ConfigureAwait(false);
    }
}

public sealed class PackageInstallCoordinator
{
    private readonly IWebOsDeviceEngine _engine;
    private readonly IReadOnlyList<IPackagePatcher> _patchers;
    private readonly HttpClient _http;

    public PackageInstallCoordinator(
        IWebOsDeviceEngine engine,
        IEnumerable<IPackagePatcher>? patchers = null,
        HttpClient? http = null)
    {
        _engine = engine;
        _patchers = (patchers ?? [new PackageIdPatcher(), new AppTitlePatcher(), new WebAssetPatcher()]).ToList();
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(WebOsConstants.Defaults.UserAgent);
    }

    public async Task<InstallResult> InstallCatalogEntryAsync(
        WebOsDevice device,
        AppCatalogEntry entry,
        PackagePatchOptions? patchOptions = null,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(entry.DownloadUrl))
            return new InstallResult(false, entry.Id, "Catalog entry has no downloadable .ipk URL.");

        var tempDir = Path.Combine(Path.GetTempPath(), $"a2w_dl_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var downloadedPath = Path.Combine(tempDir, $"{SanitizeFileName(entry.Id)}.ipk");

        try
        {
            progress?.Report(new InstallProgress(InstallStage.Downloading, 5, $"Downloading {entry.Title}..."));
            await DownloadFileAsync(entry.DownloadUrl, downloadedPath, progress, ct).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(entry.ExpectedSha256))
            {
                progress?.Report(new InstallProgress(InstallStage.Verifying, 35, "Verifying SHA-256 package integrity..."));
                var actual = await IpkPackage.ComputeSha256Async(downloadedPath, ct).ConfigureAwait(false);
                if (!string.Equals(actual, entry.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return new InstallResult(
                        false,
                        entry.Id,
                        $"SHA-256 mismatch! Expected {entry.ExpectedSha256}, got {actual}.");
                }
            }

            return await InstallLocalIpkAsync(device, downloadedPath, patchOptions, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    public async Task<InstallResult> InstallLocalIpkAsync(
        WebOsDevice device,
        string localIpkPath,
        PackagePatchOptions? patchOptions = null,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        var ipkToInstall = localIpkPath;
        string? patchedTempPath = null;

        try
        {
            if (patchOptions is { HasAnyPatch: true })
            {
                progress?.Report(new InstallProgress(InstallStage.Patching, 40, "Applying package patches..."));
                patchedTempPath = Path.Combine(Path.GetTempPath(), $"a2w_patched_{Guid.NewGuid():N}.ipk");
                ipkToInstall = await IpkPackage.PatchAndRepackAsync(
                    localIpkPath,
                    patchedTempPath,
                    _patchers,
                    patchOptions,
                    ct).ConfigureAwait(false);
            }

            var info = IpkPackage.ReadInfo(ipkToInstall);
            return await _engine.InstallIpkAsync(device, ipkToInstall, info.AppId, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            if (patchedTempPath is not null)
            {
                try { File.Delete(patchedTempPath); } catch { }
            }
        }
    }

    private async Task DownloadFileAsync(
        string url,
        string destination,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var total = resp.Content.Headers.ContentLength ?? -1;
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = File.Create(destination);

        var buf = new byte[64 * 1024];
        long readTotal = 0;
        int n;
        while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
            readTotal += n;
            if (total > 0)
            {
                var pct = 5 + (int)Math.Clamp(readTotal * 28.0 / total, 0, 28);
                progress?.Report(new InstallProgress(
                    InstallStage.Downloading,
                    pct,
                    $"Downloading... {readTotal / 1024} / {total / 1024} KB"));
            }
        }
    }

    private static string SanitizeFileName(string name) =>
        string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
}
