using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using Circularity.Engine;
using Forms = System.Windows.Forms;

namespace Circularity;

// Files arriving: the gesture, the hotkey, and other launches.
public partial class App
{
    // Explorer launches one copy per selected file for "Convert with Circularity", each handing its
    // file over separately, so files arriving close together are gathered into one wheel.
    private readonly List<string> _incomingFiles = new();
    private System.Windows.Threading.DispatcherTimer? _incomingTimer;

    private const int RecentlyIgnoredLimit = 5;
    private readonly List<string> _recentlyIgnored = new(RecentlyIgnoredLimit);
    private long _nextIgnoredAppLog;

    /// <summary>Another launch handed over files (open the wheel) or nothing (show Settings).</summary>
    private void OnLaunchedAgain(string[] lines)
    {
        if (lines.Contains(InstanceChannel.OpenSettingsMessage))
            OpenSettings();
        else
            ReceiveFiles(lines.Where(File.Exists).ToArray());
    }

    private void ReceiveFiles(string[] files)
    {
        if (files.Length == 0)
            return;
        _incomingFiles.AddRange(files.Except(_incomingFiles, StringComparer.OrdinalIgnoreCase));
        if (_incomingTimer == null)
        {
            _incomingTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _incomingTimer.Tick += (_, _) =>
            {
                _incomingTimer.Stop();
                var batch = _incomingFiles.ToArray();
                _incomingFiles.Clear();
                ShowWheelAtCursor(batch);
            };
        }
        _incomingTimer.Stop();
        _incomingTimer.Start();
    }

    /// <summary>Ctrl+Alt+C: the wheel for whatever is selected in the active Explorer window or the desktop.</summary>
    private void OnHotkey()
    {
        if (_paused)
            return;
        var files = ExplorerSelection.ForForegroundWindow();
        if (files.Length == 0)
        {
            Notify("Nothing selected", "Select one or more files in File Explorer or on the desktop, then press Ctrl+Alt+C.",
                Forms.ToolTipIcon.Info);
            return;
        }
        ShowWheelAtCursor(files);
    }

    private void ShowWheelAtCursor(string[] files)
    {
        if (files.Length == 0 || _wheel == null)
            return;
        Native.GetCursorPos(out var cursor);
        _wheel.ShowForFiles(files, cursor.X, cursor.Y);
    }

    private void UpdateHotkey()
    {
        if (_hotkey == null)
            return;
        if (!_settings.HotkeyEnabled)
        {
            _hotkey.Unregister();
            return;
        }
        if (!_hotkey.IsRegistered && !_hotkey.Register(Native.MOD_CONTROL | Native.MOD_ALT, 0x43 /* C */))
        {
            Log.Write("Ctrl+Alt+C is already used by another app; the shortcut is unavailable.");
            Notify("Ctrl+Alt+C is taken", "Another app already uses that shortcut, so Circularity can't.", Forms.ToolTipIcon.Warning);
        }
    }

    /// <summary>Runs on the hook thread, so it has to stay quick.</summary>
    private bool ShouldArm(GestureTrigger trigger)
    {
        if (_paused)
            return false;
        if (trigger == GestureTrigger.RightClick && !_rightClickEnabled)
            return false;
        if (trigger == GestureTrigger.Shift && !_shiftEnabled)
            return false;

        if (!IsFileDrag(out string holder))
        {
            Log.Write($"{trigger} ignored: the left button isn't dragging something ({holder} is following the mouse).");
            return false;
        }

        if (IsBlockedByFullScreen(out string fullScreenReason))
        {
            Log.Write($"{trigger} ignored: {fullScreenReason}.");
            return false;
        }

        string? process = ForegroundProcessName();
        if (!_gestureAppRules.Allows(process))
        {
            if (!string.IsNullOrWhiteSpace(process))
                RememberIgnoredApp(process);
            // Both hooks run on the same thread. A repeated press should not fill the log.
            long now = Environment.TickCount64;
            if (now >= _nextIgnoredAppLog)
            {
                _nextIgnoredAppLog = now + 30_000;
                Log.Write(process == null
                    ? $"{trigger} ignored: couldn't identify the foreground app."
                    : $"{trigger} ignored: the app rules exclude '{process}'.");
            }
            return false;
        }

        Log.Write($"{trigger} while dragging from '{process}'.");
        return true;
    }

    /// <summary>Keep a short list, newest first, so Settings can offer apps the gesture missed.</summary>
    private void RememberIgnoredApp(string processName)
    {
        lock (_recentlyIgnored)
        {
            int index = _recentlyIgnored.FindIndex(name => string.Equals(name, processName, StringComparison.OrdinalIgnoreCase));
            if (index == 0)
                return;
            if (index > 0)
                _recentlyIgnored.RemoveAt(index);
            else if (_recentlyIgnored.Count == RecentlyIgnoredLimit)
                _recentlyIgnored.RemoveAt(RecentlyIgnoredLimit - 1);
            _recentlyIgnored.Insert(0, processName);
        }
    }

