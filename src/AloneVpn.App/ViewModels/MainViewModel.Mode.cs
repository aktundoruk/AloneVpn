using AloneVpn.Ipc;
using CommunityToolkit.Mvvm.Input;

namespace AloneVpn.App.ViewModels;

/// <summary>
/// The switch between "only the listed programs" and "the whole computer".
/// The choice lives in the service, so it holds for every connection until it
/// is changed, whether from the window or from the icon beside the clock.
/// Changing it while connected makes the service rebuild the tunnel, which
/// takes a few seconds; the status the window keeps asking for shows that.
/// </summary>
public partial class MainViewModel
{
    /// <summary>False where the service cannot carry the whole machine (Linux, an older service).</summary>
    public bool CanChooseMode => Status?.FullTunnelAvailable == true;

    public bool IsAllTraffic => Status?.Mode == TunnelMode.AllTraffic;

    /// <summary>
    /// macOS cannot put programs into the tunnel one by one (see CLAUDE.md), so
    /// there the other half of the switch means "only the proxy", and the list
    /// of programs is not shown at all.
    /// </summary>
    public bool PerAppTunnelling => !OperatingSystem.IsMacOS();

    public string SelectedModeLabel => PerAppTunnelling ? "Seçili uygulamalar" : "Yalnızca proxy";

    public string SelectedModeTip => PerAppTunnelling
        ? "Yalnızca listedeki programlar VPN'i kullanır; diğer her şey normal bağlantınızdan gider."
        : "Bilgisayarınız normal bağlantısını kullanır; VPN'i yalnızca proxy ayarı olan programlar kullanır (socks5://127.0.0.1:1080).";
    public bool IsSelectedApps => !IsAllTraffic;

    /// <summary>Not while a connection is being made or ended: one change at a time.</summary>
    public bool CanSwitchMode => ServiceAvailable && Status is not null && !IsTransitioning;

    /// <summary>What pressing the other half of the switch will cost, said only when it costs something.</summary>
    public string ModeHint => Status?.Phase == TunnelPhase.Disconnected
        ? ""
        : "Değiştirince bağlantı yeniden kurulur.";

    [RelayCommand]
    private Task UseSelectedAppsAsync() => SetModeAsync(TunnelMode.SelectedApps);

    [RelayCommand]
    private Task UseAllTrafficAsync() => SetModeAsync(TunnelMode.AllTraffic);

    /// <summary>For the icon's menu, which has one tick instead of two buttons.</summary>
    [RelayCommand]
    private Task ToggleModeAsync() =>
        SetModeAsync(IsAllTraffic ? TunnelMode.SelectedApps : TunnelMode.AllTraffic);

    private Task SetModeAsync(TunnelMode mode) => GuardAsync(async () =>
    {
        if (Status is not { } before || before.Mode == mode || !CanChooseMode)
            return;

        Status = await _client.CallAsync<StatusDto>(Methods.SetMode, new ModeRequest(mode));
        var what = mode == TunnelMode.AllTraffic
            ? "Artık bu bilgisayarın bütün internet trafiği VPN'den geçer."
            : PerAppTunnelling
                ? "Artık yalnızca listedeki uygulamalar VPN'den geçer."
                : "Artık VPN'i yalnızca proxy ayarı olan programlar kullanır.";
        Notice = before.Phase == TunnelPhase.Disconnected
            ? what
            : what + " Bağlantı yeni ayarla yeniden kuruluyor.";
    });

    private void RaiseModeProperties()
    {
        OnPropertyChanged(nameof(CanChooseMode));
        OnPropertyChanged(nameof(IsAllTraffic));
        OnPropertyChanged(nameof(IsSelectedApps));
        OnPropertyChanged(nameof(CanSwitchMode));
        OnPropertyChanged(nameof(ModeHint));
        OnPropertyChanged(nameof(AppsHeading));
        OnPropertyChanged(nameof(AppsDescription));
        OnPropertyChanged(nameof(AppsOpacity));
    }
}
