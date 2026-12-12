using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using Circularity.Engine;
using Forms = System.Windows.Forms;

namespace Circularity;

// After a batch: the notification, clipboard, undo and freeing memory.
public partial class App
{
    private void ReportBatch(ConversionBatch batch)
    {
        UpdateTrayStatus();
        ScheduleMemoryRelease();

        var jobs = batch.Jobs;
        var succeeded = jobs.Where(j => j.State == JobState.Succeeded).ToList();
        var failed = jobs.Where(j => j.State == JobState.Failed).ToList();
        int cancelled = jobs.Count(j => j.State == JobState.Cancelled);

        foreach (var job in jobs)
        {
            string what = job.Operation.Describe();
            Log.Write(job.State switch
            {
                JobState.Succeeded => $"{what}: {job.InputPath} -> {job.OutputPath}",
                JobState.Failed => $"{what} failed for {job.InputPath}: {job.Error}",
                _ => $"{what} cancelled for {job.InputPath}",
            });
        }

        // The newest results are what "Undo last conversion" removes. A watched folder's are kept apart, so
        // a file arriving in one never takes the place of the user's own last conversion.
        if (succeeded.Count > 0)
        {
            _undo.Remember(succeeded.Select(j => j.OutputPath!), batch.FromWatchedFolder);
            UpdateUndoItem();
        }

        // Copy output file(s) to clipboard if enabled, even when finish notifications are off. Not for a
        // watched folder's results: those arrive unasked and would replace whatever was copied.
        int copiedToClipboard = 0;
        if (succeeded.Count > 0 && _settings.CopyToClipboardOnFinish && !batch.FromWatchedFolder)
        {
            try
            {
                var filePaths = ClipboardPathsFor(succeeded.Select(j => j.OutputPath));
                if (filePaths.Length > 0)
                {
                    var paths = new StringCollection();
                    paths.AddRange(filePaths);
                    Clipboard.SetFileDropList(paths);
                    copiedToClipboard = filePaths.Length;
                }
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // Clipboard busy, ignore silently
            }
        }

        if (failed.Count > 0)
        {
            string title = failed.Count == jobs.Count ? "That didn't work" : $"{failed.Count} of {jobs.Count} files failed";
            Notify(title, failed[0].Error ?? "Unknown error. Details are in the log.", Forms.ToolTipIcon.Warning);
        }
        else if (!_settings.NotifyOnFinish)
        {
            // Finished fine and the user has turned these off; failures above are always shown.
        }
        else if (succeeded.Count > 0)
        {
            string title = succeeded.Count == 1 ? "Done" : $"Done: {succeeded.Count} files";
            string body = string.Join(", ", succeeded.Select(j => j.Operation is CompressTo
                ? $"{Path.GetFileName(j.OutputPath)} ({FileSizes.Format(SizeOf(j.InputPath))} → {FileSizes.Format(SizeOf(j.OutputPath!))})"
                : Path.GetFileName(j.OutputPath)));
            if (cancelled > 0)
                body += $" ({cancelled} cancelled)";
            if (copiedToClipboard > 0)
                body += copiedToClipboard == 1 ? "\nFile copied to clipboard." : "\nFiles copied to clipboard.";

            // With Open and Open folder buttons where Windows allows; portable mode uses the tray's
            // own balloon so nothing is registered under HKCU.
            string first = succeeded[0].OutputPath!;
            bool shownAsToast = !AppPaths.IsPortable
                && FinishedToast.TryShow(title, body, first, single: succeeded.Count == 1, canUndo: _undo.Of(batch.FromWatchedFolder).Contains(first), undoWatched: batch.FromWatchedFolder);
            if (!shownAsToast)
            {
                if (!AppPaths.IsPortable && !_toastFallback)
                {
                    _toastFallback = true;
                    UpdateUndoItem();
                }
                Notify(title, body + "\nClick to show.", Forms.ToolTipIcon.Info, openOnClick: first);
            }
            else if (_toastFallback)
            {
                _toastFallback = false;
                UpdateUndoItem();
            }
        }
        else
        {
            Notify("Cancelled", $"{cancelled} file(s) were not converted.", Forms.ToolTipIcon.Info);
        }
    }

    private System.Windows.Threading.DispatcherTimer? _releaseTimer;

