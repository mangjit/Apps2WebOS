using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Apps2WebOS.Core.Interfaces;
using Apps2WebOS.Core.Models;

namespace Apps2WebOS.Core.Packaging;

public static class IpkPackage
{
    public static IpkPackageInfo ReadInfo(string ipkPath)
    {
        using var fs = File.OpenRead(ipkPath);
        return ReadInfo(fs);
    }

    public static IpkPackageInfo ReadInfo(Stream ipkStream)
    {
        var entries = ArArchive.Read(ipkStream);
        var controlEntry = entries.FirstOrDefault(e => e.Name.StartsWith("control.tar", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("IPK is missing control.tar.gz.");
        var dataEntry = entries.FirstOrDefault(e => e.Name.StartsWith("data.tar", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("IPK is missing data.tar.gz.");

        var controlText = ReadSingleTextFromTarGz(controlEntry.Data, name =>
            name.Equals("control", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("/control", StringComparison.OrdinalIgnoreCase));

        var controlFields = ParseControlFile(controlText ?? string.Empty);

        var appInfoText = ReadSingleTextFromTarGz(dataEntry.Data, name =>
            name.EndsWith("/appinfo.json", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("appinfo.json", StringComparison.OrdinalIgnoreCase));

        string appId = controlFields.GetValueOrDefault("Package") ?? string.Empty;
        string version = controlFields.GetValueOrDefault("Version") ?? "0.0.0";
        string title = appId;
        string type = "web";
        string? main = null;
        string? vendor = null;
        string? icon = null;
        string arch = controlFields.GetValueOrDefault("Architecture") ?? "all";

        if (!string.IsNullOrWhiteSpace(appInfoText))
        {
            using var doc = JsonDocument.Parse(appInfoText);
            var root = doc.RootElement;
            appId = GetStr(root, "id") ?? appId;
            version = GetStr(root, "version") ?? version;
            title = GetStr(root, "title") ?? title;
            type = GetStr(root, "type") ?? type;
            main = GetStr(root, "main");
            vendor = GetStr(root, "vendor");
            icon = GetStr(root, "icon");
        }

        if (string.IsNullOrWhiteSpace(appId))
            throw new InvalidDataException("Could not determine webOS app ID from control or appinfo.json.");

        return new IpkPackageInfo(appId, version, title, type, main, vendor, icon, arch, controlFields);
    }

    public static async Task<string> PatchAndRepackAsync(
        string sourceIpkPath,
        string outputIpkPath,
        IEnumerable<IPackagePatcher> patchers,
        PackagePatchOptions options,
        CancellationToken ct = default)
    {
        var info = ReadInfo(sourceIpkPath);
        var activePatchers = patchers.Where(p => p.CanPatch(info, options)).ToList();
        if (activePatchers.Count == 0)
        {
            if (!string.Equals(sourceIpkPath, outputIpkPath, StringComparison.Ordinal))
                File.Copy(sourceIpkPath, outputIpkPath, overwrite: true);
            return outputIpkPath;
        }

        List<ArEntry> entries;
        using (var srcFs = File.OpenRead(sourceIpkPath))
            entries = ArArchive.Read(srcFs).ToList();
        var debianEntry = entries.FirstOrDefault(e => e.Name.Equals("debian-binary", StringComparison.OrdinalIgnoreCase))
            ?? new ArEntry("debian-binary", Encoding.ASCII.GetBytes("2.0\n"));
        var controlEntry = entries.First(e => e.Name.StartsWith("control.tar", StringComparison.OrdinalIgnoreCase));
        var dataEntry = entries.First(e => e.Name.StartsWith("data.tar", StringComparison.OrdinalIgnoreCase));

        var workDir = Path.Combine(Path.GetTempPath(), $"a2w_patch_{Guid.NewGuid():N}");
        var dataDir = Path.Combine(workDir, "data");
        var controlDir = Path.Combine(workDir, "control");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(controlDir);

        try
        {
            ExtractTarGz(controlEntry.Data, controlDir);
            ExtractTarGz(dataEntry.Data, dataDir);

            foreach (var patcher in activePatchers)
            {
                ct.ThrowIfCancellationRequested();
                await patcher.PatchAsync(dataDir, info, options, ct).ConfigureAwait(false);
            }

            // Keep Debian control Package field in sync if appinfo.json ID changed
            var newAppInfoPath = FindAppInfoFile(dataDir);
            if (newAppInfoPath is not null)
            {
                var node = JsonNode.Parse(await File.ReadAllTextAsync(newAppInfoPath, ct).ConfigureAwait(false))?.AsObject();
                var updatedId = node?["id"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(updatedId) && !string.Equals(updatedId, info.AppId, StringComparison.Ordinal))
                {
                    var controlFile = Directory.GetFiles(controlDir, "control", SearchOption.AllDirectories).FirstOrDefault();
                    if (controlFile is not null)
                    {
                        var lines = await File.ReadAllLinesAsync(controlFile, ct).ConfigureAwait(false);
                        for (var i = 0; i < lines.Length; i++)
                        {
                            if (lines[i].StartsWith("Package:", StringComparison.OrdinalIgnoreCase))
                                lines[i] = $"Package: {updatedId}";
                        }
                        await File.WriteAllLinesAsync(controlFile, lines, ct).ConfigureAwait(false);
                    }
                }
            }

            var newControlTarGz = CreateTarGz(controlDir);
            var newDataTarGz = CreateTarGz(dataDir);

            Directory.CreateDirectory(Path.GetDirectoryName(outputIpkPath)!);
            using var outFs = File.Create(outputIpkPath);
            ArArchive.Write(outFs,
            [
                debianEntry,
                new ArEntry("control.tar.gz", newControlTarGz),
                new ArEntry("data.tar.gz", newDataTarGz)
            ]);

            return outputIpkPath;
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    public static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var fs = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string? FindAppInfoFile(string extractedDataRoot) =>
        Directory.GetFiles(extractedDataRoot, "appinfo.json", SearchOption.AllDirectories).FirstOrDefault();

    public static byte[] CreateMinimalIpk(string appId, string title, string version, string indexHtmlContent)
    {
        var workDir = Path.Combine(Path.GetTempPath(), $"a2w_min_{Guid.NewGuid():N}");
        var controlDir = Path.Combine(workDir, "control");
        var appDir = Path.Combine(workDir, "data", "usr", "palm", "applications", appId);
        Directory.CreateDirectory(controlDir);
        Directory.CreateDirectory(appDir);

        try
        {
            File.WriteAllText(
                Path.Combine(controlDir, "control"),
                $"Package: {appId}\nVersion: {version}\nSection: misc\nPriority: optional\nArchitecture: all\nMaintainer: Apps2WebOS\nDescription: {title}\n");

            var appInfo = JsonSerializer.Serialize(new
            {
                id = appId,
                version,
                vendor = "Apps2WebOS",
                type = "web",
                main = "index.html",
                title,
                icon = "icon.png"
            }, new JsonSerializerOptions { WriteIndented = true });

            File.WriteAllText(Path.Combine(appDir, "appinfo.json"), appInfo);
            File.WriteAllText(Path.Combine(appDir, "index.html"), indexHtmlContent);

            using var ms = new MemoryStream();
            ArArchive.Write(ms,
            [
                new ArEntry("debian-binary", Encoding.ASCII.GetBytes("2.0\n")),
                new ArEntry("control.tar.gz", CreateTarGz(controlDir)),
                new ArEntry("data.tar.gz", CreateTarGz(Path.Combine(workDir, "data")))
            ]);
            return ms.ToArray();
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    private static string? ReadSingleTextFromTarGz(byte[] tarGzBytes, Func<string, bool> predicate)
    {
        using var ms = new MemoryStream(tarGzBytes);
        using var gz = new GZipStream(ms, CompressionMode.Decompress);
        using var reader = new TarReader(gz);
        while (reader.GetNextEntry() is { } entry)
        {
            if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                var norm = entry.Name.Replace('\\', '/').TrimStart('.', '/');
                if (predicate(norm) && entry.DataStream is not null)
                {
                    using var sr = new StreamReader(entry.DataStream, Encoding.UTF8);
                    return sr.ReadToEnd();
                }
            }
        }
        return null;
    }

    private static void ExtractTarGz(byte[] tarGzBytes, string destDir)
    {
        var fullDest = Path.GetFullPath(destDir);
        using var ms = new MemoryStream(tarGzBytes);
        using var gz = new GZipStream(ms, CompressionMode.Decompress);
        using var reader = new TarReader(gz);

        while (reader.GetNextEntry() is { } entry)
        {
            var rel = entry.Name.Replace('\\', '/').TrimStart('.', '/');
            if (string.IsNullOrWhiteSpace(rel)) continue;

            var targetPath = Path.GetFullPath(Path.Combine(fullDest, rel));
            if (!targetPath.StartsWith(fullDest, StringComparison.Ordinal))
                throw new InvalidDataException($"Tar entry escapes target directory: {entry.Name}");

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(targetPath);
            }
            else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                using var outFs = File.Create(targetPath);
                entry.DataStream?.CopyTo(outFs);
            }
        }
    }

    private static byte[] CreateTarGz(string sourceDir)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        using (var writer = new TarWriter(gz, TarEntryFormat.Ustar, leaveOpen: true))
        {
            var rootLen = sourceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length + 1;
            foreach (var dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories).OrderBy(d => d, StringComparer.Ordinal))
            {
                var rel = "./" + dir[rootLen..].Replace('\\', '/') + "/";
                writer.WriteEntry(new UstarTarEntry(TarEntryType.Directory, rel));
            }

            foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
            {
                var rel = "./" + file[rootLen..].Replace('\\', '/');
                writer.WriteEntry(file, rel);
            }
        }
        return ms.ToArray();
    }

    private static Dictionary<string, string> ParseControlFile(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            var idx = line.IndexOf(':');
            if (idx <= 0) continue;
            var key = line[..idx].Trim();
            var val = line[(idx + 1)..].Trim();
            map[key] = val;
        }
        return map;
    }

    private static string? GetStr(JsonElement root, string prop) =>
        root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
}
