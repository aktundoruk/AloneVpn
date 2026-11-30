using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace AloneVpn.Ipc;

/// <summary>The outcome of asking a server for a profile.</summary>
public abstract record ServerProfileResult
{
    /// <summary>The server returned a profile.</summary>
    public sealed record Success(string Profile) : ServerProfileResult;

    /// <summary>
    /// The server's identity could not be verified (typically a self-signed
    /// certificate). Nothing was sent to it. The caller may show the
    /// fingerprint to the user and, if they accept it, ask again with it.
    /// </summary>
    public sealed record UntrustedCertificate(string Fingerprint) : ServerProfileResult;

    /// <summary>It did not work; the message is meant for the user.</summary>
    public sealed record Failed(string Message) : ServerProfileResult;
}

/// <summary>
/// Downloads a user's profile from an OpenVPN Access Server, the way the
/// official client's "import from URL" does: an HTTPS request to the server's
/// REST interface, authenticated with the VPN username and password.
/// </summary>
public static class AccessServerClient
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <param name="server">"vpn.example.com", "vpn.example.com:943" or a full https:// address.</param>
    /// <param name="trustedFingerprint">
    /// A certificate fingerprint the user has accepted for this server, from an
    /// earlier <see cref="ServerProfileResult.UntrustedCertificate"/>.
    /// </param>
    public static async Task<ServerProfileResult> FetchProfileAsync(
        string server, string username, string password, string? trustedFingerprint = null,
        CancellationToken cancellation = default)
    {
        if (ProfileAddress(server) is not { } address)
            return new ServerProfileResult.Failed("Sunucu adresi geçersiz. Örnek: vpn.ornek.com ya da 203.0.113.5");

        string? presented = null;
        using var handler = new HttpClientHandler
        {
            // The password must never follow a redirect to some other host.
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
            {
                if (errors == SslPolicyErrors.None)
                    return true;
                if (certificate is null)
                    return false;
                presented = Fingerprint(certificate.RawData);
                return presented == trustedFingerprint;
            },
        };

        try
        {
            return await FetchProfileAsync(handler, address, username, password, cancellation);
        }
        catch (HttpRequestException) when (presented is not null && presented != trustedFingerprint)
        {
            // The TLS handshake was refused before any request (and so before the password) was sent.
            return new ServerProfileResult.UntrustedCertificate(presented);
        }
        catch (HttpRequestException e)
        {
            return new ServerProfileResult.Failed($"Sunucuya ulaşılamadı: {e.Message}");
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new ServerProfileResult.Failed("Sunucu zamanında yanıt vermedi.");
        }
    }

    /// <summary>Sends the request through <paramref name="handler"/> and interprets the answer.</summary>
    internal static async Task<ServerProfileResult> FetchProfileAsync(
        HttpMessageHandler handler, Uri address, string username, string password, CancellationToken cancellation)
    {
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout };
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")));

        using var response = await client.SendAsync(request, cancellation);
        var body = await response.Content.ReadAsStringAsync(cancellation);

        if (response.StatusCode == HttpStatusCode.OK)
            return body.Contains("remote ", StringComparison.Ordinal)
                ? new ServerProfileResult.Success(body)
                : new ServerProfileResult.Failed("Sunucu bir profil yerine başka bir şey gönderdi.");

        var message = ErrorMessage(body);
        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized when message.Contains("CRV1", StringComparison.Ordinal)
                => new ServerProfileResult.Failed(
                    "Bu hesap iki adımlı doğrulama istiyor; profil bu yolla alınamıyor. Profil dosyasını içe aktarın."),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                => new ServerProfileResult.Failed("Sunucu kullanıcı adını ya da parolayı kabul etmedi."),
            HttpStatusCode.NotFound
                => new ServerProfileResult.Failed(
                    "Bu adreste profil veren bir OpenVPN Access Server bulunamadı. Profil dosyasını içe aktarın."),
            _ => new ServerProfileResult.Failed(
                $"Sunucu profili vermedi ({(int)response.StatusCode}{(message.Length > 0 ? ": " + message : "")})."),
        };
    }

    /// <summary>The address of the profile download for what the user typed; null if it is not a server address.</summary>
    internal static Uri? ProfileAddress(string server)
    {
        var text = server.Trim();
        if (text.Length == 0 || text.Any(char.IsWhiteSpace))
            return null;
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return null; // the password would travel unencrypted
        if (!text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            text = "https://" + text;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Host.Length == 0 || uri.UserInfo.Length > 0)
            return null;
        return new UriBuilder(Uri.UriSchemeHttps, uri.Host, uri.Port, "/rest/GetUserlogin").Uri;
    }

    /// <summary>SHA-256 of a certificate, written as colon-separated hex.</summary>
    internal static string Fingerprint(byte[] certificate) =>
        string.Join(':', SHA256.HashData(certificate).Select(b => b.ToString("X2")));

    /// <summary>Access Server reports errors as a small XML document; this extracts its message.</summary>
    private static string ErrorMessage(string body)
    {
        try
        {
            var error = XDocument.Parse(body).Root;
            return (error?.Element("Message")?.Value ?? error?.Element("Synopsis")?.Value ?? "").Trim();
        }
        catch (System.Xml.XmlException)
        {
            return "";
        }
    }
}