    /// <summary>
    /// A few seconds after the last conversion (or a window) is done, gives the memory it used back
    /// to Windows: a 12-megapixel photo alone is about 48 MB of pixels. Left to itself, .NET keeps
    /// freed memory reserved for next time, so an idle Circularity would stay at its peak size.
    /// One full, compacting collection is cheap at that point, since nothing else is going on.
    /// </summary>
    private void ScheduleMemoryRelease()
    {
        if (_releaseTimer == null)
        {
            _releaseTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _releaseTimer.Tick += (_, _) =>
            {
                _releaseTimer.Stop();
                // Try again later if something started in the meantime.
                if (_queue?.Unfinished.Count > 0 || _dialogOpen)
                    return;
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            };
        }
        _releaseTimer.Stop();
        _releaseTimer.Start();
    }

    /// <summary>Existing files and folders (such as a multi-page PDF's pages folder) ready for the clipboard.</summary>
    internal static string[] ClipboardPathsFor(IEnumerable<string?> outputs) =>
        outputs
            .Where(p => !string.IsNullOrEmpty(p) && (File.Exists(p) || Directory.Exists(p)))
            .Select(p => p!)
            .ToArray();

    private static long SizeOf(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    /// <summary>Sends the user's last conversion's results to the Recycle Bin, and says what happened.</summary>
    private void UndoLast() => Undo(_undo.Own);

    /// <summary>Sends one record's results to the Recycle Bin, and says what happened.</summary>
    private void Undo(UndoLastConversion record)
    {
        if (record.Count == 0)
        {
            Notify("Nothing to undo", "Only the most recent conversion can be undone, once.", Forms.ToolTipIcon.Info);
            return;
        }
        var outcome = record.Undo();
        UpdateUndoItem();
        Log.Write($"Undo: {outcome.Removed} moved to the Recycle Bin, {outcome.Changed} left alone, {outcome.Gone} already gone.");
        Notify(outcome.Removed > 0 ? "Undone" : "Nothing was undone", DescribeUndo(outcome), Forms.ToolTipIcon.Info);
    }

    internal static string DescribeUndo(UndoOutcome outcome)
    {
        static string Files(int n) => n == 1 ? "1 file" : $"{n} files";
        var parts = new List<string>();
        if (outcome.Removed > 0)
            parts.Add($"Moved {Files(outcome.Removed)} to the Recycle Bin.");
        if (outcome.Changed > 0)
            parts.Add($"{Files(outcome.Changed)} had been changed since, so {(outcome.Changed == 1 ? "it was" : "they were")} left alone.");
        if (outcome.Gone > 0)
            parts.Add($"{Files(outcome.Gone)} had already been moved or deleted.");
        return string.Join(" ", parts);
    }

    private void UpdateUndoItem()
    {
        if (_undoItem != null)
        {
            int count = _undo.Own.Count;
            _undoItem.Enabled = count > 0;
            _undoItem.Text = count > 1 ? $"Undo last conversion ({count} files)" : "Undo last conversion";
        }
        if (_undoWatchedItem != null)
        {
            int watched = _undo.Watched.Count;
            _undoWatchedItem.Visible = watched > 0 && (AppPaths.IsPortable || _toastFallback);
            _undoWatchedItem.Text = watched > 1
                ? $"Undo last watched-folder conversion ({watched} files)"
                : "Undo last watched-folder conversion";
        }
    }

    /// <summary>A button on the "Done" notification (or the notification itself) was clicked.</summary>
    private void OnFinishedToastAction(string action, string path)
    {
        if (action is FinishedToast.Undo or FinishedToast.UndoWatched)
        {
            var record = _undo.Of(fromWatchedFolder: action == FinishedToast.UndoWatched);
            if (record.Contains(path))
                Undo(record);
            else
                Notify("That can't be undone any more", "Only the most recent conversion can be undone, once.", Forms.ToolTipIcon.Info);
            return;
        }
        if (action == FinishedToast.Open && File.Exists(path))
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // No app is set to open this kind of file; showing it is the next best thing.
                Log.Write($"Couldn't open {path}: {ex.Message}");
                ShowInExplorer(path);
            }
            return;
        }
        ShowInExplorer(path);
    }

    /// <summary>Opens a folder, or File Explorer with a file selected in its folder.</summary>
    private static void ShowInExplorer(string? target)
    {
        try
        {
            if (Directory.Exists(target))
                Process.Start("explorer.exe", $"\"{target}\"");
            else if (File.Exists(target))
                Process.Start("explorer.exe", $"/select,\"{target}\"");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Log.Write($"Couldn't show {target}: {ex.Message}");
        }
    }
}
