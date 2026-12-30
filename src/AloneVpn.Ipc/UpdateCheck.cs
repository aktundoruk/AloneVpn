using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace AloneVpn.Ipc;

/// <summary>
/// A published version newer than the running one.
/// <paramref name="InstallerUrl"/> is null when the release carries no setup
/// program this code is willing to run; the user can then only be sent to
/// <paramref name="PageUrl"/>.
/// </summary>
/// <param name="Releases">
/// Every published version newer than the running one, newest first: someone
/// who skipped a few versions is told about all of them, in particular about
/// anything one of them needs done on the server.
/// </param>
public sealed record AvailableUpdate(
    string Version, string PageUrl, string? InstallerUrl, string? InstallerSha256, long InstallerSize,
    IReadOnlyList<ReleaseNotes>? Releases = null)
{
    public bool HasInstaller => InstallerUrl is not null && InstallerSha256 is not null;

    public bool NeedsServerChange => Releases?.Any(r => r.NeedsServerChange) == true;
}

/// <summary>Carries a message meant for the user.</summary>
public sealed class UpdateException(string message) : Exception(message);

/// <summary>
/// Finds out whether a newer AloneVpn has been published and fetches its setup
/// program. Nothing here installs anything: the caller decides, and the user is
/// free to stay on the version they have.
///
/// The source is the project's releases on GitHub. Each system is released on
/// its own: a release counts when it is neither a draft nor a pre-release and
/// its tag is this system's prefix and a version number ("v0.3.0" for Windows,
/// "mac-v0.5.0" for macOS, see <see cref="TagPrefix"/>).
/// Its setup program must be named AloneVpn-Setup-&lt;version&gt;.exe (Windows) or
/// .pkg (macOS), be served
/// from this project's own release downloads, and carry the SHA-256 GitHub
/// records for every uploaded file; the download is checked against it before
/// it is handed to anyone. The request names only the program and its version.
/// </summary>
public static class UpdateCheck
{
    public const string Repository = "aktundoruk/AloneVpn";

    // The recent releases rather than only the latest: the notes of every version
    // between the running one and the newest are shown.
    private const string LatestRelease = "https://api.github.com/repos/" + Repository + "/releases?per_page=30";
    private const string ReleasesPage = "https://github.com/" + Repository + "/releases";
    private const string DownloadPrefix = ReleasesPage + "/download/";
    private const long MaxInstallerSize = 400L * 1024 * 1024;

    /// <summary>
    /// The start of this system's release tags. Windows keeps the plain "v" the
    /// versions before this split understand (they ignore other tags); macOS has
    /// releases and version numbers of its own.
    /// </summary>
    public static string TagPrefix => OperatingSystem.IsMacOS() ? "mac-v" : "v";

