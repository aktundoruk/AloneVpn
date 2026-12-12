using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AloneVpn.App.ViewModels;
using AloneVpn.Ipc;
using AloneVpn.App.Views;

namespace AloneVpn.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var demo = Environment.GetEnvironmentVariable("ALONEVPN_APP_DEMO");
            var viewModel = new MainViewModel(demo is { Length: > 0 } ? new DemoControlClient(demo) : new ControlClient())
            {
                PickProfile = window.PickProfileAsync,
                PickExecutable = window.PickExecutableAsync,
                PickTextFile = window.PickTextFileAsync,
                CopyText = text => window.Clipboard?.SetTextAsync(text) ?? Task.CompletedTask,
                Exit = () => desktop.Shutdown(),
            };
            if (demo is { Length: > 0 })
            {
                // Nothing is asked of the network and nothing is saved while showing made-up data.
                viewModel.FindUpdate = _ => Task.FromResult(DemoControlClient.Update(demo));
                viewModel.DownloadUpdate = (_, _) =>
                    Task.FromException<string>(new UpdateException("Gösterim modunda güncelleme kurulmaz."));
            }
            else
            {
                viewModel.UseSettings(AppSettings.Load());
            }

            window.DataContext = viewModel;
            desktop.MainWindow = window;
            viewModel.Start();

            ApplyDeveloperSwitches(desktop, window, viewModel);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Environment variables used only to check the interface after a change
    /// (see scripts/capture-window.ps1); they do nothing in normal use.
    ///   ALONEVPN_APP_TAB=n          open on the n-th tab
    ///   ALONEVPN_APP_NEWPROFILE=1   open the new-profile form
    ///   ALONEVPN_APP_SNAPSHOT=path  save a picture of the window after a moment, then exit
    ///   ALONEVPN_APP_DEMO=scenario  show made-up data instead of asking the service (see DemoControlClient)
    /// </summary>
    private static void ApplyDeveloperSwitches(
        IClassicDesktopStyleApplicationLifetime desktop, Window window, MainViewModel viewModel)
    {
        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_DEMO") is { Length: > 0 })
            viewModel.PrefillTrendForDemo();
        if (int.TryParse(Environment.GetEnvironmentVariable("ALONEVPN_APP_TAB"), out var tab) && tab is >= 0 and <= 2)
            viewModel.SelectedTabIndex = tab;
        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_NEWPROFILE") == "1")
            viewModel.StartNewProfileCommand.Execute(null);

        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_SNAPSHOT") is not { Length: > 0 } snapshot)
            return;

        DispatcherTimer.RunOnce(() =>
        {
            var size = new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
            using (var bitmap = new RenderTargetBitmap(size, new Vector(96, 96)))
            {
                bitmap.Render(window);
                using var file = File.Create(snapshot);
                bitmap.Save(file);
            }

            desktop.Shutdown();
        }, TimeSpan.FromSeconds(3));
    }
}
