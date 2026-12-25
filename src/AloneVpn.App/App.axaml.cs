using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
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
            var settings = AppSettings.InMemory();
            if (demo is { Length: > 0 })
            {
                // Nothing is asked of the network and nothing is saved while showing made-up data.
                viewModel.FindUpdate = _ => Task.FromResult(DemoControlClient.Update(demo));
                viewModel.DownloadUpdate = (_, _) =>
                    Task.FromException<string>(new UpdateException("Gösterim modunda güncelleme kurulmaz."));
            }
            else
            {
                settings = AppSettings.Load();
                viewModel.UseSettings(settings);
            }

            window.DataContext = viewModel;

            // Windows: the app can start with the system, and closing its window leaves
            // it beside the clock.
            var background = false;
            if (OperatingSystem.IsWindows())
            {
                if (demo is { Length: > 0 })
                {
                    var listed = false; // the demo never touches the real start-up list
                    viewModel.UseStartup(() => listed, value => listed = value);
                }
                else if (Environment.ProcessPath is { } executable)
                {
                    var entry = new StartupEntry();
                    viewModel.UseStartup(
                        () => entry.IsEnabledFor(executable),
                        value =>
                        {
                            if (value)
                                entry.Enable(executable);
                            else
                                entry.Disable();
                        });
                }

                // A run that only takes a picture of itself is left as a plain window.
                if (Environment.GetEnvironmentVariable("ALONEVPN_APP_SNAPSHOT") is not { Length: > 0 })
                {
                    var presence = new BackgroundPresence(this, desktop, window, viewModel, settings);
                    viewModel.Exit = presence.Exit;
                    viewModel.HasBackgroundMode = true;
                    if (Program.Instance is { } instance)
                        instance.Activated += () => Dispatcher.UIThread.Post(presence.Show);
                    if (Environment.GetEnvironmentVariable("ALONEVPN_APP_PANELCHECK") is { Length: > 0 } report)
                        _ = presence.CheckPanelAsync(report);

                    // Started by Windows at sign-in: stay beside the clock until asked for.
                    background = desktop.Args?.Contains(StartupEntry.BackgroundArgument) == true;
                }
            }

            if (background)
                viewModel.SetWindowVisible(false);
            else
                desktop.MainWindow = window; // the lifetime shows it

            viewModel.Start();

            ApplyDeveloperSwitches(desktop, window, viewModel);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Environment variables used only to check the interface after a change
    /// (see scripts/capture-window.ps1); they do nothing in normal use.
    ///   ALONEVPN_APP_TAB=n          open on the n-th page of the menu
    ///   ALONEVPN_APP_NEWPROFILE=1   open the new-profile form
    ///   ALONEVPN_APP_EDITPROFILE=1  open the edit form of the first server
    ///   ALONEVPN_APP_ADDAPP=1       open the "add a program" panel once the window is up
    ///   ALONEVPN_APP_PAUSEAPP=1     switch the last program on the list off once the window is up
    ///   ALONEVPN_APP_THEME=light|dark  use that theme instead of the system's
    ///   ALONEVPN_APP_ALLTRAFFIC=1   press "Tüm trafik" once the window is up
    ///   ALONEVPN_APP_SNAPSHOT=path  save a picture of the window after a moment, then exit
    ///   ALONEVPN_APP_DEMO=scenario  show made-up data instead of asking the service (see DemoControlClient)
    ///   ALONEVPN_APP_NOTICE=1       with SNAPSHOT: take the picture of the "stays in the background" notice instead
    ///   ALONEVPN_APP_PANEL=1        with SNAPSHOT: of the small panel that opens at the icon beside the clock
    ///   ALONEVPN_APP_TRAYNOTICE=1   with SNAPSHOT: of the few words shown beside the clock when the connection drops
    ///   ALONEVPN_APP_TRAYICON=#hex  with SNAPSHOT: save the icon beside the clock with a dot of that colour
    ///   ALONEVPN_APP_PANELCHECK=file  open and close the real panel and notice as clicks would, write what happened, exit
    /// </summary>
    private static void ApplyDeveloperSwitches(
        IClassicDesktopStyleApplicationLifetime desktop, Window window, MainViewModel viewModel)
    {
        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_DEMO") is { Length: > 0 })
            viewModel.PrefillTrendForDemo();
        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_THEME") is { Length: > 0 } theme && Current is { } app)
            app.RequestedThemeVariant = theme == "light" ? ThemeVariant.Light : ThemeVariant.Dark;
        if (int.TryParse(Environment.GetEnvironmentVariable("ALONEVPN_APP_TAB"), out var tab) && tab is >= 0 and <= 4)
            viewModel.SelectedTabIndex = tab;
        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_EDITPROFILE") == "1")
            DispatcherTimer.RunOnce( // once the list of servers has arrived
                () => viewModel.Profiles.FirstOrDefault()?.EditCommand.Execute(null), TimeSpan.FromSeconds(1));
        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_NEWPROFILE") == "1")
            viewModel.StartNewProfileCommand.Execute(null);
        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_ADDAPP") == "1")
            DispatcherTimer.RunOnce( // once the list of programs has arrived
                () => viewModel.OpenAddAppCommand.Execute(null), TimeSpan.FromSeconds(1));
        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_PAUSEAPP") == "1")
            DispatcherTimer.RunOnce( // what the switch on a program's row does when clicked
                () =>
                {
                    if (viewModel.Apps.LastOrDefault() is { } app)
                        app.IsOn = false;
                }, TimeSpan.FromSeconds(1));
        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_ALLTRAFFIC") == "1")
            DispatcherTimer.RunOnce( // once the first status has arrived; the same path as pressing the button
                () => viewModel.UseAllTrafficCommand.Execute(null), TimeSpan.FromSeconds(1));

        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_SNAPSHOT") is not { Length: > 0 } snapshot)
            return;

        // The window the picture is taken of.
        Window subject = window;
        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_NOTICE") == "1")
        {
            subject = new CloseNoticeWindow();
            subject.Show();
        }
        else if (Environment.GetEnvironmentVariable("ALONEVPN_APP_PANEL") == "1")
        {
            subject = new TrayPanelWindow { DataContext = viewModel };
            subject.Show();
        }
        else if (Environment.GetEnvironmentVariable("ALONEVPN_APP_TRAYNOTICE") == "1")
        {
            var notice = new TrayNoticeWindow();
            notice.Announce(
                "VPN bağlantısı koptu",
                "Yeniden bağlanılıyor. Seçili uygulamalar o zamana kadar bağlantısız kalır.", TrayState.Busy);
            subject = notice;
        }

        // The icon beside the clock cannot be photographed as a window; its picture is saved as it is drawn.
        if (Environment.GetEnvironmentVariable("ALONEVPN_APP_TRAYICON") is { Length: > 0 } dot)
        {
            DispatcherTimer.RunOnce(() =>
            {
                using (var picture = TrayIcons.Draw(Avalonia.Media.Color.Parse(dot)))
                using (var file = File.Create(snapshot))
                    picture.Save(file);
                desktop.Shutdown();
            }, TimeSpan.FromSeconds(1));
            return;
        }

        DispatcherTimer.RunOnce(() =>
        {
            var size = new PixelSize((int)subject.Bounds.Width, (int)subject.Bounds.Height);
            using (var bitmap = new RenderTargetBitmap(size, new Vector(96, 96)))
            {
                bitmap.Render(subject);
                using var file = File.Create(snapshot);
                bitmap.Save(file);
            }

            desktop.Shutdown();
        }, TimeSpan.FromSeconds(3));
    }
}
