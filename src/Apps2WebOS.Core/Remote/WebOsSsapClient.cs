using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Apps2WebOS.Core.Interfaces;

namespace Apps2WebOS.Core.Remote;

/// <summary>
/// LG webOS SSAP WebSocket remote control client (ws://:3000 & wss://:3001)
/// supporting pairing, pointer-socket D-Pad/media buttons, IME live typing, and app launching.
/// </summary>
public sealed class WebOsSsapClient : IAsyncDisposable
{
    private static readonly string[] DefaultPermissions =
    [
        "LAUNCH", "LAUNCH_WEBAPP", "APP_TO_APP", "CLOSE", "TEST_OPEN", "TEST_PROTECTED",
        "CONTROL_AUDIO", "CONTROL_DISPLAY", "CONTROL_INPUT_JOYSTICK", "CONTROL_INPUT_MEDIA_RECORDING",
        "CONTROL_INPUT_MEDIA_PLAYBACK", "CONTROL_INPUT_TV", "CONTROL_POWER",
        "READ_APP_STATUS", "READ_CURRENT_CHANNEL", "READ_INPUT_DEVICE_LIST", "READ_NETWORK_STATE",
        "READ_RUNNING_APPS", "READ_TV_CHANNEL_LIST", "WRITE_NOTIFICATION_TOAST",
        "READ_POWER_STATE", "READ_COUNTRY_INFO", "CONTROL_INPUT_TEXT", "CONTROL_MOUSE_AND_KEYBOARD"
    ];

    private readonly IRemoteCredentialStore? _credentialStore;
    private ClientWebSocket? _mainSocket;
    private ClientWebSocket? _pointerSocket;
    private CancellationTokenSource? _receiveCts;
    private Task? _receiveTask;
    private int _nextId;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();

    public string? ConnectedIp { get; private set; }
    public string? ClientKey { get; private set; }
    public bool IsConnected => _mainSocket?.State == WebSocketState.Open;

    public event Action<string>? ClientKeyIssued;

    public WebOsSsapClient(IRemoteCredentialStore? credentialStore = null)
    {
        _credentialStore = credentialStore;
    }

    public async Task<string> ConnectAsync(
        string tvIp,
        string? existingClientKey = null,
        bool preferSecure = true,
        CancellationToken ct = default)
    {
        await DisconnectAsync().ConfigureAwait(false);

        var savedKey = existingClientKey;
        if (string.IsNullOrWhiteSpace(savedKey) && _credentialStore is not null)
            savedKey = await _credentialStore.GetClientKeyAsync(tvIp, ct).ConfigureAwait(false);

        var endpoints = preferSecure
            ? new[]
            {
                new Uri($"wss://{tvIp}:{WebOsConstants.Ports.SsapWss}"),
                new Uri($"ws://{tvIp}:{WebOsConstants.Ports.SsapWs}")
            }
            : new[]
            {
                new Uri($"ws://{tvIp}:{WebOsConstants.Ports.SsapWs}"),
                new Uri($"wss://{tvIp}:{WebOsConstants.Ports.SsapWss}")
            };

        Exception? lastErr = null;
        foreach (var uri in endpoints)
        {
            try
            {
                var ws = CreateSocket();
                await ws.ConnectAsync(uri, ct).ConfigureAwait(false);
                _mainSocket = ws;
                ConnectedIp = tvIp;
                break;
            }
            catch (Exception ex)
            {
                lastErr = ex;
            }
        }

        if (_mainSocket is null)
            throw new InvalidOperationException($"Could not connect to LG SSAP WebSocket on {tvIp}: {lastErr?.Message}", lastErr);

        _receiveCts = new CancellationTokenSource();
        _receiveTask = Task.Run(() => ReceiveLoopAsync(_receiveCts.Token));

        var registerId = NextId();
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[registerId] = tcs;

        var registerPayload = BuildRegisterPayload(registerId, savedKey);
        await SendRawAsync(_mainSocket, registerPayload, ct).ConfigureAwait(false);

        using var regCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        regCts.CancelAfter(TimeSpan.FromSeconds(45));
        using var reg = regCts.Token.Register(() => tcs.TrySetCanceled(regCts.Token));

        var response = await tcs.Task.ConfigureAwait(false);
        if (response.TryGetProperty("payload", out var payload) &&
            payload.TryGetProperty("client-key", out var keyEl) &&
            keyEl.ValueKind == JsonValueKind.String)
        {
            ClientKey = keyEl.GetString()!;
            ClientKeyIssued?.Invoke(ClientKey);
            if (_credentialStore is not null)
                await _credentialStore.SaveClientKeyAsync(tvIp, ClientKey, ct).ConfigureAwait(false);
            return ClientKey;
        }

        throw new InvalidOperationException("TV pairing completed without returning a client-key.");
    }

