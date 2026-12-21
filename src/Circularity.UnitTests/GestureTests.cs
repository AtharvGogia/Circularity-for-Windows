using Circularity;
using Xunit;

namespace Circularity.UnitTests;

/// <summary>The gesture only opens the wheel while Windows is carrying a drag, not while an app follows the mouse.</summary>
public class GestureTests
{
    private static readonly Native.RECT Screen1 = new() { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
    private static readonly Native.RECT Screen2 = new() { Left = 1920, Top = 0, Right = 3840, Bottom = 1080 };
    private static readonly Native.RECT LeftScreen = new() { Left = -1920, Top = 0, Right = 0, Bottom = 1080 };

    [Theory]
    [InlineData(0, App.OleDragWindowClass, true)]        // A file, link or picture being dragged.
    [InlineData(0, null, true)]                          // Nothing to go by: as before.
    [InlineData(0, "DirectUIHWND", false)]               // Explorer drawing a selection box.
    [InlineData(0, "Chrome_RenderWidgetHostHWND", false)] // Selecting text in a browser.
    [InlineData(Native.GUI_INMOVESIZE, null, false)]     // Moving a window by its title bar.
    [InlineData(Native.GUI_INMENUMODE, null, false)]     // A menu is open.
    [InlineData(1, App.OleDragWindowClass, true)]        // Other flags (the caret blinking) don't matter.
    public void ArmsOnlyForADrag(int flags, string? capture, bool arms) =>
        Assert.Equal(arms, App.ArmsFor(flags, capture));

    [Theory]
    [InlineData(Native.QUNS_PRESENTATION_MODE, true)]
    [InlineData(Native.QUNS_BUSY, false)]
    [InlineData(Native.QUNS_RUNNING_D3D_FULL_SCREEN, false)]
    [InlineData(Native.QUNS_ACCEPTS_NOTIFICATIONS, false)]
    public void OnlyPresentationModeBlocksGlobally(int state, bool blocked) =>
        Assert.Equal(blocked, App.IsBlockedByNotificationState(state));

    [Fact]
    public void FullScreenWindow_OnCursorMonitor_Blocks()
    {
        Assert.True(App.IsMonitorCoveredByFullScreen(Screen1, new[]
        {
            new App.WindowCandidate(Screen1, "UnityWndClass"),
        }));

        // Secondary monitor with negative coordinates.
        Assert.True(App.IsMonitorCoveredByFullScreen(LeftScreen, new[]
        {
            new App.WindowCandidate(LeftScreen, "SDL_app"),
        }));
    }

    [Fact]
    public void BorderlessWindow_SpanningTwoMonitors_BlocksBothMonitors()
    {
        var spanning = new Native.RECT { Left = 0, Top = 0, Right = 3840, Bottom = 1080 };
        var windows = new[] { new App.WindowCandidate(spanning, "SpanningApp") };

        Assert.True(App.IsMonitorCoveredByFullScreen(Screen1, windows));
        Assert.True(App.IsMonitorCoveredByFullScreen(Screen2, windows));
        Assert.False(App.IsMonitorCoveredByFullScreen(LeftScreen, windows));
    }

    [Fact]
    public void FullScreenWindow_OnAnotherMonitor_DoesNotBlock()
    {
        // Full-screen game on Screen2, desktop on Screen1.
        var windows = new[]
        {
            new App.WindowCandidate(Screen2, "UnityWndClass"),
            new App.WindowCandidate(new Native.RECT { Left = 0, Top = 0, Right = 3840, Bottom = 1080 }, "Progman"),
        };

        Assert.False(App.IsMonitorCoveredByFullScreen(Screen1, windows));
        Assert.True(App.IsMonitorCoveredByFullScreen(Screen2, windows));
    }

    [Fact]
    public void TopmostOverlayAndDragHelpers_AboveFullScreenWindow_AreSkipped()
    {
        var overlayRect = new Native.RECT { Left = 0, Top = 0, Right = 400, Bottom = 200 };
        var dragRect = new Native.RECT { Left = 500, Top = 400, Right = 800, Bottom = 600 };
        var tinyRect = new Native.RECT { Left = 100, Top = 100, Right = 150, Bottom = 150 };

        var windows = new[]
        {
            new App.WindowCandidate(overlayRect, "CEF-OSC-WIDGET", ExStyle: Native.WS_EX_LAYERED),
            new App.WindowCandidate(overlayRect, "TooltipOrHud", ExStyle: Native.WS_EX_TOOLWINDOW),
            new App.WindowCandidate(overlayRect, "ClickThroughOverlay", ExStyle: Native.WS_EX_TRANSPARENT),
            new App.WindowCandidate(dragRect, "SysDragImage"),
            new App.WindowCandidate(dragRect, App.OleDragWindowClass),
            new App.WindowCandidate(tinyRect, "TinyWidget"),
            new App.WindowCandidate(Screen1, "HiddenWindow", IsVisible: false),
            new App.WindowCandidate(Screen1, "MinimizedWindow", IsMinimized: true),
            new App.WindowCandidate(Screen1, "CloakedUwp", IsCloaked: true),
            new App.WindowCandidate(Screen1, "UnityWndClass"),
        };

        Assert.True(App.IsMonitorCoveredByFullScreen(Screen1, windows));
    }

    [Fact]
    public void NormalWindow_InFrontOfFullScreenWindow_StopsScanAndDoesNotBlock()
    {
        var explorerRect = new Native.RECT { Left = 200, Top = 150, Right = 1200, Bottom = 850 };
        var windows = new[]
        {
            new App.WindowCandidate(new Native.RECT { Left = 500, Top = 400, Right = 750, Bottom = 550 }, "SysDragImage"),
            new App.WindowCandidate(explorerRect, "CabinetWClass"),
            new App.WindowCandidate(Screen1, "UnityWndClass"),
        };

        Assert.False(App.IsMonitorCoveredByFullScreen(Screen1, windows));
    }

    [Fact]
    public void SlightEdgeOverlapFromAnotherMonitor_DoesNotHideFullScreenWindow()
    {
        // A window on Screen2 overlapping Screen1 by only 8 pixels shouldn't count as a significant window on Screen1.
        var screen2Bleed = new Native.RECT { Left = 1912, Top = 0, Right = 3840, Bottom = 1032 };
        var windows = new[]
        {
            new App.WindowCandidate(screen2Bleed, "CabinetWClass"),
            new App.WindowCandidate(Screen1, "UnityWndClass"),
        };

        Assert.True(App.IsMonitorCoveredByFullScreen(Screen1, windows));
    }

    [Fact]
    public void NonFullScreenAndEmptyMonitor_DoNotBlock()
    {
        var maximizedWithTaskbar = new Native.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1032 };
        Assert.False(App.IsMonitorCoveredByFullScreen(Screen1, new[]
        {
            new App.WindowCandidate(maximizedWithTaskbar, "CabinetWClass"),
        }));

        var empty = new Native.RECT { Left = 0, Top = 0, Right = 0, Bottom = 0 };
        Assert.False(App.IsMonitorCoveredByFullScreen(empty, new[]
        {
            new App.WindowCandidate(Screen1, "UnityWndClass"),
        }));
    }

