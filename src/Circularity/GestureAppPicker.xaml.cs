using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Circularity;

/// <summary>Choose a running app or an executable without needing to know its process name.</summary>
internal partial class GestureAppPicker : Window
{
    private sealed record Choice(GestureApp App, ImageSource? Icon);

    public GestureApp? SelectedApp { get; private set; }

    public GestureAppPicker(AppTheme theme)
    {
        InitializeComponent();
        Theme.ApplyTo(this, theme);
        Loaded += async (_, _) =>
        {
            // Some process paths are slow to read. Browse and Cancel can still be used while the list fills.
            var choices = await Task.Run(FindRunningApps);
            if (!IsVisible)
                return;
            RunningApps.ItemsSource = choices;
            StatusText.Text = "No running apps found.";
            StatusText.Visibility = choices.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        };
    }

    /// <summary>Processes with a visible main window are the ones a user can actually drag from.</summary>
    private static Choice[] FindRunningApps()
    {
        var choices = new Dictionary<string, Choice>(StringComparer.OrdinalIgnoreCase);
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception ex) when (CannotReadApp(ex))
        {
            return Array.Empty<Choice>();
        }
        foreach (var process in processes)
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId || process.MainWindowHandle == IntPtr.Zero)
                        continue;
                    string name = process.ProcessName;
                    if (string.IsNullOrWhiteSpace(name) || choices.ContainsKey(name))
                        continue;
                    string? path = ExecutablePath(process);
                    choices.Add(name, new Choice(DescribeApp(name, path), ReadIcon(path)));
                }
                catch (Exception ex) when (CannotReadApp(ex))
                {
                    // An app may have closed while the list was being built.
                }
            }
        }
        return choices.Values.OrderBy(choice => choice.App.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static string? ExecutablePath(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch (Exception ex) when (CannotReadApp(ex)) { return null; }
    }

    private static GestureApp DescribeApp(string name, string? path)
    {
        if (path != null)
        {
            try
            {
                string? description = FileVersionInfo.GetVersionInfo(path).FileDescription;
                if (!string.IsNullOrWhiteSpace(description))
                    return new GestureApp(name, description.Trim());
            }
            catch (Exception ex) when (CannotReadApp(ex))
            {
                // The process name is enough to add the app when metadata isn't available.
            }
        }
        return new GestureApp(name, name);
    }

    private static ImageSource? ReadIcon(string? path)
    {
        if (path == null)
            return null;
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null)
                return null;
            var image = AppIcon.ToImageSource(icon);
            image.Freeze(); // The picker displays this on the UI thread.
            return image;
        }
        catch (Exception ex) when (CannotReadApp(ex))
        {
            return null;
        }
    }

    private static bool CannotReadApp(Exception ex) => ex is
        InvalidOperationException or ExternalException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private void RunningApps_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        AddButton.IsEnabled = RunningApps.SelectedItem != null;

    private void Add_Click(object sender, RoutedEventArgs e) => AddSelected();

    private void RunningApps_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(RunningApps, source) is ListBoxItem)
            AddSelected();
    }

    private void AddSelected()
    {
        if (RunningApps.SelectedItem is not Choice choice)
            return;
        SelectedApp = choice.App;
        DialogResult = true;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose an app", Filter = "Apps (*.exe)|*.exe" };
        if (dialog.ShowDialog(this) != true || !string.Equals(Path.GetExtension(dialog.FileName), ".exe", StringComparison.OrdinalIgnoreCase))
            return;
        string name = Path.GetFileNameWithoutExtension(dialog.FileName);
        if (string.IsNullOrWhiteSpace(name))
            return;
        SelectedApp = DescribeApp(name, dialog.FileName);
        DialogResult = true;
    }
}
