using AloneVpn.Ipc;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AloneVpn.App.ViewModels;

/// <summary>
/// Changing a server that is already on the list: its name, the user name
/// and password, and where it is. The window never sees the stored profile
/// itself (it may hold private keys, which the service keeps to itself), so
/// "where it is" cannot be edited as text: a new address means fetching the
/// profile again from the server at that address, and a server that was
/// added from a file gets a new file.
/// </summary>
public partial class MainViewModel
{
    private ProfileItem? _edited;
    private string _editOriginalHost = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProfileList))]
    private bool _isEditingProfile;

    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editHost = "";
    [ObservableProperty] private string _editUsername = "";
    [ObservableProperty] private string _editPassword = "";
    [ObservableProperty] private string _editServerText = "";
    [ObservableProperty] private string _editPasswordHint = "";
    [ObservableProperty] private bool _editNeedsCredentials;

    /// <summary>"vpn.example.net" out of "vpn.example.net:1194".</summary>
    private static string HostOf(string? server)
    {
        if (string.IsNullOrEmpty(server))
            return "";
        var colon = server.LastIndexOf(':');
        return colon > 0 ? server[..colon] : server;
    }

    private void StartEditProfile(ProfileItem item)
    {
        Error = "";
        Notice = "";
        PendingFingerprint = "";
        _trustedFingerprint = null;
        _edited = item;
        _editOriginalHost = HostOf(item.Profile.Server);
        EditName = item.Name;
        EditHost = _editOriginalHost;
        EditServerText = item.Server;
        EditUsername = item.Profile.Username ?? "";
        EditPassword = "";
        EditNeedsCredentials = item.Profile.NeedsCredentials;
        EditPasswordHint = item.Profile.HasCredentials
            ? "Parola kayıtlı. Değiştirmeyecekseniz boş bırakın."
            : "Henüz parola girilmedi.";
        IsEditingProfile = true;
    }

    [RelayCommand]
    private void CancelEditProfile()
    {
        IsEditingProfile = false;
        PendingFingerprint = "";
        EditPassword = "";
        _edited = null;
    }

    [RelayCommand]
    private Task SaveEditedProfileAsync() => SaveEditedAsync(trustPending: false, refetch: false);

    /// <summary>The user looked at the new server's fingerprint and accepts it.</summary>
    [RelayCommand]
    private Task TrustAndSaveEditedAsync() => SaveEditedAsync(trustPending: true, refetch: true);

    /// <summary>Fetch the profile again from the same server, for when something changed on its side.</summary>
    [RelayCommand]
    private Task RefetchEditedProfileAsync() => SaveEditedAsync(trustPending: false, refetch: true);

    private Task SaveEditedAsync(bool trustPending, bool refetch) => GuardAsync(async () =>
    {
        if (_edited is not { } item)
            return;

        var name = EditName.Trim();
        if (name.Length == 0)
        {
            Error = "Sunucuya bir ad verin.";
            return;
        }

        var host = EditHost.Trim();
        var moved = !host.Equals(_editOriginalHost, StringComparison.OrdinalIgnoreCase);
        var usernameChanged = EditUsername != (item.Profile.Username ?? "");
        if (EditPassword.Length == 0 && usernameChanged && EditNeedsCredentials)
        {
            Error = "Kullanıcı adını değiştirmek için parolayı da girin.";
            return;
        }

        // A new address (or an explicit request) means a new profile from the server.
        string? content = null;
        if (moved || refetch)
        {
            if (host.Length == 0 || EditUsername.Length == 0 || EditPassword.Length == 0)
            {
                Error = "Bağlantı bilgilerini sunucudan almak için sunucu adresini, kullanıcı adını ve parolayı girin.";
                return;
            }

            if (trustPending)
                _trustedFingerprint = PendingFingerprint;
            PendingFingerprint = "";

            ServerProfileResult fetched;
            IsFetching = true;
            try
            {
                fetched = await AccessServerClient.FetchProfileAsync(host, EditUsername, EditPassword, _trustedFingerprint);
            }
            finally
            {
                IsFetching = false;
            }

            switch (fetched)
            {
                case ServerProfileResult.UntrustedCertificate untrusted:
                    PendingFingerprint = untrusted.Fingerprint;
                    return;
                case ServerProfileResult.Failed failed:
                    Error = failed.Message;
                    return;
                case ServerProfileResult.Success success:
                    content = success.Profile;
                    break;
            }
        }

        if (content is not null || name != item.Name)
            await _client.CallAsync<ImportProfileResult>(Methods.UpdateProfile,
                new UpdateProfileRequest(item.Id, name != item.Name ? name : null, content));

        if (EditPassword.Length > 0 && EditUsername.Length > 0)
            await _client.CallAsync(Methods.SetCredentials,
                new CredentialsRequest(item.Id, EditUsername, EditPassword));

        await FinishEditAsync(item.Id, content is not null
            ? $"'{name}' güncellendi; bağlantı bilgileri sunucudan yeniden alındı."
            : $"'{name}' güncellendi.");
    });

    /// <summary>Replace the connection settings with those of another .ovpn file.</summary>
    [RelayCommand]
    private Task ReplaceEditedWithFileAsync() => GuardAsync(async () =>
    {
        if (_edited is not { } item || PickProfile is null || await PickProfile() is not { } picked)
            return;

        var result = await _client.CallAsync<ImportProfileResult>(Methods.UpdateProfile,
            new UpdateProfileRequest(item.Id, null, picked.Content));
        await FinishEditAsync(item.Id, result.RemovedDirectives.Count == 0
            ? $"'{item.Name}' seçilen dosyadaki bilgilerle güncellendi."
            : $"'{item.Name}' güncellendi. Güvenlik nedeniyle kullanılmayacak satırlar: "
              + string.Join("; ", result.RemovedDirectives));
    });

    private async Task FinishEditAsync(string id, string notice)
    {
        EditPassword = "";
        PendingFingerprint = "";
        _edited = null;
        await LoadProfilesAsync(id);
        IsEditingProfile = false;
        Notice = notice;
    }
}
