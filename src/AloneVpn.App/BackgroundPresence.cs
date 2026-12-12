using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using AloneVpn.App.ViewModels;
using AloneVpn.App.Views;

namespace AloneVpn.App;

/// <summary>
/// Keeps the app alive beside the clock when its window is closed: an icon
/// there shows the connection state, opens the window again, connects and
/// disconnects, and is the way to really quit. The first time the window is
/// closed the user is told where the app went and offered to quit instead.
/// Whether closing hides or quits is their choice (the icon's menu).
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
    private bool _exiting;
    private bool _asking;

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

        _icon = new TrayIcon
        {
            Icon = window.Icon,
            Menu = new NativeMenu { open, _connectItem, _modeItem, new NativeMenuItemSeparator(), _stayItem, quit },
        };
        _icon.Clicked += (_, _) => Show();
        TrayIcon.SetIcons(app, [_icon]);

        viewModel.PropertyChanged += OnViewModelChanged;
        Reflect();
    }

    /// <summary>Brings the window back, wherever it was.</summary>
    public void Show()
    {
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
    }

    /// <summary>The icon's text and menu follow the connection.</summary>
    private void Reflect()
    {
        if (_exiting)
            return;
        _icon.ToolTipText = _viewModel.TrayText;
        _connectItem.Header = _viewModel.ConnectButtonText;
        _connectItem.IsEnabled = _viewModel.ShowConnectButton || _viewModel.ShowDisconnectButton;
        _modeItem.IsVisible = _viewModel.CanChooseMode;
        _modeItem.IsEnabled = _viewModel.CanSwitchMode;
        _modeItem.IsChecked = _viewModel.IsAllTraffic;
        _stayItem.IsChecked = _viewModel.CloseToTray;
    }
}
