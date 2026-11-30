using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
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

            // Lets a screenshot script open the new-profile form; unused otherwise.
            if (Environment.GetEnvironmentVariable("ALONEVPN_APP_NEWPROFILE") == "1")
                viewModel.StartNewProfileCommand.Execute(null);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
