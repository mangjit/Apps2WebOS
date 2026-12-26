using Apps2WebOS.Core.Remote;
using Apps2WebOS.Mobile.Services;

namespace Apps2WebOS.Mobile.Pages;

public partial class RemotePage : ContentPage
{
    private readonly MobileSessionState _session;
    private readonly WebOsSsapClient _remote;
    private bool _muted;
    private double _lastPanX;
    private double _lastPanY;

    public RemotePage(MobileSessionState session, WebOsSsapClient remote)
    {
        InitializeComponent();
        _session = session;
        _remote = remote;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _session.EnsureLoadedAsync();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (_remote.IsConnected)
        {
            RemoteStatusLabel.Text = $"Connected to {_remote.ConnectedIp}";
            ConnectButton.Text = "Disconnect";
        }
        else
        {
            RemoteStatusLabel.Text = _session.ActiveDevice is null
                ? "No TV selected"
                : $"Ready to pair with {_session.ActiveDevice.IpAddress}";
            ConnectButton.Text = "Connect";
        }
    }

    private async void OnConnectClicked(object? sender, EventArgs e)
    {
        if (_remote.IsConnected)
        {
            await _remote.DisconnectAsync();
            UpdateStatus();
            return;
        }

        var tv = _session.ActiveDevice;
        if (tv is null)
        {
            await DisplayAlertAsync("No TV Selected", "Add or discover your LG TV in the TV Setup tab first.", "OK");
            return;
        }

        try
        {
            ConnectButton.IsEnabled = false;
            RemoteStatusLabel.Text = "Accept the pairing prompt on your TV...";
            var key = await _remote.ConnectAsync(tv.IpAddress, tv.SsapClientKey, tv.UseSecureSsap);
            tv.SsapClientKey = key;
            await _session.UpsertAndSelectDeviceAsync(tv);
            await _remote.ShowToastAsync("Apps2WebOS Remote connected!");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("SSAP Connection Failed", ex.Message, "OK");
        }
        finally
        {
            ConnectButton.IsEnabled = true;
            UpdateStatus();
        }
    }

    private async void OnKeyClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string key }) return;
        await RunRemoteCommandAsync(() => _remote.SendButtonAsync(key));
    }

    private async void OnVolUpClicked(object? sender, EventArgs e) =>
        await RunRemoteCommandAsync(() => _remote.VolumeUpAsync());

    private async void OnVolDownClicked(object? sender, EventArgs e) =>
        await RunRemoteCommandAsync(() => _remote.VolumeDownAsync());

    private async void OnMuteClicked(object? sender, EventArgs e)
    {
        _muted = !_muted;
        await RunRemoteCommandAsync(() => _remote.SetMuteAsync(_muted));
    }

    private async void OnPowerOffClicked(object? sender, EventArgs e)
    {
        if (await DisplayAlertAsync("Power Off", "Turn off your LG TV?", "Turn Off", "Cancel"))
            await RunRemoteCommandAsync(() => _remote.TurnOffAsync());
    }

    private async void OnSendTextClicked(object? sender, EventArgs e)
    {
        var txt = TextInput.Text;
        if (string.IsNullOrEmpty(txt)) return;
        await RunRemoteCommandAsync(async () =>
        {
            await _remote.InsertTextAsync(txt);
            TextInput.Text = string.Empty;
        });
    }

    private async void OnSendEnterClicked(object? sender, EventArgs e) =>
        await RunRemoteCommandAsync(() => _remote.SendEnterKeyAsync());

    private async void OnTouchpadPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (!_remote.IsConnected) return;

        switch (e.StatusType)
        {
            case GestureStatus.Started:
                _lastPanX = 0;
                _lastPanY = 0;
                break;
            case GestureStatus.Running:
                var dx = (int)Math.Round((e.TotalX - _lastPanX) * 2.2);
                var dy = (int)Math.Round((e.TotalY - _lastPanY) * 2.2);
                _lastPanX = e.TotalX;
                _lastPanY = e.TotalY;
                if (dx != 0 || dy != 0)
                {
                    try { await _remote.MoveCursorAsync(dx, dy); } catch { }
                }
                break;
        }
    }

    private async void OnTouchpadTapped(object? sender, TappedEventArgs e) =>
        await RunRemoteCommandAsync(() => _remote.ClickPointerAsync());

    private async Task RunRemoteCommandAsync(Func<Task> action)
    {
        if (!_remote.IsConnected)
        {
            await DisplayAlertAsync("Not Connected", "Tap Connect first to pair with your LG TV.", "OK");
            return;
        }

        try
        {
            await action();
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Remote Error", ex.Message, "OK");
            UpdateStatus();
        }
    }
}
