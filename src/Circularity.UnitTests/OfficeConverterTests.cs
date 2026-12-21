using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Circularity.Engine;
using Xunit;

namespace Circularity.UnitTests;

public class OfficeConverterTests
{
    private static readonly IProgress<double> NoProgress = new Progress<double>();

    [Theory]
    [InlineData("docx", "Word")]
    [InlineData("doc", "Word")]
    [InlineData("rtf", "Word")]
    [InlineData("odt", "Word")]
    [InlineData("xlsx", "Excel")]
    [InlineData("xls", "Excel")]
    [InlineData("ods", "Excel")]
    [InlineData("csv", "Excel")]
    [InlineData("pptx", "PowerPoint")]
    [InlineData("ppt", "PowerPoint")]
    [InlineData("odp", "PowerPoint")]
    public void AppForExtension_MapsToExpectedOfficeApp(string ext, string expected) =>
        Assert.Equal(expected, OfficeConverter.AppForExtension(ext).ToString());

    [Fact]
    public void GateFor_IsSharedPerAppAndDistinctAcrossApps()
    {
        var word = OfficeConverter.GateFor(OfficeConverter.OfficeApp.Word);
        var excel = OfficeConverter.GateFor(OfficeConverter.OfficeApp.Excel);
        var powerPoint = OfficeConverter.GateFor(OfficeConverter.OfficeApp.PowerPoint);

        Assert.Same(word, OfficeConverter.GateFor(OfficeConverter.OfficeApp.Word));
        Assert.Same(excel, OfficeConverter.GateFor(OfficeConverter.OfficeApp.Excel));
        Assert.Same(powerPoint, OfficeConverter.GateFor(OfficeConverter.OfficeApp.PowerPoint));
        Assert.NotSame(word, excel);
        Assert.NotSame(word, powerPoint);
        Assert.NotSame(excel, powerPoint);
    }

    private static Dictionary<OfficeConverter.OfficeApp, OfficeConverter.AppGate> FreshGates() => new()
    {
        [OfficeConverter.OfficeApp.Word] = new OfficeConverter.AppGate(),
        [OfficeConverter.OfficeApp.Excel] = new OfficeConverter.AppGate(),
        [OfficeConverter.OfficeApp.PowerPoint] = new OfficeConverter.AppGate(),
    };

