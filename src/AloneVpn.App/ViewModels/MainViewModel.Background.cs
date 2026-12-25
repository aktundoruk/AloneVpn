using AloneVpn.Ipc;

namespace AloneVpn.App.ViewModels;

/// <summary>
/// What changes while the window is hidden beside the clock: the service is
/// asked far less often (only the icon's text depends on the answer), and the
/// one-minute chart, which needs a sample a second, starts over when the
/// window comes back.
/// </summary>
public partial class MainViewModel
{
    private static readonly TimeSpan VisibleInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan HiddenInterval = TimeSpan.FromSeconds(5);

    private bool _windowVisible = true;

    /// <summary>The connection in a few words, for the icon beside the clock.</summary>
    public string TrayText
    {
        get
        {
            if (!ServiceAvailable)
                return "AloneVpn: servis çalışmıyor";
            return Status?.Phase switch
            {
                TunnelPhase.Connected => IsAllTraffic
                    ? $"AloneVpn: bağlı ({Status.ProfileName}, tüm trafik)"
                    : $"AloneVpn: bağlı ({Status.ProfileName})",
                TunnelPhase.Connecting or TunnelPhase.Reconnecting => "AloneVpn: bağlanıyor…",
                TunnelPhase.Disconnecting => "AloneVpn: bağlantı kesiliyor…",
                _ => "AloneVpn: bağlı değil",
            };
        }
    }

    /// <summary>The connection as the icon beside the clock marks it.</summary>
    public TrayState TrayState => !ServiceAvailable
        ? TrayState.Off
        : Status?.Phase switch
        {
            TunnelPhase.Connected => TrayState.On,
            TunnelPhase.Connecting or TunnelPhase.Reconnecting or TunnelPhase.Disconnecting => TrayState.Busy,
            _ => TrayState.Off,
        };

    /// <summary>The user has a connection going or coming: what the on/off switch of the small panel shows.</summary>
    public bool IsTunnelWanted => ServiceAvailable && Status is { Phase: not TunnelPhase.Disconnected };

    /// <summary>The line under the status in the small panel: where to, or what is in the way.</summary>
    public string PanelDetail
    {
        get
        {
            if (!ServiceAvailable)
                return "Arka plan servisi yanıt vermiyor.";
            if (Status is null)
                return "";
            if (Status.Phase == TunnelPhase.Reconnecting)
                return Status.RedirectorActive
                    ? $"{Status.ProfileName} · bağlantı koptu; seçili uygulamalar VPN geri gelene kadar bağlantısız"
                    : $"{Status.ProfileName} · bağlantı koptu, yeniden kuruluyor";
            if (Status.Phase != TunnelPhase.Disconnected)
                return Status.ProfileName ?? "";
            if (Status.LastError is { } error)
                return error;
            return SelectedProfile is { } server ? server.Name : "Önce bir VPN sunucusu ekleyin.";
        }
    }

    private bool _panelOpen;

    /// <summary>Called when the window is hidden or shown again.</summary>
    internal void SetWindowVisible(bool visible)
    {
        if (_windowVisible == visible)
            return;
        _windowVisible = visible;
        UseInterval();
        if (!visible)
            return;

        _downTrend.Clear();
        TrendPoints = [];
        _ = RefreshAsync(); // show the present state at once, not in up to five seconds
    }

    /// <summary>The small panel at the icon shows live figures too, so while it is open the service is asked as often as for the window.</summary>
    internal void SetPanelOpen(bool open)
    {
        if (_panelOpen == open)
            return;
        _panelOpen = open;
        UseInterval();
        if (open)
            _ = RefreshAsync();
    }

    private void UseInterval()
    {
        if (_timer is not null)
            _timer.Interval = _windowVisible || _panelOpen ? VisibleInterval : HiddenInterval;
    }
}
