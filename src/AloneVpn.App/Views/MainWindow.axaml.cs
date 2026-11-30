using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace AloneVpn.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Lets a screenshot script open the window on a given tab; unused otherwise.
        if (int.TryParse(Environment.GetEnvironmentVariable("ALONEVPN_APP_TAB"), out var tab)
            && tab >= 0 && tab < Tabs.ItemCount)
            Tabs.SelectedIndex = tab;
    }

    /// <summary>Lets the user choose a profile file; returns a display name and the file's text.</summary>
    public async Task<(string Name, string Content)?> PickProfileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "OpenVPN profili seç",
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
        return files.Count == 0 ? null : files[0].Name;
    }
}
