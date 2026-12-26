using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using Apps2WebOS.Core.Interfaces;
using Apps2WebOS.Core.Models;

namespace Apps2WebOS.Core.Discovery;

public sealed class WebOsNetworkService : INetworkDiscoveryService
{
    private static readonly string[] VpnAdapterTokens =
    [
        "vpn", "wireguard", "wintun", "tap-windows", "openvpn",
        "tailscale", "zerotier", "hamachi", "nordlynx", "mullvad",
        "proton", "expressvpn", "surfshark", "cloudflare", "tun", "wg"
    ];

    private readonly HttpClient _http;

    public WebOsNetworkService(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    }

    public async Task<IReadOnlyList<DiscoveredWebOsTv>> DiscoverAsync(
        TimeSpan? timeout = null,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        var listenWindow = timeout ?? TimeSpan.FromSeconds(3.5);
        var foundLocations = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        status?.Report("Sending SSDP discovery broadcast for LG webOS TVs...");

        await SendSsdpSearchAsync(WebOsConstants.Endpoints.SsdpWebOsSearchTarget, listenWindow, foundLocations, ct)
            .ConfigureAwait(false);

        if (foundLocations.IsEmpty)
        {
            status?.Report("No direct webOS SSDP replies; widening SSDP query...");
            await SendSsdpSearchAsync("ssdp:all", TimeSpan.FromSeconds(2), foundLocations, ct)
                .ConfigureAwait(false);
        }

        var results = new ConcurrentBag<DiscoveredWebOsTv>();
        await Parallel.ForEachAsync(foundLocations, ct, async (kvp, token) =>
        {
            var ip = kvp.Key;
            var location = kvp.Value;
            var (friendly, model, usn) = await FetchSsdpDeviceInfoAsync(location, token).ConfigureAwait(false);
            var probed = await ProbeHostWithMetaAsync(ip, friendly, model, usn, token).ConfigureAwait(false);
            if (probed is not null)
                results.Add(probed);
        }).ConfigureAwait(false);

        status?.Report($"Discovery complete. Found {results.Count} LG webOS TV(s).");
        return results.OrderBy(r => r.FriendlyName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<DiscoveredWebOsTv?> ProbeHostAsync(string ipAddress, CancellationToken ct = default)
    {
        if (!IPAddress.TryParse(ipAddress?.Trim(), out _))
            return null;

        return await ProbeHostWithMetaAsync(ipAddress.Trim(), null, null, null, ct).ConfigureAwait(false);
    }

    public static IReadOnlyList<IPAddress> GetLocalLanAddresses()
    {
        var list = new List<IPAddress>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                var desc = $"{ni.Name} {ni.Description}".ToLowerInvariant();
                if (VpnAdapterTokens.Any(t => desc.Contains(t, StringComparison.Ordinal))) continue;

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        list.Add(ua.Address);
                }
            }
        }
        catch { }

