using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;

namespace Circularity;

internal enum GestureAppMode { OnlyListed, AllExceptListed }

/// <summary>An app rule matches by process name, even if the executable moves or the app has several windows.</summary>
internal sealed record GestureApp(string ProcessName, string DisplayName, bool Enabled = true)
{
    /// <summary>The apps supported before this was configurable, so existing installs keep working as before.</summary>
    public static IReadOnlyList<GestureApp> Defaults { get; } = Array.AsReadOnly(new GestureApp[]
    {
        new("explorer", "File Explorer"),
        new("msedge", "Microsoft Edge"),
        new("chrome", "Google Chrome"),
        new("firefox", "Mozilla Firefox"),
        new("brave", "Brave"),
        new("opera", "Opera"),
        new("vivaldi", "Vivaldi"),
        new("olk", "Outlook (new)"),
        new("outlook", "Outlook (classic)"),
        new("thunderbird", "Thunderbird"),
    });

    public static bool IsBuiltIn(string processName) =>
        Defaults.Any(app => string.Equals(app.ProcessName, processName, StringComparison.OrdinalIgnoreCase));

    public static string NormalizeProcessName(string? processName)
    {
        string name = processName?.Trim() ?? "";
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4].TrimEnd() : name;
    }
}

/// <summary>A snapshot the hook can read without locking or touching the Settings window's list.</summary>
internal sealed class GestureAppRules(GestureAppMode mode, IEnumerable<GestureApp> apps)
{
    private readonly FrozenSet<string> _enabled = apps.Where(app => app.Enabled)
        .Select(app => app.ProcessName).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>When Windows can't identify the foreground app, leave the gesture to that app.</summary>
    public bool Allows(string? processName) => !string.IsNullOrWhiteSpace(processName) &&
        (mode == GestureAppMode.AllExceptListed ? !_enabled.Contains(processName) : _enabled.Contains(processName));
}
