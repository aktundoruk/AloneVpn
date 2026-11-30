using AloneVpn.Ipc;

namespace AloneVpn.Tests;

public class DesktopAppsTests
{
    [Fact]
    public void Typical_entry_gives_name_and_command_without_placeholders()
    {
        var app = DesktopApps.Parse(
            """
            [Desktop Entry]
            Name=Discord
            Name[tr]=Discord
            Comment=All-in-one voice and text chat
            Exec=/usr/share/discord/Discord %U
            Type=Application
            Categories=Network;InstantMessaging;

            [Desktop Action NewWindow]
            Name=New Window
            Exec=/usr/share/discord/Discord --new-window
            """);

        Assert.Equal(new DesktopApp("Discord", "/usr/share/discord/Discord"), app);
    }

    [Fact]
    public void Flatpak_entry_keeps_its_arguments()
    {
        var app = DesktopApps.Parse(
            "[Desktop Entry]\nName=Discord\nType=Application\n" +
            "Exec=/usr/bin/flatpak run --branch=stable --arch=x86_64 --command=discord com.discordapp.Discord @@u %U @@\n");

        Assert.Equal(
            "/usr/bin/flatpak run --branch=stable --arch=x86_64 --command=discord com.discordapp.Discord @@u @@",
            app!.CommandLine);
    }

    [Theory]
    [InlineData("NoDisplay=true")]
    [InlineData("Hidden=true")]
    [InlineData("Terminal=true")]
    [InlineData("Type=Link")]
    public void Entries_a_menu_would_not_show_are_skipped(string line) =>
        Assert.Null(DesktopApps.Parse($"[Desktop Entry]\nName=X\nExec=x\n{line}\n"));

    [Fact]
    public void Entry_without_a_command_is_skipped() =>
        Assert.Null(DesktopApps.Parse("[Desktop Entry]\nName=X\nType=Application\n"));

    [Theory]
    [InlineData("discord", new[] { "discord" })]
    [InlineData("  flatpak   run  com.x.Y ", new[] { "flatpak", "run", "com.x.Y" })]
    [InlineData("\"/opt/My App/app\" --flag", new[] { "/opt/My App/app", "--flag" })]
    [InlineData("sh -c 'echo \"a b\"'", new[] { "sh", "-c", "echo \"a b\"" })]
    [InlineData("a\\ b c", new[] { "a b", "c" })]
    [InlineData("app \"\"", new[] { "app", "" })]
    [InlineData("", new string[0])]
    public void Command_lines_are_split_like_a_shell_would(string commandLine, string[] expected) =>
        Assert.Equal(expected, DesktopApps.SplitCommandLine(commandLine));

    [Fact]
    public void Nothing_in_a_command_line_is_expanded() =>
        Assert.Equal(["echo", "$(id)", "`id`", "$HOME", "~"], DesktopApps.SplitCommandLine("echo $(id) `id` $HOME ~"));

    [Fact]
    public void A_path_with_spaces_survives_parse_then_split()
    {
        var app = DesktopApps.Parse("[Desktop Entry]\nName=My App\nType=Application\nExec=\"/opt/My App/run\" %f\n");

        Assert.Equal(["/opt/My App/run"], DesktopApps.SplitCommandLine(app!.CommandLine));
    }
}
