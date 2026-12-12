using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Circularity;

internal partial class SettingsWindow
{
    private readonly Func<IReadOnlyList<string>> _recentlyIgnoredApps;

    private void GestureAppMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || GestureAppModeCombo.SelectedIndex < 0)
            return;
        _settings.GestureAppMode = GestureAppModeCombo.SelectedIndex == 1 ? GestureAppMode.AllExceptListed : GestureAppMode.OnlyListed;
        BuildRecentlyIgnoredApps();
        Publish();
    }

    private void BuildGestureApps()
    {
        GestureAppsPanel.Children.Clear();
        foreach (var app in _settings.GestureApps)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
            if (!GestureApp.IsBuiltIn(app.ProcessName))
            {
                var remove = new Button { Content = "Remove", Margin = new Thickness(8, 0, 0, 0) };
                AutomationProperties.SetName(remove, $"Remove {app.DisplayName}");
                remove.Click += (_, _) =>
                {
                    _settings.GestureApps.RemoveAt(GestureAppIndex(app.ProcessName));
                    BuildGestureApps();
                    AddGestureAppButton.Focus();
                    Publish();
                };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
            }

            var check = new CheckBox { IsChecked = app.Enabled, Content = GestureAppLabel(app), MinWidth = 0 };
            AutomationProperties.SetName(check, $"{app.DisplayName} ({app.ProcessName})");
            check.Click += (_, _) =>
            {
                _settings.GestureApps[GestureAppIndex(app.ProcessName)] = app with { Enabled = check.IsChecked == true };
                BuildRecentlyIgnoredApps();
                Publish();
            };
            row.Children.Add(check);
            GestureAppsPanel.Children.Add(row);
        }
        BuildRecentlyIgnoredApps();
    }

    /// <summary>Lists recently ignored apps that can be allowed; hidden in "all except these" mode where blocked apps are already listed below.</summary>
    private void BuildRecentlyIgnoredApps()
    {
        RecentlyIgnoredList.Children.Clear();
        if (_settings.GestureAppMode == GestureAppMode.AllExceptListed)
        {
            RecentlyIgnoredPanel.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (string processName in _recentlyIgnoredApps())
        {
            int index = GestureAppIndex(processName);
            var app = index < 0 ? new GestureApp(processName, processName) : _settings.GestureApps[index];
            if (index >= 0 && app.Enabled)
                continue;

            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var button = new Button { Content = "Allow", Margin = new Thickness(8, 0, 0, 0) };
            AutomationProperties.SetName(button, $"Allow {app.DisplayName}");
            button.Click += (_, _) => EnableGestureApp(app);
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
            row.Children.Add(GestureAppLabel(app));
            RecentlyIgnoredList.Children.Add(row);
        }
        RecentlyIgnoredPanel.Visibility = RecentlyIgnoredList.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static TextBlock GestureAppLabel(GestureApp app)
    {
        var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        label.Inlines.Add(new Run(app.DisplayName));
        if (!string.Equals(app.DisplayName, app.ProcessName, StringComparison.Ordinal))
        {
            var process = new TextBlock { Text = $"  ({app.ProcessName})", Opacity = 0.65 };
            label.Inlines.Add(new InlineUIContainer(process) { BaselineAlignment = BaselineAlignment.Baseline });
        }
        label.ToolTip = $"{app.DisplayName} ({app.ProcessName})";
        return label;
    }

    private int GestureAppIndex(string name) => _settings.GestureApps.FindIndex(
        app => string.Equals(app.ProcessName, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>One row per process. Picking an app again enables its existing rule.</summary>
    private void EnableGestureApp(GestureApp app)
    {
        int index = GestureAppIndex(app.ProcessName);
        if (index < 0)
            _settings.GestureApps.Insert(0, app with { Enabled = true });
        else if (_settings.GestureApps[index].Enabled)
            return;
        else
            _settings.GestureApps[index] = _settings.GestureApps[index] with { Enabled = true };
        BuildGestureApps();
        AddGestureAppButton.Focus();
        Publish();
    }

    private void AddGestureApp_Click(object sender, RoutedEventArgs e)
    {
        var picker = new GestureAppPicker(_settings.Theme) { Owner = this };
        if (picker.ShowDialog() == true && picker.SelectedApp is { } app)
            EnableGestureApp(app);
    }
}
