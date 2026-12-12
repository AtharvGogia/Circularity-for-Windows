using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Circularity;
using Forms = System.Windows.Forms;

namespace EngineSmokeTest;

/// <summary>
/// Measures WPF render callbacks on a real wheel window without moving the mouse, claiming the app's
/// mutex or requiring a person to interact with it. A desktop without a usable render loop reports
/// unavailable rather than waiting for a frame indefinitely.
/// </summary>
internal static class WheelFpsTest
{
    private const int Runs = 5;
    private static readonly string[] Phases = { "intro", "hover", "More", "outro" };

    private readonly record struct Frame(TimeSpan RenderingTime, long Timestamp, int Phase, int Motion);
    private readonly record struct Interval(double Elapsed, int Phase, bool InMotion);

    public static int Run(string[] args)
    {
        var options = args.Where(arg => arg != "--software").ToArray();
        WheelStyle[] styles;
        if (options.Length == 0)
        {
            styles = Enum.GetValues<WheelStyle>();
        }
        else if (options is ["--style", var name] &&
            Enum.GetNames<WheelStyle>().Contains(name, StringComparer.OrdinalIgnoreCase) &&
            Enum.TryParse<WheelStyle>(name, ignoreCase: true, out var parsed))
        {
            styles = new[] { parsed };
        }
        else
        {
            string names = string.Join("|", Enum.GetNames<WheelStyle>().Select(s => s.ToLowerInvariant()));
            Console.WriteLine($"Use --fps-test [--software] [--style {names}].");
            return 1;
        }
        bool software = args.Contains("--software");
        if (!Environment.UserInteractive)
        {
            Console.WriteLine("FPS measurement unavailable: no interactive Windows session.");
            return 2;
        }

        int exitCode = 2;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    exitCode = 0;
                    foreach (var style in styles)
                    {
                        int result = await Measure(software, style);
                        if (result != 0)
                        {
                            exitCode = result;
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"FPS measurement unavailable: {ex.Message}");
                }
                finally
                {
                    dispatcher.InvokeShutdown();
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static async Task<int> Measure(bool software, WheelStyle style)
    {
        if (software)
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        var screen = Forms.Screen.PrimaryScreen ?? throw new InvalidOperationException("No primary monitor.");
        var area = screen.WorkingArea;
        int x = area.Left + area.Width / 2, y = area.Top + area.Height / 2;
        int refresh = PrimaryRefreshRate();
        Console.WriteLine($"Wheel {style}, process render mode {RenderOptions.ProcessRenderMode}, WPF tier {RenderCapability.Tier >> 16}, " +
            (refresh > 1 ? $"primary display {refresh} Hz." : "primary display refresh unavailable."));
        Console.WriteLine("Intervals between distinct WPF render callbacks. Missed refresh slots are estimates.");
        Console.WriteLine("Motion uses consecutive callbacks within an active transition. All includes pauses between transitions.");

        var watch = Stopwatch.StartNew();
        var settings = new Settings { WheelStyle = style };
        var wheel = new WheelWindow();
        wheel.ApplySettings(settings);
        var view = (WheelView)wheel.Content;
        var sampleThumb = style == WheelStyle.Halo ? DesignPreviews.CreateSampleThumbnail() : null;
        var frames = new List<Frame>(512);
        var warm = new List<Interval>();
        int phase = 0;
        int motion = 0;
        long animateUntil = 0;
        void TrackMotion(TimeSpan duration)
        {
            // Same deadline as the window's frame pacer. Overlapping transitions share a span.
            long now = Stopwatch.GetTimestamp();
            if (now >= animateUntil)
                motion++;
            animateUntil = Math.Max(animateUntil, now + (long)(duration.TotalSeconds * Stopwatch.Frequency));
        }

        void OnRendering(object? sender, EventArgs args)
        {
            // Show can pump a render while the HWND is still transparent and being positioned.
            if (wheel.IsVisible && wheel.Opacity > 0 && view.Opacity > 0 && args is RenderingEventArgs frame &&
                (frames.Count == 0 || frames[^1].RenderingTime != frame.RenderingTime))
            {
                long now = Stopwatch.GetTimestamp();
                frames.Add(new Frame(frame.RenderingTime, now, phase, now < animateUntil ? motion : 0));
            }
        }

        view.AnimationStarted += TrackMotion;
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            double setup = watch.Elapsed.TotalMilliseconds;
            string[] files = { "IMG_20250908_105605_Pro.jpg" };
            for (int run = 0; run < Runs; run++)
            {
                phase = 0;
                animateUntil = 0;
                frames.Clear();
                CompositionTarget.Rendering += OnRendering;
                long start = Stopwatch.GetTimestamp();
                wheel.ShowAt(x, y);
                var show = Stopwatch.GetElapsedTime(start);
                // Supply the same data as a drag-enter without controlling the desktop's mouse.
                var (label, actions) = Formats.ActionsFor(files, wheel.CanHandle, settings);
                var (title, detail) = Formats.CenterText(files, label, actions.Length);
                view.SetActions(actions, title, detail, files[0], files.Length);
                if (sampleThumb != null)
                    view.SetThumbnail(sampleThumb, animate: false);
                view.SetHot(WheelView.CenterIndex);
                var enter = Stopwatch.GetElapsedTime(start) - show;
                await Task.Delay(255);

                if (frames.Count < 2)
                    throw new InvalidOperationException("The wheel received fewer than two render callbacks during its intro.");
                if (run == 0)
                {
                    var hwnd = new WindowInteropHelper(wheel).Handle;
                    Native.GetWindowRect(hwnd, out var rect);
                    Console.WriteLine($"Window {rect.Right - rect.Left} × {rect.Bottom - rect.Top} px, " +
                        $"disc {settings.WheelSize} DIPs, setup {setup:F2} ms.");
                }

                phase = 1;
                foreach (int target in view.RingOrder.Where(t => t >= 0).Take(4))
                {
                    view.SetHot(view.HitTest(view.PointFor(target)!.Value));
                    await Task.Delay(100);
                }

                phase = 2;
                long moreStart = Stopwatch.GetTimestamp();
                view.SetHot(WheelView.MoreIndex);
                var more = Stopwatch.GetElapsedTime(moreStart);
                if (!view.IsExpanded)
                    throw new InvalidOperationException("The test actions did not open the More arc.");
                await Task.Delay(235);

                phase = 3;
                view.PlayOutro(wheel.Hide);
                for (int i = 0; wheel.IsVisible && i < 20; i++)
                    await Task.Delay(25);
                CompositionTarget.Rendering -= OnRendering;
                if (wheel.IsVisible)
                    throw new InvalidOperationException("The wheel did not finish its outro.");

                var intervals = frames.Zip(frames.Skip(1), (a, b) => new Interval(
                    Stopwatch.GetElapsedTime(a.Timestamp, b.Timestamp).TotalMilliseconds,
                    b.Phase, a.Motion != 0 && a.Motion == b.Motion)).ToArray();
                Console.WriteLine($"Run {run + 1} ({(run == 0 ? "cold" : "warm")}): first frame {Stopwatch.GetElapsedTime(start, frames[0].Timestamp).TotalMilliseconds:F2} ms, " +
                    $"synchronous show {show.TotalMilliseconds:F2} ms, drag-enter layout {enter.TotalMilliseconds:F2} ms, synchronous More {more.TotalMilliseconds:F2} ms.");
                Report("all", intervals.Select(f => f.Elapsed), refresh);
                if (run == 0)
                    ReportPhases(intervals, refresh);
                else
                    warm.AddRange(intervals);
                await Task.Delay(250);
            }

            Console.WriteLine("Warm runs combined:");
            Report("all", warm.Select(f => f.Elapsed), refresh);
            ReportPhases(warm, refresh);
            Console.WriteLine("Warm runs during motion:");
            var moving = warm.Where(f => f.InMotion).ToArray();
            Report("motion", moving.Select(f => f.Elapsed), refresh);
            ReportPhases(moving, refresh);
            return 0;
        }
        finally
        {
            CompositionTarget.Rendering -= OnRendering;
            view.AnimationStarted -= TrackMotion;
            wheel.Close();
        }
    }

    private static void ReportPhases(IEnumerable<Interval> intervals, int refresh)
    {
        for (int i = 0; i < Phases.Length; i++)
            Report(Phases[i], intervals.Where(f => f.Phase == i).Select(f => f.Elapsed), refresh);
    }

    private static void Report(string phase, IEnumerable<double> source, int refresh)
    {
        var sorted = source.Order().ToArray();
        if (sorted.Length == 0)
        {
            Console.WriteLine($"  {phase,-6} no frame intervals");
            return;
        }

        double median = (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
        double p95 = sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1];
        string missed = refresh > 1
            ? sorted.Sum(ms => Math.Max(0, (int)Math.Round(ms * refresh / 1000) - 1)).ToString()
            : "n/a";
        Console.WriteLine($"  {phase,-6} {sorted.Length,3} intervals, median {median:F2} ms ({1000 / median:F1} fps), " +
            $"p95 {p95:F2} ms, max {sorted[^1]:F2} ms, missed {missed}");
    }

    private static int PrimaryRefreshRate()
    {
        const int VRefresh = 116;
        IntPtr dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero)
            return 0;
        try { return GetDeviceCaps(dc, VRefresh); }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr dc, int index);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
}
