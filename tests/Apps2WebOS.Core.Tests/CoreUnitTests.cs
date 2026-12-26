using System.Text;
using Apps2WebOS.Core.Catalog;
using Apps2WebOS.Core.Interfaces;
using Apps2WebOS.Core.Packaging;
using Apps2WebOS.Core.Remote;
using Xunit;

namespace Apps2WebOS.Core.Tests;

public class CoreUnitTests
{
    [Fact]
    public void ArArchive_RoundTripsOddAndEvenEntries()
    {
        var entries = new[]
        {
            new ArEntry("debian-binary", Encoding.ASCII.GetBytes("2.0\n")),
            new ArEntry("odd.bin", new byte[] { 1, 2, 3, 4, 5 }),
            new ArEntry("even.bin", new byte[] { 9, 8, 7, 6 })
        };

        using var ms = new MemoryStream();
        ArArchive.Write(ms, entries);
        ms.Position = 0;

        var read = ArArchive.Read(ms);
        Assert.Equal(3, read.Count);
        Assert.Equal("debian-binary", read[0].Name);
        Assert.Equal(entries[1].Data, read[1].Data);
        Assert.Equal(entries[2].Data, read[2].Data);
    }

    [Fact]
    public async Task IpkPackage_CreateReadAndPatch_UpdatesManifestAndControl()
    {
        var ipkBytes = IpkPackage.CreateMinimalIpk(
            "org.example.demo",
            "Demo App",
            "1.2.3",
            "<html><head><title>Demo</title></head><body>Hello</body></html>");

        var tmpDir = Path.Combine(Path.GetTempPath(), $"a2w_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var srcPath = Path.Combine(tmpDir, "src.ipk");
            var dstPath = Path.Combine(tmpDir, "patched.ipk");
            await File.WriteAllBytesAsync(srcPath, ipkBytes);

            var origInfo = IpkPackage.ReadInfo(srcPath);
            Assert.Equal("org.example.demo", origInfo.AppId);
            Assert.Equal("Demo App", origInfo.Title);
            Assert.Equal("1.2.3", origInfo.Version);

            var patchers = new IPackagePatcher[]
            {
                new PackageIdPatcher(),
                new AppTitlePatcher(),
                new WebAssetPatcher()
            };

            var opts = new PackagePatchOptions
            {
                OverrideAppId = "org.example.demo.custom",
                OverrideTitle = "Demo Patched",
                CustomCss = "body { background: #000; }"
            };

            await IpkPackage.PatchAndRepackAsync(srcPath, dstPath, patchers, opts);

            var patchedInfo = IpkPackage.ReadInfo(dstPath);
            Assert.Equal("org.example.demo.custom", patchedInfo.AppId);
            Assert.Equal("Demo Patched", patchedInfo.Title);
            Assert.Equal("org.example.demo.custom", patchedInfo.ControlFields["Package"]);
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void WebOsCatalogService_ParsesWebOsBrewRepositoryJson()
    {
        const string sampleJson = """
        {
          "paging": { "page": 1, "count": 2, "maxPage": 1, "itemsTotal": 2, "nextUrl": null },
          "packages": [
            {
              "id": "org.jellyfin.webos",
              "title": "Jellyfin",
              "iconUri": "https://repo.webosbrew.org/apps/icons/org.jellyfin.webos.png",
              "manifest": {
                "id": "org.jellyfin.webos",
                "version": "1.2.4",
                "type": "web",
                "title": "Jellyfin",
                "appDescription": "The Free Software Media System",
                "rootRequired": false,
                "ipkUrl": "https://example.com/jellyfin.ipk",
                "ipkHash": { "sha256": "abc123" }
              }
            }
          ]
        }
        """;

        var entries = WebOsCatalogService.ParseWebOsBrewJson(sampleJson);
        Assert.Single(entries);
        Assert.Equal("org.jellyfin.webos", entries[0].Id);
        Assert.Equal("Media", entries[0].Category);
        Assert.Equal("abc123", entries[0].ExpectedSha256);
        Assert.False(entries[0].RootRequired);
    }

    [Fact]
    public void WebOsSsapClient_BuildRegisterPayload_IncludesClientKeyWhenSupplied()
    {
        var json = WebOsSsapClient.BuildRegisterPayload("a2w_1", "secret-client-key");
        Assert.Contains("\"type\":\"register\"", json);
        Assert.Contains("\"client-key\":\"secret-client-key\"", json);
        Assert.Contains("CONTROL_INPUT_TEXT", json);
    }
}
