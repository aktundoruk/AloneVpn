using AloneVpn.Ipc;
using CommunityToolkit.Mvvm.Input;

namespace AloneVpn.App.ViewModels;

/// <summary>A profile row. Each row carries its own command so the list needs no knowledge of its owner.</summary>
public sealed class ProfileItem
{
    public ProfileItem(ProfileDto profile, Func<ProfileItem, Task> delete)
    {
        Profile = profile;
        DeleteCommand = new AsyncRelayCommand(() => delete(this));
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

    public override string ToString() => Name;
}

/// <summary>A program whose traffic goes through the tunnel.</summary>
public sealed class TunnelledApp(string name, Func<string, Task> remove)
{
    public string Name { get; } = name;
    public IAsyncRelayCommand RemoveCommand { get; } = new AsyncRelayCommand(() => remove(name));
}

/// <summary>A program that is running now and could be added to the tunnel.</summary>
public sealed class RunningApp(string executable, string title, Func<string, Task> add)
{
    public string Executable { get; } = executable;
    public string Title { get; } = title;
    public IAsyncRelayCommand AddCommand { get; } = new AsyncRelayCommand(() => add(executable));
}
