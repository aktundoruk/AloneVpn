using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AloneVpn.Ipc;

namespace AloneVpn.Service;

/// <summary>
/// What the service remembers between runs: the imported profiles, their
/// credentials (encrypted) and the list of tunnelled programs. Everything
/// lives in one directory that only the service account needs to read.
/// </summary>
internal sealed class ServiceStore
{
    private sealed class ProfileRecord
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Username { get; set; }

        /// <summary>The password, encrypted by <see cref="ISecretProtector"/>.</summary>
        public byte[]? Secret { get; set; }
    }

    private sealed class Document
    {
        public List<ProfileRecord> Profiles { get; set; } = [];
        public List<string> Apps { get; set; } = [];

        /// <summary>
        /// Stored as a number. Absent until the user chooses (a file from before the
        /// switch existed, or a new install): then the system's default applies.
        /// </summary>
        public TunnelMode? Mode { get; set; }

        /// <summary>See <see cref="StatusDto.DnsThroughTunnel"/>.</summary>
        public bool DnsThroughTunnel { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _directory;
    private readonly ISecretProtector _protector;
    private readonly TunnelMode _defaultMode;
    private readonly Lock _gate = new();
    private Document _document;

    /// <param name="defaultMode">
    /// What the tunnel carries until the user chooses: the listed programs where
    /// a program can be put into the tunnel alone (Windows), the whole machine
    /// where it cannot (macOS).
    /// </param>
    public ServiceStore(string directory, ISecretProtector protector, TunnelMode defaultMode = TunnelMode.SelectedApps)
    {
        _directory = directory;
        _protector = protector;
        _defaultMode = defaultMode;
        Directory.CreateDirectory(ProfilesDirectory);
        _document = Load();
    }

    private string DocumentPath => Path.Combine(_directory, "store.json");
    private string ProfilesDirectory => Path.Combine(_directory, "profiles");
    private string ProfilePath(string id) => Path.Combine(ProfilesDirectory, id + ".ovpn");

    public IReadOnlyList<ProfileDto> Profiles()
    {
        lock (_gate)
            return _document.Profiles.Select(ToDto).ToList();
    }

    public ProfileDto? Find(string id)
    {
        lock (_gate)
            return _document.Profiles.Where(p => p.Id == id).Select(ToDto).FirstOrDefault();
    }

    private static string ValidName(string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 80 || name.Any(char.IsControl))
            throw new UserError("Profil adı 1-80 karakter olmalı.");
        return name;
    }

    private static SanitizedProfile ValidContent(string content)
    {
        if (content.Length > 512 * 1024)
            throw new UserError("Profil dosyası çok büyük.");

        var sanitized = ProfileSanitizer.Sanitize(content);
        if (sanitized.Server is null)
            throw new UserError("Bu bir OpenVPN istemci profili gibi görünmüyor: içinde 'remote' satırı yok.");
        return sanitized;
    }

    /// <summary>
    /// Changes a stored profile in place: its name, its connection settings,
    /// or both. Its id and its stored credentials stay, so whoever refers to
    /// the profile keeps referring to it.
    /// </summary>
    public ImportProfileResult Update(string id, string? name, string? content)
    {
        if (name is null && content is null)
            throw new UserError("Değiştirilecek bir şey belirtilmedi.");
        if (name is not null)
            name = ValidName(name);
        var sanitized = content is null ? null : ValidContent(content);

        lock (_gate)
        {
            var record = _document.Profiles.FirstOrDefault(p => p.Id == id)
                ?? throw new UserError("Profil bulunamadı.");
            if (content is not null)
            {
                // Write-then-rename: a crash leaves either the old profile or the new one.
                var temporary = ProfilePath(id) + ".tmp";
                File.WriteAllText(temporary, content);
                File.Move(temporary, ProfilePath(id), overwrite: true);
            }

            if (name is not null)
                record.Name = name;
            Save();
            return new ImportProfileResult(ToDto(record), sanitized?.Removed ?? []);
        }
    }

    public ImportProfileResult Import(string name, string content)
    {
        name = ValidName(name);
        var sanitized = ValidContent(content);

        lock (_gate)
        {
            var record = new ProfileRecord { Id = Guid.NewGuid().ToString("N")[..12], Name = name };
            // The stored text is the original; it is sanitized again every time it is used,
            // so a file planted in this directory gains nothing.
            File.WriteAllText(ProfilePath(record.Id), content);
            _document.Profiles.Add(record);
            Save();
            return new ImportProfileResult(ToDto(record), sanitized.Removed);
        }
    }

    public void Delete(string id)
    {
        lock (_gate)
        {
            if (_document.Profiles.RemoveAll(p => p.Id == id) == 0)
                throw new UserError("Profil bulunamadı.");
            File.Delete(ProfilePath(id));
            Save();
        }
    }

    public void SetCredentials(string id, string username, string password)
    {
        if (username.Length is 0 or > 256 || password.Length is 0 or > 1024
            || username.Any(char.IsControl) || password.Any(char.IsControl))
            throw new UserError("Kullanıcı adı ya da parola geçersiz.");

        lock (_gate)
        {
            var record = _document.Profiles.FirstOrDefault(p => p.Id == id)
                ?? throw new UserError("Profil bulunamadı.");
            record.Username = username;
            record.Secret = _protector.Protect(Encoding.UTF8.GetBytes(password));
            Save();
        }
    }

    /// <summary>The profile as it will be given to OpenVPN, with its credentials when stored.</summary>
    public (ProfileDto Profile, SanitizedProfile Config, string? Username, string? Password) Open(string id)
    {
        lock (_gate)
        {
            var record = _document.Profiles.FirstOrDefault(p => p.Id == id)
                ?? throw new UserError("Profil bulunamadı.");
            var path = ProfilePath(id);
            if (!File.Exists(path))
                throw new UserError("Profil dosyası kayıp; profili yeniden içe aktarın.");

            var config = ProfileSanitizer.Sanitize(File.ReadAllText(path));
            string? password = null;
            if (record.Secret is not null && _protector.Unprotect(record.Secret) is { } clear)
            {
                password = Encoding.UTF8.GetString(clear);
                CryptographicOperations.ZeroMemory(clear);
            }

            return (ToDto(record), config, record.Username, password);
        }
    }

    public IReadOnlyList<string> Apps()
    {
        lock (_gate)
            return _document.Apps.ToList();
    }

    public void SetApps(IReadOnlyList<string> apps)
    {
        var cleaned = apps.Select(a => a.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // An empty entry would mean "every program" to the redirector.
        if (cleaned.Count > 200 || cleaned.Any(a => a.Length is 0 or > 260 || a.Any(char.IsControl)))
            throw new UserError("Uygulama listesinde geçersiz bir girdi var.");

        lock (_gate)
        {
            _document.Apps = cleaned;
            Save();
        }
    }

    /// <summary>What the user wants in the tunnel; anything unknown in the file counts as the listed programs only.</summary>
    public TunnelMode Mode()
    {
        lock (_gate)
            return (_document.Mode ?? _defaultMode) == TunnelMode.AllTraffic ? TunnelMode.AllTraffic : TunnelMode.SelectedApps;
    }

    public void SetMode(TunnelMode mode)
    {
        if (!Enum.IsDefined(mode))
            throw new UserError("Geçersiz kip.");

        lock (_gate)
        {
            _document.Mode = mode;
            Save();
        }
    }

    public bool DnsThroughTunnel()
    {
        lock (_gate)
            return _document.DnsThroughTunnel;
    }

    public void SetDnsThroughTunnel(bool on)
    {
        lock (_gate)
        {
            _document.DnsThroughTunnel = on;
            Save();
        }
    }

    private ProfileDto ToDto(ProfileRecord record)
    {
        var path = ProfilePath(record.Id);
        var config = File.Exists(path) ? ProfileSanitizer.Sanitize(File.ReadAllText(path)) : null;
        return new ProfileDto(
            record.Id, record.Name, config?.Server,
            NeedsCredentials: config?.NeedsCredentials ?? false,
            HasCredentials: record.Secret is not null && record.Username is not null,
            record.Username);
    }

    private Document Load()
    {
        try
        {
            return File.Exists(DocumentPath)
                ? JsonSerializer.Deserialize<Document>(File.ReadAllText(DocumentPath)) ?? new Document()
                : new Document();
        }
        catch (JsonException)
        {
            // Keep the unreadable file for inspection and start empty rather than refuse to run.
            File.Move(DocumentPath, DocumentPath + ".corrupt", overwrite: true);
            return new Document();
        }
    }

    private void Save()
    {
        // Write-then-rename so a crash never leaves half a file.
        var temporary = DocumentPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(_document, JsonOptions));
        File.Move(temporary, DocumentPath, overwrite: true);
    }
}
