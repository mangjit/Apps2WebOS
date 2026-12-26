namespace Apps2WebOS.Core;

public static class WebOsConstants
{
    public static class Ports
    {
        public const int DevModeSsh = 9922;
        public const int DevModeKeyServer = 9991;
        public const int RootSsh = 22;
        public const int SsapWs = 3000;
        public const int SsapWss = 3001;
        public const int SsdpMulticast = 1900;
    }

    public static class Endpoints
    {
        public const string WebOsBrewRepoUrl = "https://repo.webosbrew.org/api/apps.json";
        public const string AwesomeWebOsRepoUrl = "https://tolgakurtuluss.github.io/awesome-webos/apps.json";
        public const string DevModeResetUrlTemplate = "https://developer.lge.com/secure/ResetDevModeSession.dev?sessionToken={0}";
        public const string DevModeKeyPath = "/webos_rsa";
        public const string SsdpMulticastAddress = "239.255.255.250";
        public const string SsdpWebOsSearchTarget = "urn:lge-com:service:webos-second-screen:1";
    }

    public static class Paths
    {
        public const string DevModeTempDir = "/media/developer/temp";
        public const string RootTempDir = "/tmp";
        public const string DevModeSessionTokenFile = "/var/luna/preferences/devmode_enabled";
    }

    public static class Users
    {
        public const string DevMode = "prisoner";
        public const string Root = "root";
    }

    public static class Defaults
    {
        public const string UserAgent = "Apps2WebOS/1.0";
        public const int HttpTimeoutSeconds = 20;
        public const int SshTimeoutSeconds = 15;
        public const int NetworkScanTimeoutMs = 1200;
    }
}