    [Fact]
    public void MaximizedFramedWindow_CoveringMonitorWithoutTaskbar_DoesNotBlock()
    {
        // On a secondary monitor with no taskbar (or auto-hide taskbar), a maximized Explorer/browser
        // window covers rcMonitor, but keeps WS_MAXIMIZE | WS_CAPTION.
        int maximizedFramed = Native.WS_MAXIMIZE | Native.WS_CAPTION;
        Assert.False(App.IsMonitorCoveredByFullScreen(Screen1, new[]
        {
            new App.WindowCandidate(Screen1, "CabinetWClass", Style: maximizedFramed),
        }));

        // Removing WS_CAPTION (e.g. browser F11 / borderless fullscreen) still blocks even if WS_MAXIMIZE is set.
        Assert.True(App.IsMonitorCoveredByFullScreen(Screen1, new[]
        {
            new App.WindowCandidate(Screen1, "Chrome_WidgetWin_1", Style: Native.WS_MAXIMIZE),
        }));

        // Keeping WS_CAPTION without WS_MAXIMIZE (e.g. UWP / D3D fullscreen) still blocks.
        Assert.True(App.IsMonitorCoveredByFullScreen(Screen1, new[]
        {
            new App.WindowCandidate(Screen1, "ApplicationFrameWindow", Style: Native.WS_CAPTION),
        }));
    }

    [Theory]
    [InlineData("Progman")]
    [InlineData("progman")]
    [InlineData("WorkerW")]
    [InlineData("Shell_TrayWnd")]
    [InlineData("Shell_SecondaryTrayWnd")]
    [InlineData("SysDragImage")]
    [InlineData(App.OleDragWindowClass)]
    public void IgnoredShellAndDragClasses_NeverBlock(string ignoredClass) =>
        Assert.False(App.IsMonitorCoveredByFullScreen(Screen1, new[]
        {
            new App.WindowCandidate(Screen1, ignoredClass),
        }));

    [Fact]
    public void WindowBounds_PrefersExtendedFrameBounds_AndFallsBackToGetWindowRect()
    {
        // Manually sized Explorer: GetWindowRect includes 7px invisible resize borders and appears to cover Screen1,
        // while DWM extended frame bounds report the actual visible rect inside Screen1.
        var windowRectWithInvisibleBorders = new Native.RECT { Left = -7, Top = 0, Right = 1927, Bottom = 1087 };
        var visibleExtendedBounds = new Native.RECT { Left = 0, Top = 0, Right = 1919, Bottom = 1079 };

        Assert.True(Native.TryResolveWindowBounds(
            () => (true, visibleExtendedBounds),
            () => (true, windowRectWithInvisibleBorders),
            out var resolved));
        Assert.Equal(visibleExtendedBounds, resolved);
        Assert.False(App.IsMonitorCoveredByFullScreen(Screen1, new[]
        {
            new App.WindowCandidate(resolved, "CabinetWClass"),
        }));

        // When DWM fails, fall back to GetWindowRect.
        Assert.True(Native.TryResolveWindowBounds(
            () => (false, default),
            () => (true, Screen1),
            out var fallback));
        Assert.Equal(Screen1, fallback);
    }
}
