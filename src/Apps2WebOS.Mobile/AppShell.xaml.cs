using Apps2WebOS.Mobile.Pages;

namespace Apps2WebOS.Mobile;

public partial class AppShell : Shell
{
    public AppShell(
        InstallerPage installerPage,
        InstalledAppsPage installedPage,
        RemotePage remotePage,
        TvSetupPage setupPage)
    {
        InitializeComponent();
        InstallerTab.Content = installerPage;
        InstalledTab.Content = installedPage;
        RemoteTab.Content = remotePage;
        SetupTab.Content = setupPage;
    }
}
