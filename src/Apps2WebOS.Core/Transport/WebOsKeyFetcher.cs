using System.Text;
using Renci.SshNet;

namespace Apps2WebOS.Core.Transport;

public sealed class WebOsKeyFetcher
{
    private readonly HttpClient _http;

    public WebOsKeyFetcher(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    }

    /// <summary>
    /// Downloads the Dev Mode RSA private key from http://&lt;tvIp&gt;:9991/webos_rsa
    /// and validates that the supplied passphrase unlocks it.
    /// </summary>
    public async Task<string> FetchAndValidateDevModeKeyAsync(
        string tvIp,
        string passphrase,
        int keyServerPort = WebOsConstants.Ports.DevModeKeyServer,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tvIp))
            throw new ArgumentException("TV IP address is required.", nameof(tvIp));

        var trimmedPassphrase = passphrase?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmedPassphrase))
            throw new ArgumentException("Developer Mode passphrase is required.", nameof(passphrase));

        var uri = new Uri($"http://{tvIp.Trim()}:{keyServerPort}{WebOsConstants.Endpoints.DevModeKeyPath}");
        string pem;
        try
        {
            using var resp = await _http.GetAsync(uri, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    $"Key Server returned HTTP {(int)resp.StatusCode}. Open the Developer Mode app on your LG TV and enable 'Key Server'.");
            }

            pem = (await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException(
                $"Could not reach Key Server at {uri}. Ensure your phone and LG TV are on the same Wi-Fi and 'Key Server' is ON in the LG Developer Mode app.",
                ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException(
                $"Timed out connecting to Key Server at {uri}. Verify TV IP and that 'Key Server' is enabled.",
                ex);
        }

        if (!pem.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("TV Key Server did not return a valid PEM private key.");
        }

        ValidatePrivateKey(pem, trimmedPassphrase);
        return pem;
    }

    public static void ValidatePrivateKey(string pem, string? passphrase)
    {
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(pem));
        try
        {
            using var _ = string.IsNullOrEmpty(passphrase)
                ? new PrivateKeyFile(ms)
                : new PrivateKeyFile(ms, passphrase);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "The downloaded webos_rsa key could not be unlocked with that passphrase. Double-check the 6-character passphrase shown in the LG Developer Mode app (case-sensitive).",
                ex);
        }
    }
}
