using AloneVpn.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace AloneVpn.App.Views;

/// <summary>
/// Says in a few words, beside the clock, that the connection dropped, came
/// back or ended while the main window is closed. One window, shown again for
/// each message; it never takes the keyboard from what the user is doing.
/// </summary>
public partial class TrayNoticeWindow : Window
{
    private static readonly TimeSpan Stay = TimeSpan.FromSeconds(8);

    private readonly DispatcherTimer _leave;

    public TrayNoticeWindow()
    {
        InitializeComponent();
        _leave = new DispatcherTimer { Interval = Stay };
        _leave.Tick += (_, _) => Dismiss();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
                TrayPlacement.Place(this);
        };
    }

    /// <summary>The user clicked the message: they want to see more.</summary>
    public event Action? MainWindowWanted;

    /// <param name="state">The mark beside the text: the same three as the icon's.</param>
    public void Announce(string heading, string body, TrayState state)
    {
        Heading.Text = heading;
        Body.Text = body;
        Body.IsVisible = body.Length > 0;
        Mark.Classes.Set("on", state == TrayState.On);
        Mark.Classes.Set("busy", state == TrayState.Busy);
        ShieldCheckIcon.IsVisible = state == TrayState.On;
        ShieldIcon.IsVisible = state != TrayState.On;

        _leave.Stop();
        TrayPlacement.Place(this);
        Show();
        _leave.Start();
    }

    public void Dismiss()
    {
        _leave.Stop();
        Hide();
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        Dismiss();
        MainWindowWanted?.Invoke();
    }
}
