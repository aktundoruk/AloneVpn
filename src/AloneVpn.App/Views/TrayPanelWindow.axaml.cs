using System.ComponentModel;
using AloneVpn.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AloneVpn.App.Views;

/// <summary>
/// The small panel that opens when the icon beside the clock is clicked: the
/// state of the connection, its on/off switch, the live figures and the choice
/// of what the tunnel carries. It shows the same view model as the main
/// window, and goes away as soon as the user clicks anywhere else.
/// </summary>
public partial class TrayPanelWindow : Window
{
    private MainViewModel? _viewModel;

    public TrayPanelWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_viewModel is not null)
                _viewModel.PropertyChanged -= OnViewModelChanged;
            _viewModel = DataContext as MainViewModel;
            if (_viewModel is not null)
                _viewModel.PropertyChanged += OnViewModelChanged;
            Reflect();
        };
        // Its height follows what it shows (figures only while connected), and it grows upwards.
        PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
                TrayPlacement.Place(this);
        };
    }

    /// <summary>Asks for the main window: the user pressed "AloneVpn'i aç", or something needs explaining there.</summary>
    public event Action? MainWindowWanted;

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsTunnelWanted) or nameof(MainViewModel.ShowConnectButton)
            or nameof(MainViewModel.ShowDisconnectButton))
            Reflect();
    }

    private void Reflect()
    {
        Power.IsChecked = _viewModel?.IsTunnelWanted == true;
        Power.IsEnabled = _viewModel is { } viewModel && (viewModel.ShowConnectButton || viewModel.ShowDisconnectButton);
    }

    private async void OnPowerClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
            return;
        await _viewModel.ToggleConnectionCommand.ExecuteAsync(null);
        Reflect(); // back to what is true, whatever the click made the switch show
        if (_viewModel.HasError)
            MainWindowWanted?.Invoke(); // the reason is in the window
    }

    private void OnOpenClicked(object? sender, RoutedEventArgs e) => MainWindowWanted?.Invoke();
}
