using System.ComponentModel;
using AloneVpn.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AloneVpn.App.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        WindowChrome.MatchCaption(this, "AvSidebar");
        DataContextChanged += (_, _) =>
        {
            if (_viewModel is not null)
                _viewModel.PropertyChanged -= OnViewModelChanged;
            _viewModel = DataContext as MainViewModel;
            if (_viewModel is not null)
                _viewModel.PropertyChanged += OnViewModelChanged;
        };
    }

    /// <summary>The "add a program" panel opens ready to be typed into.</summary>
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsAddingApp) && _viewModel?.IsAddingApp == true)
            Dispatcher.UIThread.Post(() => AppSearchBox.Focus(), DispatcherPriority.Background);
    }

    /// <summary>A click beside the panel closes it.</summary>
    private void OnScrimPressed(object? sender, PointerPressedEventArgs e) =>
        _viewModel?.CloseAddAppCommand.Execute(null);

    /// <summary>Lets the user choose a profile file; returns a display name and the file's text.</summary>
    public async Task<(string Name, string Content)?> PickProfileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = ".ovpn dosyasını seç",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("OpenVPN profili") { Patterns = ["*.ovpn", "*.conf"] },
                FilePickerFileTypes.All,
            ],
        });
        if (files.Count == 0)
            return null;

        await using var stream = await files[0].OpenReadAsync();
        using var reader = new StreamReader(stream);
        return (Path.GetFileNameWithoutExtension(files[0].Name), await reader.ReadToEndAsync());
    }

    /// <summary>Lets the user choose a certificate or key file; returns its text.</summary>
    public async Task<string?> PickTextFileAsync(string title)
    {
        const int maxBytes = 256 * 1024; // certificates and keys are a few kilobytes

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Sertifika ve anahtarlar") { Patterns = ["*.crt", "*.pem", "*.key", "*.cer", "*.txt"] },
                FilePickerFileTypes.All,
            ],
        });
        if (files.Count == 0)
            return null;

        await using var stream = await files[0].OpenReadAsync();
        var buffer = new char[maxBytes];
        using var reader = new StreamReader(stream);
        var read = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
        return new string(buffer, 0, read);
    }

    /// <summary>Lets the user choose a program; returns its file name (e.g. "Discord.exe").</summary>
    public async Task<string?> PickExecutableAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Tünele alınacak programı seç",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Programlar") { Patterns = ["*.exe"] },
                FilePickerFileTypes.All,
            ],
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath() ?? files[0].Name;
    }
}
