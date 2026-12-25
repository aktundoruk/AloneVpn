using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using AloneVpn.App.ViewModels;
using AloneVpn.App.Views;
using AloneVpn.Ipc;

namespace AloneVpn.App;

/// <summary>
/// Keeps the app alive beside the clock when its window is closed: an icon
/// there shows the connection state (a small dot, and its text), a click on
/// it opens a small panel with the connection's switch and figures
/// (<see cref="TrayPanelWindow"/>), its menu connects, disconnects and is
/// the way to really quit. While the window is closed, a few words appear
/// beside the clock when the connection drops, comes back or ends
/// (<see cref="TrayNoticeWindow"/>). The first time the window is closed the
/// user is told where the app went and offered to quit instead. Whether
/// closing hides or quits is their choice (the icon's menu).
///
/// Windows only for now: not every Linux desktop has a place for such icons,
/// and a window hidden there could not be brought back.
/// </summary>
internal sealed class BackgroundPresence
{
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly MainWindow _window;
    private readonly MainViewModel _viewModel;
    private readonly AppSettings _settings;
    private readonly TrayIcon _icon;
    private readonly NativeMenuItem _connectItem;
    private readonly NativeMenuItem _modeItem;
    private readonly NativeMenuItem _stayItem;
    private readonly TrayIcons _icons;
    private readonly TrayPanelWindow _panel;
    private readonly TrayNoticeWindow _notice;
    private bool _exiting;
    private bool _asking;

    /// <summary>The dot the icon carries now, so it is only swapped when the state changes.</summary>
    private TrayState? _shownState;

    /// <summary>When the panel last closed: the click that closes it lands on the icon as well.</summary>
    private long _panelClosedAt;

    /// <summary>The state the last answer of the service showed, to tell a change from more of the same.</summary>
    private TunnelPhase? _lastPhase;

    /// <summary>The user has been told the connection dropped, and is owed the news that it is back.</summary>
    private bool _dropAnnounced;

    public BackgroundPresence(
        Application app, IClassicDesktopStyleApplicationLifetime desktop, MainWindow window,
        MainViewModel viewModel, AppSettings settings)
    {
        _desktop = desktop;
        _window = window;
        _viewModel = viewModel;
        _settings = settings;

        // Closing the window no longer ends the app; only Exit() does.
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        window.Closing += OnWindowClosing;

        var open = new NativeMenuItem("AloneVpn'i aç");
        open.Click += (_, _) => Show();
        _connectItem = new NativeMenuItem();
        _connectItem.Click += async (_, _) =>
        {
            await _viewModel.ToggleConnectionCommand.ExecuteAsync(null);
            if (_viewModel.HasError)
                Show(); // the reason is in the window
        };
        _modeItem = new NativeMenuItem("Tüm trafiği VPN'den geçir") { ToggleType = MenuItemToggleType.CheckBox };
        _modeItem.Click += async (_, _) =>
        {
            await _viewModel.ToggleModeCommand.ExecuteAsync(null); // the tick follows the service's answer
            if (_viewModel.HasError)
                Show();
        };
        _stayItem = new NativeMenuItem("Pencere kapatılınca arka planda çalış")
        {
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = viewModel.CloseToTray,
        };
        _stayItem.Click += (_, _) =>
        {
            _viewModel.CloseToTray = !_viewModel.CloseToTray; // saved by the view model; the tick follows below
        };
        var quit = new NativeMenuItem("Çıkış");
        quit.Click += (_, _) => Exit();

        _icons = new TrayIcons(window.Icon);
        _panel = new TrayPanelWindow { DataContext = viewModel };
        _panel.Deactivated += (_, _) => ClosePanel(); // a click anywhere else
        _panel.MainWindowWanted += () =>
        {
            ClosePanel();
            Show();
        };
        _notice = new TrayNoticeWindow();
        _notice.MainWindowWanted += Show;

        _icon = new TrayIcon
        {
            Icon = window.Icon,
            Menu = new NativeMenu { open, _connectItem, _modeItem, new NativeMenuItemSeparator(), _stayItem, quit },
        };
        _icon.Clicked += (_, _) => TogglePanel();
        TrayIcon.SetIcons(app, [_icon]);

        viewModel.PropertyChanged += OnViewModelChanged;
        Reflect();
    }

    /// <summary>A click on the icon: the small panel opens, or closes if it is open.</summary>
    private void TogglePanel()
    {
        if (_exiting)
            return;
        if (_panel.IsVisible)
        {
            ClosePanel();
            return;
        }

        // The panel closed a moment ago because this very click took the focus from it.
        if (Environment.TickCount64 - _panelClosedAt < 300)
            return;

        _notice.Dismiss();
        _viewModel.SetPanelOpen(true);
        TrayPlacement.Place(_panel);
        _panel.Show();
        _panel.Activate(); // so that clicking elsewhere is noticed and closes it
    }

    private void ClosePanel()
    {
        if (!_panel.IsVisible)
            return;
        _panel.Hide();
        _panelClosedAt = Environment.TickCount64;
        _viewModel.SetPanelOpen(false);
    }