    /// <summary>The version a tag of this system names, or null for another system's tag or no version.</summary>
    internal static Version? TagVersion(string tag) =>
        tag.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase) ? Normalize(tag[TagPrefix.Length..]) : null;

    /// <summary>What this system installs from: Inno Setup's program on Windows, an installer package on macOS.</summary>
    public static string InstallerExtension => OperatingSystem.IsMacOS() ? ".pkg" : ".exe";

    /// <summary>The release asset this system installs, e.g. AloneVpn-Setup-0.6.0.pkg.</summary>
    public static string InstallerName(string version) => $"AloneVpn-Setup-{version}{InstallerExtension}";

    /// <summary>The page of this system's release of <paramref name="version"/>; all releases when it is not a version.</summary>
    public static string ReleasePage(string version) =>
        Normalize(version) is { } known ? $"{ReleasesPage}/tag/{TagPrefix}{known}" : ReleasesPage;

    /// <summary>
    /// The newest published version when it is newer than <paramref name="currentVersion"/>,
    /// otherwise null (also when nothing has been published yet).
    /// </summary>
    /// <exception cref="UpdateException">The answer could not be obtained.</exception>
    public static Task<AvailableUpdate?> LatestAsync(string currentVersion, CancellationToken cancellation = default) =>
        LatestAsync(new SocketsHttpHandler(), currentVersion, cancellation);

    internal static async Task<AvailableUpdate?> LatestAsync(
        HttpMessageHandler handler, string currentVersion, CancellationToken cancellation)
    {
        using var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 2 * 1024 * 1024,
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestRelease);
        request.Headers.UserAgent.ParseAdd("AloneVpn/" + (Normalize(currentVersion)?.ToString() ?? "0"));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        try
        {
            using var response = await client.SendAsync(request, cancellation);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null; // no release yet
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"Güncelleme bilgisi alınamadı (sunucu yanıtı {(int)response.StatusCode}).");
            return Parse(await response.Content.ReadAsStringAsync(cancellation), currentVersion);
        }
        catch (Exception e) when (e is HttpRequestException or IOException
                                  || (e is OperationCanceledException && !cancellation.IsCancellationRequested))
        {
            throw new UpdateException("Güncelleme bilgisine ulaşılamadı. İnternet bağlantınızı denetleyin.");
        }
    }

    /// <summary>
    /// Reads GitHub's description of one release or of a list of them; null
    /// when none is a usable version newer than <paramref name="currentVersion"/>.
    /// The newest one is the update; the others in between only add their notes.
    /// </summary>
    internal static AvailableUpdate? Parse(string json, string currentVersion)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var releases = root.ValueKind switch
            {
                JsonValueKind.Array => root.EnumerateArray().ToList(),
                JsonValueKind.Object => [root],
                _ => [],
            };

            var newer = releases
                .Where(r => r.ValueKind == JsonValueKind.Object && !Flag(r, "draft") && !Flag(r, "prerelease"))
                .Select(r => (Release: r, Version: TagVersion(Text(r, "tag_name"))))
                .Where(r => r.Version is not null && IsNewer(r.Version.ToString(), currentVersion))
                .GroupBy(r => r.Version!)
                .Select(g => g.First())
                .OrderByDescending(r => r.Version)
                .ToList();
            if (newer.Count == 0)
                return null;

            var notes = newer.Select(r => ReleaseNotes.Parse(r.Version!.ToString(), Text(r.Release, "body"))).ToList();
            return ParseRelease(newer[0].Release, newer[0].Version!) with { Releases = notes };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The release that would be installed: its page and, when it can be trusted, its setup program.</summary>
    private static AvailableUpdate ParseRelease(JsonElement release, Version version)
    {
        var page = Text(release, "html_url");
        if (!page.StartsWith(ReleasesPage + "/", StringComparison.Ordinal))
            page = ReleasesPage;

        var expectedName = InstallerName(version.ToString());
        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object
                    || !Text(asset, "name").Equals(expectedName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var url = Text(asset, "browser_download_url");
                var digest = Sha256(Text(asset, "digest"));
                var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : 0;
                if (url.StartsWith(DownloadPrefix, StringComparison.Ordinal) && digest is not null
                    && size is > 0 and <= MaxInstallerSize)
                    return new AvailableUpdate(version.ToString(), page, url, digest, size);
            }
        }

        return new AvailableUpdate(version.ToString(), page, null, null, 0);
    }

    /// <summary>Whether <paramref name="candidate"/> is a later version than <paramref name="current"/>.</summary>
    public static bool IsNewer(string candidate, string current) =>
        Normalize(candidate) is { } a && Normalize(current) is { } b && a > b;

    /// <summary>"v0.3" and "0.3.0" are the same version; anything that is not plain numbers is none.</summary>
    private static Version? Normalize(string text)
    {
        text = text.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
            text = text[1..];
        if (text.Length == 0 || text.Any(c => c != '.' && !char.IsAsciiDigit(c)))
            return null;
        if (!text.Contains('.'))
            text += ".0";
        return Version.TryParse(text, out var version) && version.Revision <= 0
            ? new Version(version.Major, version.Minor, Math.Max(version.Build, 0))
            : null;
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>"sha256:&lt;64 hex digits&gt;" as lower-case hex, otherwise null.</summary>
    private static string? Sha256(string digest)
    {
        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var hex = digest[prefix.Length..];
        return hex.Length == 64 && hex.All(char.IsAsciiHexDigit) ? hex.ToLowerInvariant() : null;
    }

    /// <summary>
    /// Downloads the update's setup program into <paramref name="directory"/> and
    /// returns its path once its size and SHA-256 match what the release states.
    /// A file that does not match is deleted, never returned.
    /// </summary>
    /// <param name="progress">Receives the share downloaded so far, 0 to 1.</param>
    /// <exception cref="UpdateException">The download failed or did not match.</exception>
    public static Task<string> DownloadAsync(
        AvailableUpdate update, string directory, IProgress<double>? progress = null,
        CancellationToken cancellation = default) =>
        DownloadAsync(new SocketsHttpHandler(), update, directory, progress, cancellation);

    internal static async Task<string> DownloadAsync(
        HttpMessageHandler handler, AvailableUpdate update, string directory, IProgress<double>? progress,
        CancellationToken cancellation)
    {
        if (!update.HasInstaller || !update.InstallerUrl!.StartsWith(DownloadPrefix, StringComparison.Ordinal)
            || Normalize(update.Version) is not { } version)
            throw new UpdateException("Bu sürümün kurulum dosyası yok.");

        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, InstallerName(version.ToString()));
        var partial = target + ".part";

        // Left over from an earlier attempt that was not followed through.
        if (File.Exists(target) && await MatchesAsync(target, update, cancellation))
        {
            progress?.Report(1);
            return target;
        }

        try
        {
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };
            using var request = new HttpRequestMessage(HttpMethod.Get, update.InstallerUrl);
            request.Headers.UserAgent.ParseAdd("AloneVpn/" + version);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
            if (!response.IsSuccessStatusCode)
                throw new UpdateException(
                    $"Güncelleme indirilemedi (sunucu yanıtı {((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)}).");

            await using (var source = await response.Content.ReadAsStreamAsync(cancellation))
            await using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellation)) > 0)
                {
                    total += read;
                    if (total > update.InstallerSize)
                        throw new UpdateException("İndirilen dosya beklenenden büyük; kurulmadı.");
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellation);
                    progress?.Report((double)total / update.InstallerSize);
                }
            }

            if (!await MatchesAsync(partial, update, cancellation))
                throw new UpdateException("İndirilen dosya doğrulanamadı; kurulmadı. Daha sonra yeniden deneyin.");

            File.Move(partial, target, overwrite: true);
            return target;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException
                                  || (e is OperationCanceledException && !cancellation.IsCancellationRequested))
        {
            throw new UpdateException("Güncelleme indirilemedi. İnternet bağlantınızı denetleyip yeniden deneyin.");
        }
        finally
        {
            try
            {
                File.Delete(partial);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // nothing depends on it
            }
        }
    }

    private static async Task<bool> MatchesAsync(string path, AvailableUpdate update, CancellationToken cancellation)
    {
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length != update.InstallerSize)
                return false;
            var hash = await SHA256.HashDataAsync(file, cancellation);
            return Convert.ToHexStringLower(hash) == update.InstallerSha256;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
