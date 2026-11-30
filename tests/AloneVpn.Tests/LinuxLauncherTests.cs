using System.Runtime.Versioning;
using System.Text.Json;
using AloneVpn.Ipc;
using AloneVpn.Linux;
using AloneVpn.Service;

namespace AloneVpn.Tests;

[SupportedOSPlatform("linux")]
public class LinuxLauncherTests
{
    [Fact]
    public void Program_is_started_in_the_namespace_as_the_caller_and_never_as_root()
    {
        var plan = LinuxLauncher.Command(
            "alonevpn", new CallerIdentity(1000, 1001), "/home/u", ["discord", "--start-minimized"]);

        Assert.Equal(
            ["netns", "exec", "alonevpn", "setpriv", "--reuid=1000", "--regid=1001", "--init-groups", "--",
             "/bin/sh", "-c", LinuxLauncher.Script, "alonevpn-launch", "/home/u",
             "discord", "--start-minimized"],
            plan);
    }

    [Fact]
    public void Program_arguments_are_passed_as_arguments_not_as_shell_text()
    {
        var plan = LinuxLauncher.Command(
            "alonevpn", new CallerIdentity(1000, 1000), "/", ["sh", "-c", "echo $(id); rm -rf ~"]);

        // The only shell text is our fixed script; what the user sent stays one argument.
        Assert.Equal(LinuxLauncher.Script, plan[10]);
        Assert.Equal("echo $(id); rm -rf ~", plan[^1]);
        Assert.DoesNotContain("rm -rf", LinuxLauncher.Script);
    }

    [Fact]
    public void Environment_values_are_quoted_so_nothing_in_them_runs()
    {
        var file = LinuxLauncher.EnvironmentScript(new Dictionary<string, string>
        {
            ["DISPLAY"] = ":0",
            ["TRICKY"] = "it's $(reboot) `id`; echo \"x\"",
            ["MULTI"] = "line1\nline2",
        });

        Assert.Equal(
            "DISPLAY=':0'\n" +
            "MULTI='line1\nline2'\n" +
            "TRICKY='it'\\''s $(reboot) `id`; echo \"x\"'\n",
            file);
    }

    [Theory]
    [InlineData("BASH_FUNC_x%%")] // exported shell function
    [InlineData("has space")]
    [InlineData("1LEADING_DIGIT")]
    [InlineData("a=b")]
    [InlineData("")]
    public void Names_a_shell_cannot_assign_are_left_out(string name) =>
        Assert.Equal("", LinuxLauncher.EnvironmentScript(new Dictionary<string, string> { [name] = "value" }));

    [Fact]
    public void Launch_request_reaches_the_tunnel_with_the_caller()
    {
        var directory = Path.Combine(Path.GetTempPath(), "alonevpn-launch-" + Guid.NewGuid().ToString("N"));
        try
        {
            var tunnel = new FakeTunnel();
            var dispatcher = new ControlDispatcher(tunnel, new ServiceStore(directory, new FakeProtector()), new LogBuffer());
            var request = new Request(1, Methods.Launch, JsonSerializer.SerializeToElement(
                new LaunchRequest(["discord"], new Dictionary<string, string> { ["DISPLAY"] = ":0" }, "/home/u"), Protocol.Json));

            var response = JsonSerializer.Deserialize<Response>(
                dispatcher.Handle(JsonSerializer.Serialize(request, Protocol.Json), new CallerIdentity(1000, 1000)),
                Protocol.Json)!;

            Assert.True(response.Ok, response.Error);
            Assert.Equal(new CallerIdentity(1000, 1000), tunnel.Launched!.Value.Caller);
            Assert.Equal(["discord"], tunnel.Launched.Value.Request.Command);
            Assert.Equal(":0", tunnel.Launched.Value.Request.Environment!["DISPLAY"]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
