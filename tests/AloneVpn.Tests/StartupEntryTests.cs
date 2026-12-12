using AloneVpn.Ipc;

namespace AloneVpn.Tests;

/// <summary>
/// Against the real registry of the user running the tests, under a name of
/// its own that is removed again; the app's entry is never touched.
/// </summary>
public class StartupEntryTests : IDisposable
{
    private const string Program = @"C:\Program Files\AloneVpn\AloneVpnApp.exe";
    private readonly string _name = "AloneVpn.Test." + Guid.NewGuid().ToString("N");

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
            new StartupEntry(_name).Disable();
    }

    [Fact]
    public void The_stored_command_starts_the_program_in_the_background() =>
        Assert.Equal("\"C:\\Program Files\\AloneVpn\\AloneVpnApp.exe\" --background", StartupEntry.CommandFor(Program));

    [Fact]
    public void Enabling_and_disabling_is_seen_again()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var entry = new StartupEntry(_name);

        Assert.False(entry.IsEnabledFor(Program));

        entry.Enable(Program);
        Assert.True(entry.IsEnabledFor(Program));
        Assert.True(entry.IsEnabledFor(Program.ToUpperInvariant())); // Windows paths ignore case

        entry.Disable();
        Assert.False(entry.IsEnabledFor(Program));
        entry.Disable(); // nothing there any more: not an error
    }

    [Fact]
    public void An_entry_for_a_copy_elsewhere_does_not_count_and_is_replaced()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var entry = new StartupEntry(_name);
        entry.Enable(@"D:\old\AloneVpnApp.exe");

        Assert.False(entry.IsEnabledFor(Program));

        entry.Enable(Program);
        Assert.True(entry.IsEnabledFor(Program));
        Assert.False(entry.IsEnabledFor(@"D:\old\AloneVpnApp.exe"));
    }
}