    public static string BuildRegisterPayload(string id, string? clientKey)
    {
        var payload = new JsonObject
        {
            ["forcePairing"] = false,
            ["pairingType"] = "PROMPT",
            ["manifest"] = new JsonObject
            {
                ["manifestVersion"] = 1,
                ["appVersion"] = "1.0.0",
                ["signed"] = new JsonObject
                {
                    ["created"] = "20260101",
                    ["appId"] = "com.apps2webos.remote",
                    ["vendorId"] = "com.apps2webos",
                    ["localizedAppNames"] = new JsonObject { [""] = "Apps2WebOS Remote" },
                    ["localizedVendorNames"] = new JsonObject { [""] = "Apps2WebOS" },
                    ["permissions"] = new JsonArray(DefaultPermissions.Select(p => JsonValue.Create(p)).ToArray())
                },
                ["permissions"] = new JsonArray(DefaultPermissions.Select(p => JsonValue.Create(p)).ToArray())
            }
        };

        if (!string.IsNullOrWhiteSpace(clientKey))
            payload["client-key"] = clientKey;

        var root = new JsonObject
        {
            ["id"] = id,
            ["type"] = "register",
            ["payload"] = payload
        };

        return root.ToJsonString();
    }

    public async Task<JsonElement> RequestAsync(string uri, object? payload = null, CancellationToken ct = default)
    {
        if (_mainSocket is null || _mainSocket.State != WebSocketState.Open)
            throw new InvalidOperationException("SSAP remote is not connected.");

        var id = NextId();
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var req = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["type"] = "request",
            ["uri"] = uri
        };
        if (payload is not null)
            req["payload"] = payload;

