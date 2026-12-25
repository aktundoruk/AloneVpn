using AloneVpn.Ipc;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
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

/// <summary>What a row of programs shows beside the name: the program's own icon, or a letter until it is known.</summary>
public abstract partial class AppRow : ObservableObject
{
    /// <summary>The program's icon; null while it is not known (then <see cref="Initial"/> is shown).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    private IImage? _icon;

    public bool HasIcon => Icon is not null;

    public abstract string Title { get; }

    /// <summary>The first letter of the name, for the place of a missing icon.</summary>
    public string Initial => Title.Length > 0 ? Title[..1].ToUpperInvariant() : "?";
}

/// <summary>
/// A program on the tunnel list. On Windows its traffic is redirected
/// wherever it runs, and it can be switched off without leaving the list; on
/// Linux it has to be started from here to be in the tunnel, which is what
/// <see cref="LaunchCommand"/> does.
/// </summary>
public sealed class TunnelledApp(
    string name, bool isOn, bool canLaunch,
    Func<string, Task> remove, Func<string, Task> launch, Func<string, bool, Task> setOn) : AppRow
{
    private bool _isOn = isOn;

    /// <summary>The entry as stored: an executable name (Windows) or a command (Linux, macOS).</summary>
    public string Name { get; } = name;

    /// <summary>What a person calls it: "Discord" for "Discord.exe"; a whole command is shown as it is.</summary>
    public override string Title { get; } = name.Contains(' ') ? name : DisplayFormat.AppName(name);

    /// <summary>The entry itself, when the title hides part of it.</summary>
    public string Detail => Title == Name ? "" : Name;

    public bool HasDetail => Detail.Length > 0;
    public bool CanLaunch { get; } = canLaunch;

    /// <summary>Where programs are redirected rather than launched, each has a switch.</summary>
    public bool CanSwitch => !CanLaunch;

    /// <summary>In the tunnel (true) or only kept on the list (false). Setting it tells the service.</summary>
    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (!SetProperty(ref _isOn, value))
                return;
            OnPropertyChanged(nameof(Emphasis));
            _ = setOn(Name, value);
        }
    }

    /// <summary>A program that is switched off is shown fainter than one in the tunnel.</summary>
    public double Emphasis => _isOn || CanLaunch ? 1 : 0.5;

    public IAsyncRelayCommand RemoveCommand { get; } = new AsyncRelayCommand(() => remove(name));
    public IAsyncRelayCommand LaunchCommand { get; } = new AsyncRelayCommand(() => launch(name));
}

/// <summary>A program that could be added to the tunnel list: running now (Windows) or installed (Linux).</summary>
/// <param name="entry">What is added to the list: an executable name, or a command line.</param>
public sealed class AvailableApp(string title, string detail, string entry, Func<string, Task> add) : AppRow
{
    public override string Title { get; } = title;
    public string Detail { get; } = detail;

    /// <summary>The executable name or command this row stands for.</summary>
    public string Entry { get; } = entry;

    public IAsyncRelayCommand AddCommand { get; } = new AsyncRelayCommand(() => add(entry));

    /// <summary>Whether the search text is part of anything this row shows.</summary>
    public bool Matches(string search) =>
        search.Length == 0
        || Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || Detail.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || Entry.Contains(search, StringComparison.CurrentCultureIgnoreCase);
}

/// <summary>What the icon beside the clock says about the connection.</summary>
public enum TrayState
{
    /// <summary>Nothing connected (or no service to ask).</summary>
    Off,

    /// <summary>A connection is being made, mended or ended.</summary>
    Busy,

    /// <summary>The tunnel is up.</summary>
    On,
}
