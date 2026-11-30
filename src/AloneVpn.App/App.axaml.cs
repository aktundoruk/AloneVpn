using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AloneVpn.App.ViewModels;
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
            var viewModel = new MainViewModel
            {
                PickProfile = window.PickProfileAsync,
                PickExecutable = window.PickExecutableAsync,
                PickTextFile = window.PickTextFileAsync,
            };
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
    ///   ALONEVPN_APP_TAB=n          open on the n-th tab (also read by the window)
    ///   ALONEVPN_APP_NEWPROFILE=1   open the new-profile form
    ///   ALONEVPN_APP_SNAPSHOT=path  save a picture of the window after a moment, then exit
    /// </summary>
    private static void ApplyDeveloperSwitches(
        IClassicDesktopStyleApplicationLifetime desktop, Window window, MainViewModel viewModel)
    {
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