        await SendRawAsync(_mainSocket, JsonSerializer.Serialize(req), ct).ConfigureAwait(false);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        using var reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));

        return await tcs.Task.ConfigureAwait(false);
    }

    public async Task SendButtonAsync(string buttonName, CancellationToken ct = default)
    {
        var pointer = await EnsurePointerSocketAsync(ct).ConfigureAwait(false);
        var msg = $"type:button\nname:{buttonName.ToUpperInvariant()}\n\n";
        await SendRawAsync(pointer, msg, ct).ConfigureAwait(false);
    }

    public async Task MoveCursorAsync(int dx, int dy, bool drag = false, CancellationToken ct = default)
    {
        var pointer = await EnsurePointerSocketAsync(ct).ConfigureAwait(false);
        var msg = $"type:move\ndx:{dx}\ndy:{dy}\ndown:{(drag ? 1 : 0)}\n\n";
        await SendRawAsync(pointer, msg, ct).ConfigureAwait(false);
    }

    public async Task ClickPointerAsync(CancellationToken ct = default)
    {
        var pointer = await EnsurePointerSocketAsync(ct).ConfigureAwait(false);
        await SendRawAsync(pointer, "type:click\n\n", ct).ConfigureAwait(false);
    }

    public async Task ScrollPointerAsync(int dx, int dy, CancellationToken ct = default)
    {
        var pointer = await EnsurePointerSocketAsync(ct).ConfigureAwait(false);
        var msg = $"type:scroll\ndx:{dx}\ndy:{dy}\n\n";
        await SendRawAsync(pointer, msg, ct).ConfigureAwait(false);
    }

    public Task InsertTextAsync(string text, bool replace = false, CancellationToken ct = default) =>
        RequestAsync("ssap://com.webos.service.ime/insertText", new { text, replace = replace ? 1 : 0 }, ct);

    public Task SendEnterKeyAsync(CancellationToken ct = default) =>
        RequestAsync("ssap://com.webos.service.ime/sendEnterKey", null, ct);

    public Task DeleteCharactersAsync(int count = 1, CancellationToken ct = default) =>
        RequestAsync("ssap://com.webos.service.ime/deleteCharacters", new { count }, ct);

    public Task ShowToastAsync(string message, CancellationToken ct = default) =>
        RequestAsync("ssap://system.notifications/createToast", new { message }, ct);

    public Task LaunchAppAsync(string appId, CancellationToken ct = default) =>
        RequestAsync("ssap://system.launcher/launch", new { id = appId }, ct);

    public Task VolumeUpAsync(CancellationToken ct = default) =>
        RequestAsync("ssap://audio/volumeUp", null, ct);

    public Task VolumeDownAsync(CancellationToken ct = default) =>
        RequestAsync("ssap://audio/volumeDown", null, ct);

    public Task SetMuteAsync(bool mute, CancellationToken ct = default) =>
        RequestAsync("ssap://audio/setMute", new { mute }, ct);

    public Task TurnOffAsync(CancellationToken ct = default) =>
        RequestAsync("ssap://system/turnOff", null, ct);

    public static async Task SendWakeOnLanAsync(string macAddress, CancellationToken ct = default)
    {
        var cleaned = macAddress.Replace(":", "").Replace("-", "").Trim();
        if (cleaned.Length != 12)
            throw new ArgumentException("MAC address must be 12 hex digits (e.g. AA:BB:CC:DD:EE:FF).", nameof(macAddress));

        var macBytes = new byte[6];
        for (var i = 0; i < 6; i++)
            macBytes[i] = byte.Parse(cleaned.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        var packet = new byte[6 + 16 * 6];
        Array.Fill(packet, (byte)0xFF, 0, 6);
        for (var i = 0; i < 16; i++)
            Buffer.BlockCopy(macBytes, 0, packet, 6 + i * 6, 6);

        using var udp = new UdpClient { EnableBroadcast = true };
        await udp.SendAsync(packet, new IPEndPoint(IPAddress.Broadcast, 9), ct).ConfigureAwait(false);
    }

    private async Task<ClientWebSocket> EnsurePointerSocketAsync(CancellationToken ct)
    {
        if (_pointerSocket is { State: WebSocketState.Open })
            return _pointerSocket;

        var resp = await RequestAsync("ssap://com.webos.service.networkinput/getPointerInputSocket", null, ct)
            .ConfigureAwait(false);

        if (!resp.TryGetProperty("payload", out var payload) ||
            !payload.TryGetProperty("socketPath", out var pathEl) ||
            pathEl.GetString() is not { Length: > 0 } socketPath)
        {
            throw new InvalidOperationException("TV did not return a pointer input socketPath.");
        }

        _pointerSocket?.Dispose();
        _pointerSocket = CreateSocket();
        await _pointerSocket.ConnectAsync(new Uri(socketPath), ct).ConfigureAwait(false);
        return _pointerSocket;
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();

        while (!ct.IsCancellationRequested && _mainSocket is { State: WebSocketState.Open })
        {
            try
            {
                ms.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await _mainSocket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                var json = Encoding.UTF8.GetString(ms.ToArray());
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement.Clone();

                var type = root.TryGetProperty("type", out var tEl) ? tEl.GetString() : null;
                var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;

                // For 'register', TV first sends type="response" with pairingType="PROMPT",
                // then sends type="registered" with client-key once the user clicks Accept on TV.
                if (id is not null && _pending.TryGetValue(id, out var tcs))
                {
                    if (string.Equals(type, "error", StringComparison.OrdinalIgnoreCase))
                    {
                        _pending.TryRemove(id, out _);
                        var err = root.TryGetProperty("error", out var eEl) ? eEl.GetString() : "SSAP error";
                        tcs.TrySetException(new InvalidOperationException(err));
                    }
                    else if (string.Equals(type, "registered", StringComparison.OrdinalIgnoreCase))
                    {
                        _pending.TryRemove(id, out _);
                        tcs.TrySetResult(root);
                    }
                    else if (string.Equals(type, "response", StringComparison.OrdinalIgnoreCase))
                    {
                        var isPrompt =
                            root.TryGetProperty("payload", out var pEl) &&
                            pEl.TryGetProperty("pairingType", out _);
                        if (!isPrompt)
                        {
                            _pending.TryRemove(id, out _);
                            tcs.TrySetResult(root);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                break;
            }
        }
    }

    private static ClientWebSocket CreateSocket()
    {
        var ws = new ClientWebSocket();
        ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true; // LG TV uses self-signed local TLS cert on :3001
        return ws;
    }

    private static Task SendRawAsync(ClientWebSocket ws, string text, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private string NextId() => $"a2w_{Interlocked.Increment(ref _nextId)}";

    public async Task DisconnectAsync()
    {
        _receiveCts?.Cancel();
        if (_receiveTask is not null)
        {
            try { await _receiveTask.ConfigureAwait(false); } catch { }
            _receiveTask = null;
        }

        _pointerSocket?.Dispose();
        _pointerSocket = null;

        if (_mainSocket is not null)
        {
            try
            {
                if (_mainSocket.State == WebSocketState.Open)
                    await _mainSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).ConfigureAwait(false);
            }
            catch { }
            _mainSocket.Dispose();
            _mainSocket = null;
        }

        _pending.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        _receiveCts?.Dispose();
    }
}
