using AloneVpn.Ipc;
using CommunityToolkit.Mvvm.Input;

namespace AloneVpn.App.ViewModels;

/// <summary>A profile row. Each row carries its own command so the list needs no knowledge of its owner.</summary>
public sealed class ProfileItem
{
    public ProfileItem(ProfileDto profile, Func<ProfileItem, Task> delete, Action<ProfileItem> edit)
    {
        Profile = profile;
        DeleteCommand = new AsyncRelayCommand(() => delete(this));
        EditCommand = new RelayCommand(() => edit(this));
    }

    public ProfileDto Profile { get; }
    public string Id => Profile.Id;
    public string Name => Profile.Name;
    public string Server => Profile.Server ?? "";

    public string Credentials => Profile switch
    {
        { NeedsCredentials: false } => "Parola gerekmiyor",
        { HasCredentials: true } => $"Kayıtlı kullanıcı: {Profile.Username}",
        _ => "Kullanıcı adı ve parola girilmedi",
    };

    public IAsyncRelayCommand DeleteCommand { get; }
    public IRelayCommand EditCommand { get; }

    public override string ToString() => Name;
}

/// <summary>
/// A program on the tunnel list. On Windows its traffic is redirected
/// wherever it runs; on Linux it has to be started from here to be in the
/// tunnel, which is what <see cref="LaunchCommand"/> does.
/// </summary>
public sealed class TunnelledApp(string name, bool canLaunch, Func<string, Task> remove, Func<string, Task> launch)
{
    /// <summary>The entry as stored: an executable name (Windows) or a command (Linux, macOS).</summary>
    public string Name { get; } = name;

    /// <summary>What a person calls it: "Discord" for "Discord.exe"; a whole command is shown as it is.</summary>
    public string Title { get; } = name.Contains(' ') ? name : AloneVpn.Ipc.DisplayFormat.AppName(name);

    /// <summary>The entry itself, when the title hides part of it.</summary>
    public string Detail => Title == Name ? "" : Name;

    public bool HasDetail => Detail.Length > 0;
    public bool CanLaunch { get; } = canLaunch;
    public IAsyncRelayCommand RemoveCommand { get; } = new AsyncRelayCommand(() => remove(name));
    public IAsyncRelayCommand LaunchCommand { get; } = new AsyncRelayCommand(() => launch(name));
}

/// <summary>A program that could be added to the tunnel list: running now (Windows) or installed (Linux).</summary>
/// <param name="entry">What is added to the list: an executable name, or a command line.</param>
public sealed class AvailableApp(string title, string detail, string entry, string buttonText, Func<string, Task> add)
{
    public string Title { get; } = title;
    public string Detail { get; } = detail;
    public string ButtonText { get; } = buttonText;
    public IAsyncRelayCommand AddCommand { get; } = new AsyncRelayCommand(() => add(entry));
}
