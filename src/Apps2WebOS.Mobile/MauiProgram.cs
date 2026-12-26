using Apps2WebOS.Core.Catalog;
using Apps2WebOS.Core.Discovery;
using Apps2WebOS.Core.Interfaces;
using Apps2WebOS.Core.Packaging;
using Apps2WebOS.Core.Remote;
using Apps2WebOS.Core.Storage;
using Apps2WebOS.Core.Transport;
using Apps2WebOS.Mobile.Pages;
using Apps2WebOS.Mobile.Services;
using Microsoft.Extensions.Logging;

namespace Apps2WebOS.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

#if DEBUG
        builder.Logging.AddDebug();
#endif

        var appData = FileSystem.AppDataDirectory;

        builder.Services.AddSingleton(new SavedTvStore(appData));
        builder.Services.AddSingleton<IRemoteCredentialStore, PreferencesRemoteCredentialStore>();
        builder.Services.AddSingleton<INetworkDiscoveryService, WebOsNetworkService>();
        builder.Services.AddSingleton<WebOsKeyFetcher>();
        builder.Services.AddSingleton<IWebOsDeviceEngine, SshWebOsEngine>();
        builder.Services.AddSingleton(sp => new PackageInstallCoordinator(sp.GetRequiredService<IWebOsDeviceEngine>()));
        builder.Services.AddSingleton(_ => new WebOsCatalogService(cacheDirectory: appData));
        builder.Services.AddSingleton<WebOsSsapClient>();
        builder.Services.AddSingleton<MobileSessionState>();

        builder.Services.AddSingleton<InstallerPage>();
        builder.Services.AddSingleton<InstalledAppsPage>();
        builder.Services.AddSingleton<RemotePage>();
        builder.Services.AddSingleton<TvSetupPage>();
        builder.Services.AddSingleton<AppShell>();

        return builder.Build();
    }
}