    /// <summary>Give the UI a private copy so building controls never holds up the hook.</summary>
    private string[] RecentlyIgnoredApps()
    {
        lock (_recentlyIgnored)
            return _recentlyIgnored.ToArray();
    }

    /// <summary>
    /// Whether the left button is carrying something (files, a link, a picture), rather than the app
    /// following the mouse itself: selecting text, drawing a selection box, moving a window or a tab.
    /// While Windows carries a drag, its own drag window holds the mouse; otherwise the app's control
    /// does. When neither can be seen, it's taken to be a drag, as it always was.
    /// </summary>
    private static bool IsFileDrag(out string holder)
    {
        uint thread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
        var info = new Native.GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.GUITHREADINFO>() };
        if (!Native.GetGUIThreadInfo(thread, ref info))
        {
            holder = "nothing";
            return true;
        }
        holder = (info.flags & Native.GUI_INMOVESIZE) != 0 ? "moving a window"
            : (info.flags & Native.GUI_INMENUMODE) != 0 ? "a menu"
            : info.hwndCapture == IntPtr.Zero ? "nothing"
            : Native.ClassNameOf(info.hwndCapture);
        return ArmsFor(info.flags, info.hwndCapture == IntPtr.Zero ? null : holder);
    }

    /// <param name="captureClass">The window class of whatever holds the mouse, or null for nothing.</param>
    internal static bool ArmsFor(int guiFlags, string? captureClass) =>
        (guiFlags & (Native.GUI_INMOVESIZE | Native.GUI_INMENUMODE)) == 0 &&
        captureClass is null or OleDragWindowClass;

    /// <summary>The window Windows' drag and drop (OLE) holds the mouse with while it carries a drag.</summary>
    internal const string OleDragWindowClass = "CLIPBRDWNDCLASS";

    /// <summary>Windows smaller than this (or overlapping the cursor's monitor by less) are treated as tiny helpers/overlays.</summary>
    internal const int MinSignificantWindowSize = 100;

    /// <summary>Maximum visible top-level candidate windows inspected in Z order per gesture trigger.</summary>
    private const int MaxVisibleWindowsToScan = 50;

    /// <summary>Safety cap on raw GetWindow hops (Windows often has dozens of hidden windows above normal apps).</summary>
    private const int MaxRawWindowsToScan = 1000;

    /// <summary>A top-level window snapshot evaluated in Z order for per-monitor full-screen detection.</summary>
    internal readonly record struct WindowCandidate(
        Native.RECT Bounds,
        string? ClassName,
        int Style = 0,
        int ExStyle = 0,
        bool IsVisible = true,
        bool IsMinimized = false,
        bool IsCloaked = false);

    /// <summary>
    /// Whether the gesture should be blocked because presentation mode is active or a full-screen
    /// window is covering the monitor under the cursor. Runs on the hook thread only on right-click
    /// or Shift during a drag, walking top-level windows in Z order until the first significant
    /// window on the cursor's monitor is found.
    /// </summary>
    private static bool IsBlockedByFullScreen(out string reason)
    {
        // Presentation mode is an explicit system-wide "do not interrupt while presenting" state,
        // so keep it as a global block across all monitors. QUNS_BUSY and QUNS_RUNNING_D3D_FULL_SCREEN
        // are system-wide too and can fire for an app on another monitor, so those are checked per monitor below.
        if (Native.SHQueryUserNotificationState(out int state) == 0 && IsBlockedByNotificationState(state))
        {
            reason = "presentation mode is active";
            return true;
        }

        if (!Native.GetCursorPos(out var cursor))
        {
            reason = "";
            return false;
        }

        IntPtr cursorMonitor = Native.MonitorFromPoint(cursor, Native.MONITOR_DEFAULTTONEAREST);
        var monitorInfo = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (cursorMonitor == IntPtr.Zero || !Native.GetMonitorInfo(cursorMonitor, ref monitorInfo))
        {
            reason = "";
            return false;
        }

        if (IsMonitorCoveredByFullScreen(monitorInfo.rcMonitor, TopLevelWindowsInZOrder()))
        {
            reason = "a full-screen app is on this monitor";
            return true;
        }

        reason = "";
        return false;
    }

    private static IEnumerable<WindowCandidate> TopLevelWindowsInZOrder()
    {
        IntPtr desktop = Native.GetDesktopWindow();
        IntPtr shell = Native.GetShellWindow();
        int visibleSeen = 0;
        int rawSeen = 0;

        for (IntPtr hwnd = Native.GetTopWindow(IntPtr.Zero);
             hwnd != IntPtr.Zero && visibleSeen < MaxVisibleWindowsToScan && rawSeen < MaxRawWindowsToScan;
             hwnd = Native.GetWindow(hwnd, Native.GW_HWNDNEXT), rawSeen++)
        {
            if (hwnd == desktop || hwnd == shell)
                continue;
            if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd))
                continue;

            // Cheap ex-style filter skips overlays/tool windows before calling DWM or GetClassName.
            int exStyle = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            if ((exStyle & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT)) != 0)
                continue;

            if (Native.IsWindowCloaked(hwnd))
                continue;

            visibleSeen++;
            if (!Native.TryGetWindowBounds(hwnd, out var bounds))
                continue;

            int style = Native.GetWindowLong(hwnd, Native.GWL_STYLE);
            string className = Native.ClassNameOf(hwnd);
            yield return new WindowCandidate(bounds, className, style, exStyle);
        }
    }

    /// <summary>Only Windows presentation mode blocks the gesture on every monitor.</summary>
    internal static bool IsBlockedByNotificationState(int notificationState) =>
        notificationState == Native.QUNS_PRESENTATION_MODE;

    /// <summary>
    /// Walks top-level windows from front to back and decides whether the monitor under the cursor
    /// is covered by a full-screen window. Stops at the first significant window intersecting
    /// <paramref name="monitorRect"/>: if its visible bounds contain <paramref name="monitorRect"/>
    /// (including windows spanning multiple monitors) and it isn't a normal maximized framed window,
    /// the gesture is blocked; otherwise a normal window is in front on this monitor.
    /// </summary>
    internal static bool IsMonitorCoveredByFullScreen(
        Native.RECT monitorRect,
        IEnumerable<WindowCandidate> topToBottomWindows)
    {
        if (monitorRect.Right <= monitorRect.Left || monitorRect.Bottom <= monitorRect.Top)
            return false;

        foreach (var window in topToBottomWindows)
        {
            if (ShouldSkipWindow(window))
                continue;

            if (!SignificantlyIntersects(window.Bounds, monitorRect))
                continue;

            return CoversMonitor(window.Bounds, monitorRect) && !IsMaximizedWithCaption(window.Style);
        }

        return false;
    }

    internal static bool ShouldSkipWindow(WindowCandidate window)
    {
        if (!window.IsVisible || window.IsMinimized || window.IsCloaked)
            return true;

        if ((window.ExStyle & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT)) != 0)
            return true;

        if (IsIgnoredWindowClass(window.ClassName))
            return true;

        int width = window.Bounds.Right - window.Bounds.Left;
        int height = window.Bounds.Bottom - window.Bounds.Top;
        return width < MinSignificantWindowSize || height < MinSignificantWindowSize;
    }

    private static bool SignificantlyIntersects(Native.RECT windowRect, Native.RECT monitorRect)
    {
        int overlapW = Math.Min(windowRect.Right, monitorRect.Right) - Math.Max(windowRect.Left, monitorRect.Left);
        int overlapH = Math.Min(windowRect.Bottom, monitorRect.Bottom) - Math.Max(windowRect.Top, monitorRect.Top);
        return overlapW >= MinSignificantWindowSize && overlapH >= MinSignificantWindowSize;
    }

    private static bool CoversMonitor(Native.RECT windowRect, Native.RECT monitorRect) =>
        windowRect.Left <= monitorRect.Left &&
        windowRect.Top <= monitorRect.Top &&
        windowRect.Right >= monitorRect.Right &&
        windowRect.Bottom >= monitorRect.Bottom;

    private static bool IsMaximizedWithCaption(int style) =>
        (style & Native.WS_MAXIMIZE) != 0 && (style & Native.WS_CAPTION) == Native.WS_CAPTION;

    private static bool IsIgnoredWindowClass(string? windowClass) =>
        string.Equals(windowClass, "Progman", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(windowClass, "WorkerW", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(windowClass, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(windowClass, "Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(windowClass, "SysDragImage", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(windowClass, OleDragWindowClass, StringComparison.OrdinalIgnoreCase);

    /// <summary>The foreground process can exit or be inaccessible at any point during the lookup.</summary>
    private static string? ForegroundProcessName()
    {
        try
        {
            if (Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint pid) == 0 || pid == 0)
                return null;
            using var process = Process.GetProcessById((int)pid);
            string name = process.ProcessName;
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (Exception)
        {
            // Even a failed Windows process query must let the input through to the foreground app.
            return null;
        }
    }
}
