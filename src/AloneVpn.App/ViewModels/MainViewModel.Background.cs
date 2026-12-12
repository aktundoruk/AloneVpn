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

    /// <summary>Called when the window is hidden or shown again.</summary>
    internal void SetWindowVisible(bool visible)
    {
        if (_windowVisible == visible)
            return;
        _windowVisible = visible;
        if (_timer is not null)
            _timer.Interval = visible ? VisibleInterval : HiddenInterval;
        if (!visible)
            return;

        _downTrend.Clear();
        TrendPoints = [];
        _ = RefreshAsync(); // show the present state at once, not in up to five seconds
    }
}
