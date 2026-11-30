using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using AloneVpn.Ipc;
using AloneVpn.Service;

namespace AloneVpn.Tests;

/// <summary>
/// The control channel must keep answering no matter how clients behave.
/// (An earlier version stopped for good after four clients connected and
/// said nothing: each one permanently took a listener with it.)
/// </summary>
[SupportedOSPlatform("windows")]
public class PipeControlServerTests : IDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMilliseconds(400);

    private readonly string _pipe = "AloneVpn.Test." + Guid.NewGuid().ToString("N");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "alonevpn-pipe-" + Guid.NewGuid().ToString("N"));
    private readonly PipeControlServer? _server;

    public PipeControlServerTests()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var log = new LogBuffer();
        var dispatcher = new ControlDispatcher(new FakeTunnel(), new ServiceStore(_directory, new FakeProtector()), log);
        _server = new PipeControlServer(dispatcher, log, _pipe, RequestTimeout);
        _server.Start();
    }

    public void Dispose()
    {
        _server?.Dispose();
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private async Task<NamedPipeClientStream> ConnectAsync()
    {
        var client = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(3000);
        return client;
    }

    private async Task<bool> StatusAnswersAsync()
    {
        await using var client = await ConnectAsync();
        var request = JsonSerializer.Serialize(new Request(1, Methods.Status), Protocol.Json) + "\n";
        await client.WriteAsync(Encoding.UTF8.GetBytes(request));
        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
        var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        return line is not null && JsonSerializer.Deserialize<Response>(line, Protocol.Json)!.Ok;
    }

    [Fact]
    public async Task Answers_many_requests_in_a_row()
    {
        if (_server is null)
            return;

        for (var i = 0; i < 150; i++)
            Assert.True(await StatusAnswersAsync(), $"request {i} was not answered");
    }

    [Fact]
    public async Task Answers_many_requests_at_once()
    {
        if (_server is null)
            return;

        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => StatusAnswersAsync()));

        Assert.All(answers, Assert.True);
    }

    [Fact]
    public async Task Clients_that_connect_and_say_nothing_do_not_stop_the_server()
    {
        if (_server is null)
            return;

        var silent = new List<NamedPipeClientStream>();
        try
        {
            for (var i = 0; i < 8; i++)
                silent.Add(await ConnectAsync());

            Assert.True(await StatusAnswersAsync(), "not answered while silent clients were connected");

            await Task.Delay(RequestTimeout + TimeSpan.FromMilliseconds(600)); // let all of them time out
            for (var i = 0; i < 10; i++)
                Assert.True(await StatusAnswersAsync(), $"request {i} after the timeouts was not answered");
        }
        finally
        {
            foreach (var client in silent)
                await client.DisposeAsync();
        }
    }

    [Fact]
    public async Task Clients_that_leave_without_reading_the_answer_do_not_stop_the_server()
    {
        if (_server is null)
            return;

        for (var i = 0; i < 8; i++)
        {
            await using var client = await ConnectAsync();
            await client.WriteAsync(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(new Request(1, Methods.Status), Protocol.Json) + "\n"));
        }

        for (var i = 0; i < 10; i++)
            Assert.True(await StatusAnswersAsync(), $"request {i} was not answered");
    }

    [Fact]
    public async Task Garbage_and_half_a_request_do_not_stop_the_server()
    {
        if (_server is null)
            return;

        await using (var garbage = await ConnectAsync())
            await garbage.WriteAsync("\0\0not json at all\n"u8.ToArray());
        await using (var half = await ConnectAsync())
            await half.WriteAsync("{\"id\":1,\"method\":"u8.ToArray()); // no newline, then gone

        Assert.True(await StatusAnswersAsync());
    }
}
