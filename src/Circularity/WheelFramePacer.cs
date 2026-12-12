using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Circularity;

/// <summary>
/// Requests a WPF frame at each compositor refresh during a wheel transition. The compositor wait
/// runs off the dispatcher so dragging and keyboard input can keep moving between frames.
/// </summary>
internal sealed class WheelFramePacer(Dispatcher dispatcher)
{
    private static readonly EventHandler RenderRequest = (_, _) => { };
    private long _animateUntil;
    private int _workerRunning;

    /// <summary>Extends pacing when another transition starts before the current one has finished.</summary>
    public void Start(TimeSpan duration)
    {
        if (RenderCapability.Tier == 0 || RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly)
            return;

        long end = Stopwatch.GetTimestamp() + (long)(duration.TotalSeconds * Stopwatch.Frequency);
        Volatile.Write(ref _animateUntil, Math.Max(end, Volatile.Read(ref _animateUntil)));
        StartWorker();
    }

    /// <summary>Stops requesting frames when the window is hidden, even if a transition was running.</summary>
    public void Stop() => Volatile.Write(ref _animateUntil, 0);

    private bool IsAnimating => !dispatcher.HasShutdownStarted && Stopwatch.GetTimestamp() < Volatile.Read(ref _animateUntil);

    private void StartWorker()
    {
        if (Interlocked.CompareExchange(ref _workerRunning, 1, 0) == 0)
            _ = Task.Run(Pace);
    }

    private void Pace()
    {
        DispatcherOperation? pending = null;
        bool compositorAvailable = true;
        try
        {
            while (IsAnimating)
            {
                long beforeWait = Stopwatch.GetTimestamp();
                compositorAvailable = DwmFlush() == 0;
                if (!compositorAvailable)
                    return;

                // A wait can finish immediately when the compositor has no work. Keep that case
                // from spinning while the dispatcher is busy or the window is being hidden.
                if (Stopwatch.GetElapsedTime(beforeWait).TotalMilliseconds < 1)
                    Thread.Sleep(1);

                if (IsAnimating && pending?.Status != DispatcherOperationStatus.Pending)
                    pending = dispatcher.InvokeAsync(RequestFrame, DispatcherPriority.Input);
            }
        }
        finally
        {
            // Full memory barrier so clearing _workerRunning cannot be reordered after re-reading _animateUntil.
            Interlocked.Exchange(ref _workerRunning, 0);
            // The dispatcher can start a new animation just as the previous deadline passes.
            if (compositorAvailable && IsAnimating)
                StartWorker();
        }
    }

    /// <summary>Subscribing queues a WPF render pass. The animation clocks advance without invalidating layout.</summary>
    private void RequestFrame()
    {
        if (!IsAnimating)
            return;

        CompositionTarget.Rendering += RenderRequest;
        CompositionTarget.Rendering -= RenderRequest;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
}