        return list;
    }

    private async Task<DiscoveredWebOsTv?> ProbeHostWithMetaAsync(
        string ip,
        string? friendlyName,
        string? modelName,
        string? usn,
        CancellationToken ct)
    {
        var ssapWsTask = IsTcpPortOpenAsync(ip, WebOsConstants.Ports.SsapWs, ct);
        var ssapWssTask = IsTcpPortOpenAsync(ip, WebOsConstants.Ports.SsapWss, ct);
        var devSshTask = IsTcpPortOpenAsync(ip, WebOsConstants.Ports.DevModeSsh, ct);
        var keyServerTask = IsTcpPortOpenAsync(ip, WebOsConstants.Ports.DevModeKeyServer, ct);
        var rootSshTask = IsTcpPortOpenAsync(ip, WebOsConstants.Ports.RootSsh, ct);

        await Task.WhenAll(ssapWsTask, ssapWssTask, devSshTask, keyServerTask, rootSshTask).ConfigureAwait(false);

        var ssapOpen = ssapWsTask.Result || ssapWssTask.Result;
        var devSshOpen = devSshTask.Result;
        var keyServerOpen = keyServerTask.Result;
        var rootSshOpen = rootSshTask.Result;

        if (!ssapOpen && !devSshOpen && !keyServerOpen && !rootSshOpen && string.IsNullOrWhiteSpace(friendlyName))
            return null;

        return new DiscoveredWebOsTv(
            IpAddress: ip,
            FriendlyName: string.IsNullOrWhiteSpace(friendlyName) ? $"LG webOS TV ({ip})" : friendlyName,
            ModelName: modelName,
            Usn: usn,
            MacAddress: null,
            SsapReachable: ssapOpen,
            DevModeSshOpen: devSshOpen,
            DevModeKeyServerOpen: keyServerOpen,
            RootSshOpen: rootSshOpen);
    }

    private static async Task SendSsdpSearchAsync(
        string searchTarget,
        TimeSpan listenWindow,
        ConcurrentDictionary<string, string> foundLocations,
        CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

            var request =
                "M-SEARCH * HTTP/1.1\r\n" +
                $"HOST: {WebOsConstants.Endpoints.SsdpMulticastAddress}:{WebOsConstants.Ports.SsdpMulticast}\r\n" +
                "MAN: \"ssdp:discover\"\r\n" +
                "MX: 2\r\n" +
                $"ST: {searchTarget}\r\n" +
                "\r\n";

            var bytes = Encoding.ASCII.GetBytes(request);
            var multicastEp = new IPEndPoint(
                IPAddress.Parse(WebOsConstants.Endpoints.SsdpMulticastAddress),
                WebOsConstants.Ports.SsdpMulticast);

            await udp.SendAsync(bytes, bytes.Length, multicastEp).ConfigureAwait(false);
            // Send twice to mitigate UDP packet loss on Wi-Fi
            await Task.Delay(150, ct).ConfigureAwait(false);
            await udp.SendAsync(bytes, bytes.Length, multicastEp).ConfigureAwait(false);

            using var windowCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            windowCts.CancelAfter(listenWindow);

            while (!windowCts.IsCancellationRequested)
            {
                try
                {
                    var resp = await udp.ReceiveAsync(windowCts.Token).ConfigureAwait(false);
                    var text = Encoding.UTF8.GetString(resp.Buffer);
                    var isLg =
                        text.Contains("webOS", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("lge-com", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("LG Electronics", StringComparison.OrdinalIgnoreCase);

                    if (!isLg) continue;

                    var ip = resp.RemoteEndPoint.Address.ToString();
                    var location = ParseHeader(text, "LOCATION") ?? string.Empty;
                    foundLocations.TryAdd(ip, location);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        catch
        {
            // Ignore multicast errors on restricted networks
        }
    }

    private async Task<(string? FriendlyName, string? ModelName, string? Usn)> FetchSsdpDeviceInfoAsync(
        string location,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(location) || !Uri.TryCreate(location, UriKind.Absolute, out _))
            return (null, null, null);

        try
        {
            var xml = await _http.GetStringAsync(location, ct).ConfigureAwait(false);
            var doc = XDocument.Parse(xml);
            var friendly = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "friendlyName")?.Value?.Trim();
            var model = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "modelName")?.Value?.Trim();
            var udn = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "UDN")?.Value?.Trim();
            return (friendly, model, udn);
        }
        catch
        {
            return (null, null, null);
        }
    }

    private static async Task<bool> IsTcpPortOpenAsync(string ip, int port, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(WebOsConstants.Defaults.NetworkScanTimeoutMs);
            await client.ConnectAsync(ip, port, timeoutCts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static string? ParseHeader(string raw, string headerName)
    {
        foreach (var line in raw.Split('\n'))
        {
            var idx = line.IndexOf(':');
            if (idx <= 0) continue;
            if (line[..idx].Trim().Equals(headerName, StringComparison.OrdinalIgnoreCase))
                return line[(idx + 1)..].Trim();
        }
        return null;
    }
}