    [Fact]
    public async Task SameApp_RunsOneAtATime()
    {
        var gates = FreshGates();
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int active = 0;
        int maxActive = 0;

        var converter = new OfficeConverter(
            startOnApp: (_, input, _, _) => new OfficeConverter.RunningWork(Task.Run(async () =>
            {
                int now = Interlocked.Increment(ref active);
                maxActive = Math.Max(maxActive, now);
                try
                {
                    if (input == "first.docx")
                    {
                        firstEntered.TrySetResult();
                        await releaseFirst.Task;
                    }
                    else
                    {
                        secondEntered.TrySetResult();
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            })),
            gateFor: app => gates[app]);

        var first = converter.RunAsync("first.docx", new ConvertTo("pdf"), "first.pdf", NoProgress, CancellationToken.None);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Different Word extension (.rtf) shares the Word gate and must wait for first.docx.
        var second = converter.RunAsync("second.rtf", new ConvertTo("pdf"), "second.pdf", NoProgress, CancellationToken.None);
        await Task.Delay(50);
        Assert.False(secondEntered.Task.IsCompleted);

        releaseFirst.TrySetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(secondEntered.Task.IsCompleted);
        Assert.Equal(1, maxActive);
    }

    [Fact]
    public async Task DifferentApps_RunInParallel()
    {
        var gates = FreshGates();
        int entered = 0;
        var allEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var converter = new OfficeConverter(
            startOnApp: (_, _, _, _) => new OfficeConverter.RunningWork(Task.Run(async () =>
            {
                if (Interlocked.Increment(ref entered) == 3)
                    allEntered.TrySetResult();
                await allEntered.Task;
            })),
            gateFor: app => gates[app]);

        var word = converter.RunAsync("doc.docx", new ConvertTo("pdf"), "doc.pdf", NoProgress, CancellationToken.None);
        var excel = converter.RunAsync("sheet.xlsx", new ConvertTo("pdf"), "sheet.pdf", NoProgress, CancellationToken.None);
        var ppt = converter.RunAsync("deck.pptx", new ConvertTo("pdf"), "deck.pdf", NoProgress, CancellationToken.None);

        // If any two shared a gate, allEntered could never be reached and WaitAsync would time out.
        await Task.WhenAll(word, excel, ppt).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, entered);
    }

    [Fact]
    public async Task WaitingJob_RespectsCancellation_AndDoesNotBreakGate()
    {
        var gates = FreshGates();
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int runs = 0;

        var converter = new OfficeConverter(
            startOnApp: (_, input, _, _) => new OfficeConverter.RunningWork(Task.Run(async () =>
            {
                Interlocked.Increment(ref runs);
                if (input == "first.xlsx")
                {
                    firstEntered.TrySetResult();
                    await releaseFirst.Task;
                }
            })),
            gateFor: app => gates[app]);

        var first = converter.RunAsync("first.xlsx", new ConvertTo("pdf"), "first.pdf", NoProgress, CancellationToken.None);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var cts = new CancellationTokenSource();
        var waiting = converter.RunAsync("waiting.csv", new ConvertTo("pdf"), "waiting.pdf", NoProgress, cts.Token);
        await Task.Delay(30);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)));

        releaseFirst.TrySetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(5));

        // The gate wasn't over-released or left stuck: count is back to 1 and another Excel job runs cleanly.
        Assert.Equal(1, gates[OfficeConverter.OfficeApp.Excel].CurrentCount);
        await converter.RunAsync("third.xls", new ConvertTo("pdf"), "third.pdf", NoProgress, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task FailureInsideGate_ReleasesGateForNextJob()
    {
        var gates = FreshGates();
        int attempt = 0;

        var converter = new OfficeConverter(
            startOnApp: (_, _, _, _) => new OfficeConverter.RunningWork(Task.Run(() =>
            {
                if (Interlocked.Increment(ref attempt) == 1)
                    throw new InvalidOperationException("Simulated COM failure");
            })),
            gateFor: app => gates[app]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            converter.RunAsync("bad.pptx", new ConvertTo("pdf"), "bad.pdf", NoProgress, CancellationToken.None));

        Assert.Equal(1, gates[OfficeConverter.OfficeApp.PowerPoint].CurrentCount);
        string output = await converter.RunAsync("good.pptx", new ConvertTo("pdf"), "good.pdf", NoProgress, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("good.pdf", output);
    }

    [Fact]
    public async Task CancelledWorkerStillAlive_KeepsGateHeld_FailsSameAppFast_AndLeavesOtherAppsFree()
    {
        var gates = FreshGates();
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishFirstWorker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int wordRuns = 0;
        int excelRuns = 0;

        var converter = new OfficeConverter(
            startOnApp: (app, input, _, _) => new OfficeConverter.RunningWork(
                Task.Run(async () =>
                {
                    if (app == OfficeConverter.OfficeApp.Excel)
                    {
                        Interlocked.Increment(ref excelRuns);
                        return;
                    }

                    Interlocked.Increment(ref wordRuns);
                    if (input == "stuck.docx")
                    {
                        firstEntered.TrySetResult();
                        await finishFirstWorker.Task;
                    }
                }),
                // Simulate attached user Office instance where KillIfOurs() cannot terminate it.
                KillIfOurs: () => false),
            gateFor: app => gates[app],
            abandonedWait: TimeSpan.FromMilliseconds(60));

        using var cts = new CancellationTokenSource();
        var first = converter.RunAsync("stuck.docx", new ConvertTo("pdf"), "stuck.pdf", NoProgress, cts.Token);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Queue another Word job while the first is still running, then cancel only the first.
        var queued = converter.RunAsync("queued.docx", new ConvertTo("pdf"), "queued.pdf", NoProgress, CancellationToken.None);
        await Task.Delay(30);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(5)));

        // The first worker is still alive, so the gate stays held: both the already-queued Word job
        // and a newly submitted Word job fail fast instead of entering Word concurrently.
        var queuedEx = await Assert.ThrowsAsync<InvalidOperationException>(() => queued.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("Word is still busy", queuedEx.Message);

        var secondEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            converter.RunAsync("second.rtf", new ConvertTo("pdf"), "second.pdf", NoProgress, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("Word is still busy", secondEx.Message);

        Assert.Equal(1, wordRuns);
        Assert.Equal(0, gates[OfficeConverter.OfficeApp.Word].CurrentCount);

        // Other Office apps stay completely unaffected.
        string excelOut = await converter.RunAsync("sheet.xlsx", new ConvertTo("pdf"), "sheet.pdf", NoProgress, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("sheet.pdf", excelOut);
        Assert.Equal(1, excelRuns);

        // Once the stuck worker finally finishes, its continuation releases the gate and Word works again.
        finishFirstWorker.TrySetResult();
        await Task.Delay(30);
        Assert.Equal(1, gates[OfficeConverter.OfficeApp.Word].CurrentCount);

        string recovered = await converter.RunAsync("after.docx", new ConvertTo("pdf"), "after.pdf", NoProgress, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("after.pdf", recovered);
        Assert.Equal(2, wordRuns);
    }

    [Fact]
    public async Task TimedOutWorkerStillAlive_KeepsGateHeldUntilWorkerExits()
    {
        var gates = FreshGates();
        var finishWorker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int runs = 0;

        var converter = new OfficeConverter(
            startOnApp: (_, input, _, _) => new OfficeConverter.RunningWork(
                Task.Run(async () =>
                {
                    Interlocked.Increment(ref runs);
                    if (input == "slow.pptx")
                        await finishWorker.Task;
                }),
                // Simulate KillIfOurs succeeding, yet the COM worker still doesn't exit within killWait.
                KillIfOurs: () => true),
            gateFor: app => gates[app],
            timeout: TimeSpan.FromMilliseconds(40),
            killWait: TimeSpan.FromMilliseconds(30),
            abandonedWait: TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAsync<TimeoutException>(() =>
            converter.RunAsync("slow.pptx", new ConvertTo("pdf"), "slow.pdf", NoProgress, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5)));

        // Gate is still held because the worker has not exited yet.
        Assert.Equal(0, gates[OfficeConverter.OfficeApp.PowerPoint].CurrentCount);
        var busyEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            converter.RunAsync("next.pptx", new ConvertTo("pdf"), "next.pdf", NoProgress, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("PowerPoint is still busy", busyEx.Message);
        Assert.Equal(1, runs);

        // Even if the detached worker finishes with a fault, the gate is released cleanly.
        finishWorker.TrySetException(new COMExceptionLike("disconnected"));
        await Task.Delay(30);
        Assert.Equal(1, gates[OfficeConverter.OfficeApp.PowerPoint].CurrentCount);

        string nextOut = await converter.RunAsync("recovered.pptx", new ConvertTo("pdf"), "recovered.pdf", NoProgress, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("recovered.pdf", nextOut);
        Assert.Equal(2, runs);
    }

    private sealed class COMExceptionLike(string message) : Exception(message);
}