    /// <summary>
    /// A developer's check (ALONEVPN_APP_PANELCHECK=file): does to the panel and the
    /// notice what clicks and a dropped connection would, on the real desktop, writes
    /// down what came of each step, and ends the app. Nothing here runs in normal use.
    /// </summary>
    internal async Task CheckPanelAsync(string report)
    {
        var lines = new List<string>();
        void Note(string step) => lines.Add(
            $"{step}: panel visible={_panel.IsVisible} active={_panel.IsActive} at={_panel.Position} " +
            $"size={_panel.Bounds.Width:0}x{_panel.Bounds.Height:0}; notice visible={_notice.IsVisible} " +
            $"active={_notice.IsActive} at={_notice.Position}; window active={_window.IsActive}");

        await Task.Delay(1500);
        var screen = _panel.Screens.Primary;
        lines.Add($"screen: working area={screen?.WorkingArea} scaling={screen?.Scaling}");
        TogglePanel();
        await Task.Delay(3000);
        Note("after a click on the icon");
        _window.Activate(); // the user clicks somewhere else
        await Task.Delay(150);
        Note("after a click elsewhere");
        TogglePanel(); // the same click, landing on the icon
        await Task.Delay(100);
        Note("the click that closed it reaching the icon");
        await Task.Delay(400);
        TogglePanel();
        await Task.Delay(600);
        Note("a later click on the icon");
        TogglePanel();
        await Task.Delay(300);
        Note("a click on the icon while it is open");

        _window.Activate();
        await Task.Delay(300);
        _notice.Announce("VPN bağlantısı koptu", "Yeniden bağlanılıyor…", TrayState.Busy);
        await Task.Delay(2500);
        Note("a notice while the window has the keyboard");
        File.WriteAllLines(report, lines);
        Exit();
    }

    /// <summary>Brings the window back, wherever it was.</summary>
    public void Show()
    {
        _notice.Dismiss();
        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
        _window.Activate();
        _viewModel.SetWindowVisible(true);
    }

    /// <summary>Really ends the app. The VPN connection is the service's and stays as it is.</summary>
    public void Exit()
    {
        _exiting = true;
        _panel.Hide();
        _notice.Dismiss();
        _icon.IsVisible = false;
        _icon.Dispose();
        _desktop.Shutdown();
    }

    private void Hide()
    {
        _window.Hide();
        _viewModel.SetWindowVisible(false);
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        // Only the user's own "close" is reinterpreted; the app ending, the
        // system shutting down or code closing the window go ahead.
        if (_exiting || e.IsProgrammatic || e.CloseReason != WindowCloseReason.WindowClosing)
            return;

        e.Cancel = true;
        if (!_viewModel.CloseToTray)
        {
            Exit();
            return;
        }

        if (_settings.CloseNoticeShown)
            Hide();
        else
            _ = ExplainThenHideAsync();
    }

    /// <summary>The first time: say where the app is going, and let the user quit instead.</summary>
    private async Task ExplainThenHideAsync()
    {
        if (_asking)
            return;
        _asking = true;
        try
        {
            var quit = await new CloseNoticeWindow().ShowDialog<bool>(_window);
            _settings.CloseNoticeShown = true;
            _settings.Save();
            if (quit)
                Exit();
            else
                Hide();
        }
        finally
        {
            _asking = false;
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.Status) or nameof(MainViewModel.ServiceAvailable)
            or nameof(MainViewModel.HasProfiles) or nameof(MainViewModel.CloseToTray))
            Reflect();
        if (e.PropertyName == nameof(MainViewModel.Status))
            Announce();
    }

    /// <summary>
    /// Says beside the clock what happened to the connection, but only what the user
    /// cannot see for themselves: nothing while the window or the panel is open.
    /// </summary>
    private void Announce()
    {
        var before = _lastPhase;
        var status = _viewModel.Status;
        _lastPhase = status?.Phase;
        if (_exiting || status is null || before is null || status.Phase == before)
            return;

        var unseen = !_window.IsVisible && !_panel.IsVisible;
        switch (status.Phase)
        {
            case TunnelPhase.Reconnecting when before == TunnelPhase.Connected:
                _dropAnnounced = unseen;
                if (unseen)
                    _notice.Announce(
                        "VPN bağlantısı koptu",
                        status.RedirectorActive
                            ? "Yeniden bağlanılıyor. Seçili uygulamalar o zamana kadar bağlantısız kalır."
                            : "Yeniden bağlanılıyor…",
                        TrayState.Busy);
                break;

            case TunnelPhase.Connected:
                // Back after a drop the user was told about, or up after being asked for
                // from the icon's menu or by "connect on start".
                var back = before == TunnelPhase.Reconnecting;
                if (unseen && (!back || _dropAnnounced))
                    _notice.Announce(
                        back ? "VPN yeniden bağlandı" : "VPN bağlandı", status.ProfileName ?? "", TrayState.On);
                _dropAnnounced = false;
                break;

            case TunnelPhase.Disconnected:
                _dropAnnounced = false;
                if (unseen && status.LastError is { } reason)
                    _notice.Announce("VPN bağlantısı kesildi", reason, TrayState.Off);
                break;
        }
    }

    /// <summary>The icon's text and menu follow the connection.</summary>
    private void Reflect()
    {
        if (_exiting)
            return;
        _icon.ToolTipText = _viewModel.TrayText;
        if (_shownState != _viewModel.TrayState)
        {
            _shownState = _viewModel.TrayState;
            _icon.Icon = _icons.For(_viewModel.TrayState);
        }

        _connectItem.Header = _viewModel.ConnectButtonText;
        _connectItem.IsEnabled = _viewModel.ShowConnectButton || _viewModel.ShowDisconnectButton;
        _modeItem.IsVisible = _viewModel.CanChooseMode;
        _modeItem.IsEnabled = _viewModel.CanSwitchMode;
        _modeItem.IsChecked = _viewModel.IsAllTraffic;
        _stayItem.IsChecked = _viewModel.CloseToTray;
    }
}
