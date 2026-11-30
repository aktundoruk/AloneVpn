using System.Net;
using System.Text;
using AloneVpn.Ipc;

namespace AloneVpn.Tests;

public class AccessServerClientTests
{
    /// <summary>Answers every request with a fixed response and remembers what was asked.</summary>
    private sealed class FakeServer(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private static readonly Uri Address = new("https://vpn.example.net/rest/GetUserlogin");

    private static string Error(string message) =>
        $"<?xml version=\"1.0\"?><Error><Type>Authorization Required</Type><Synopsis>x</Synopsis><Message>{message}</Message></Error>";

    [Theory]
    [InlineData("vpn.example.net", "https://vpn.example.net/rest/GetUserlogin")]
    [InlineData("  vpn.example.net  ", "https://vpn.example.net/rest/GetUserlogin")]
    [InlineData("vpn.example.net:943", "https://vpn.example.net:943/rest/GetUserlogin")]
    [InlineData("203.0.113.5", "https://203.0.113.5/rest/GetUserlogin")]
    [InlineData("https://vpn.example.net/?src=connect", "https://vpn.example.net/rest/GetUserlogin")]
    public void Typed_server_becomes_the_profile_address(string typed, string expected) =>
        Assert.Equal(expected, AccessServerClient.ProfileAddress(typed)!.ToString());

    [Theory]
    [InlineData("")]
    [InlineData("vpn example.net")]
    [InlineData("http://vpn.example.net")]        // would send the password unencrypted
    [InlineData("https://user:pw@vpn.example.net")]
    public void Unusable_server_addresses_are_refused(string typed) =>
        Assert.Null(AccessServerClient.ProfileAddress(typed));

    [Fact]
    public async Task Profile_is_returned_and_credentials_are_sent_as_basic_auth()
    {
        var server = new FakeServer(HttpStatusCode.OK, "client\nremote vpn.example.net 1194 udp\nauth-user-pass\n");

        var result = await AccessServerClient.FetchProfileAsync(server, Address, "kullanici", "pärola", default);

        Assert.Contains("remote vpn.example.net", Assert.IsType<ServerProfileResult.Success>(result).Profile);
        Assert.Equal("Basic", server.Request!.Headers.Authorization!.Scheme);
        Assert.Equal("kullanici:pärola",
            Encoding.UTF8.GetString(Convert.FromBase64String(server.Request.Headers.Authorization.Parameter!)));
    }

    [Fact]
    public async Task Rejected_credentials_are_reported_as_such()
    {
        var server = new FakeServer(HttpStatusCode.Unauthorized, Error("Authentication failed"));

        var result = await AccessServerClient.FetchProfileAsync(server, Address, "kullanici", "wrong", default);

        Assert.Contains("kabul etmedi", Assert.IsType<ServerProfileResult.Failed>(result).Message);
    }

    [Fact]
    public async Task Two_factor_challenge_is_explained()
    {
        var server = new FakeServer(HttpStatusCode.Unauthorized, Error("CRV1:R,E:abc:ZG9ydWs=:Enter Authenticator Code"));

        var result = await AccessServerClient.FetchProfileAsync(server, Address, "kullanici", "pw", default);

        Assert.Contains("iki adımlı", Assert.IsType<ServerProfileResult.Failed>(result).Message);
    }

    [Fact]
    public async Task Server_without_the_interface_is_explained()
    {
        var server = new FakeServer(HttpStatusCode.NotFound, "<html>not found</html>");

        var result = await AccessServerClient.FetchProfileAsync(server, Address, "kullanici", "pw", default);

        Assert.Contains("bulunamadı", Assert.IsType<ServerProfileResult.Failed>(result).Message);
    }

    [Fact]
    public async Task A_web_page_instead_of_a_profile_is_not_accepted()
    {
        var server = new FakeServer(HttpStatusCode.OK, "<html><body>Login</body></html>");

        var result = await AccessServerClient.FetchProfileAsync(server, Address, "kullanici", "pw", default);

        Assert.IsType<ServerProfileResult.Failed>(result);
    }

    [Fact]
    public void Fingerprint_is_colon_separated_sha256() =>
        Assert.Equal(
            "BA:78:16:BF:8F:01:CF:EA:41:41:40:DE:5D:AE:22:23:B0:03:61:A3:96:17:7A:9C:B4:10:FF:61:F2:00:15:AD",
            AccessServerClient.Fingerprint("abc"u8.ToArray()));
}
