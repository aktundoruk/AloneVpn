using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AloneVpn.App.Views;

/// <summary>
/// Tells the user, the first time they close the main window, that the app
/// stays beside the clock. The dialog's result is true when they would rather
/// quit; closing it any other way means "fine, stay".
/// </summary>
public partial class CloseNoticeWindow : Window
{
    public CloseNoticeWindow()
    {
        InitializeComponent();
        WindowChrome.MatchCaption(this, "AvWindow");
    }

    private void OnStay(object? sender, RoutedEventArgs e) => Close(false);

    private void OnQuit(object? sender, RoutedEventArgs e) => Close(true);
}
