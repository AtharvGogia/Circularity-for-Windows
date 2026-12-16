using System.Windows;

namespace Circularity;

/// <summary>
/// Asks people who had Circularity before the count was on by default whether to join it. Shown once, and
/// nothing is sent unless they say yes: closing it means no. It doesn't take the keyboard when it
/// appears, so a key pressed in another app can't answer it.
/// </summary>
internal partial class UsageWindow : Window
{
    /// <summary>Whether "Count me in" was clicked.</summary>
    public bool Accepted { get; private set; }

    public UsageWindow() => InitializeComponent();

    private void Yes_Click(object sender, RoutedEventArgs e)
    {
        Accepted = true;
        Close();
    }

    private void No_Click(object sender, RoutedEventArgs e) => Close();

    private void Details_Click(object sender, RoutedEventArgs e) => SettingsWindow.OpenUsageDetails();
}
