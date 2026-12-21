using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Circularity.Engine;

/// <summary>
/// Office documents through the user's own Microsoft Office, when it's installed: the best possible
/// fidelity, because it's the real Word / Excel / PowerPoint doing the work, invisibly.
///
///  - Word:       DOCX / DOC / RTF / ODT → PDF, DOCX, TXT
///  - Excel:      XLSX / XLS / ODS / CSV → PDF
///  - PowerPoint: PPTX / PPT / ODP → PDF
///
/// Office may hand us a copy the user already has open (PowerPoint always does) instead of a new
/// hidden one. So we only close the app afterwards if it had no documents open when we started,
/// and any setting we change on it is put back.
///
/// Macros never run: Office lets a program that drives it run a document's macros by default (its
/// "low" automation security), so the app is switched to "force disable" before anything is opened.
///
/// An invisible Office app that shows a prompt waits forever, so: documents are opened with a dummy
/// password (a protected file fails at once instead of asking for one), and a watchdog ends the copy
/// of Office we started if it takes too long or the job is cancelled.
/// </summary>
internal sealed class OfficeConverter : IConverter
{
    // Office's own constants.
    private const int WdFormatText = 2, WdFormatDocx = 16, WdFormatPdf = 17, WdDoNotSaveChanges = 0, WdAlertsNone = 0;
    private const int XlTypePdf = 0;
    private const int PpSaveAsPdf = 32, MsoTrue = -1, MsoFalse = 0;
    private const int Utf8CodePage = 65001;
    private const int MsoAutomationSecurityForceDisable = 3;
    private const string NoPassword = "Circularity-not-a-password";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan DefaultKillWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultAbandonedWait = TimeSpan.FromSeconds(2);

    // One gate per Office app: two conversions on the same app (e.g. two Word jobs) collide in
    // Office automation, while different apps (e.g. Word and Excel) can still run in parallel.
    // A gate stays held until the STA/COM worker actually finishes, even after cancel or timeout.
    private static readonly AppGate WordGate = new();
    private static readonly AppGate ExcelGate = new();
    private static readonly AppGate PowerPointGate = new();

    internal enum OfficeApp { Word, Excel, PowerPoint }

    internal readonly record struct RunningWork(Task Worker, Func<bool>? KillIfOurs = null);

    private readonly bool _hasWord;
    private readonly bool _hasExcel;
    private readonly bool _hasPowerPoint;
    private readonly Func<OfficeApp, string, string, string, RunningWork> _startOnApp;
    private readonly Func<OfficeApp, AppGate> _gateFor;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _killWait;
    private readonly TimeSpan _abandonedWait;

    public OfficeConverter()
        : this(
            hasWord: Installed("Word.Application"),
            hasExcel: Installed("Excel.Application"),
            hasPowerPoint: Installed("PowerPoint.Application"))
    {
    }

    internal OfficeConverter(
        bool hasWord = true,
        bool hasExcel = true,
        bool hasPowerPoint = true,
        Func<OfficeApp, string, string, string, RunningWork>? startOnApp = null,
        Func<OfficeApp, AppGate>? gateFor = null,
        TimeSpan? timeout = null,
        TimeSpan? killWait = null,
        TimeSpan? abandonedWait = null)
    {
        _hasWord = hasWord;
        _hasExcel = hasExcel;
        _hasPowerPoint = hasPowerPoint;
        _timeout = timeout ?? DefaultTimeout;
        _killWait = killWait ?? DefaultKillWait;
        _abandonedWait = abandonedWait ?? DefaultAbandonedWait;
        _startOnApp = startOnApp ?? StartComWork;
        _gateFor = gateFor ?? GateFor;
    }

    internal static OfficeApp AppForExtension(string ext) => ext switch
    {
        "xlsx" or "xls" or "ods" or "csv" => OfficeApp.Excel,
        "pptx" or "ppt" or "odp" => OfficeApp.PowerPoint,
        _ => OfficeApp.Word,
    };

    internal static AppGate GateFor(OfficeApp app) => app switch
    {
        OfficeApp.Excel => ExcelGate,
        OfficeApp.PowerPoint => PowerPointGate,
        _ => WordGate,
    };

    private static string AppDisplayName(OfficeApp app) => app switch
    {
        OfficeApp.Excel => "Excel",
        OfficeApp.PowerPoint => "PowerPoint",
        _ => "Word",
    };

    public bool CanHandle(string inputPath, Operation operation)
    {
        if (operation is not ConvertTo { Target: var target })
            return false;
        string ext = Formats.NormalizedExtension(inputPath);
        return ext switch
        {
            "docx" or "doc" or "rtf" or "odt" => _hasWord && (target is "pdf" or "txt" || (target == "docx" && ext != "docx")),
            "xlsx" or "xls" or "ods" or "csv" => _hasExcel && target == "pdf",
            "pptx" or "ppt" or "odp" => _hasPowerPoint && target == "pdf",
            _ => false,
        };
    }

    public string OutputExtension(string inputPath, Operation operation) => ((ConvertTo)operation).Target;

    public async Task<string> RunAsync(string inputPath, Operation operation, string outputPath, IProgress<double> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string target = ((ConvertTo)operation).Target;
        string ext = Formats.NormalizedExtension(inputPath);
        var app = AppForExtension(ext);
        string appName = AppDisplayName(app);
        var gate = _gateFor(app);

        await gate.AcquireAsync(appName, cancellationToken, _abandonedWait);
        bool handedOff = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var running = _startOnApp(app, inputPath, outputPath, target);
            var work = running.Worker;

            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var finished = await Task.WhenAny(work, Task.Delay(_timeout, delayCts.Token));
            if (finished != work)
            {
                // Stuck or cancelled. End the process if we started it, and keep the gate held
                // until the STA/COM worker actually exits so a second job can't enter the same
                // Office instance concurrently.
                bool killed = running.KillIfOurs?.Invoke() ?? false;
                if (killed)
                    await Task.WhenAny(work, Task.Delay(_killWait));

                if (!work.IsCompleted)
                {
                    handedOff = true;
                    gate.ReleaseWhenCompleted(work);
                }
                else
                {
                    _ = work.Exception;
                }

                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException($"{appName} didn't finish within {_timeout.TotalMinutes:0} minutes, so it was stopped.");
            }

            delayCts.Cancel();
            await work;
        }
        finally
        {
            if (!handedOff)
                gate.Release();
        }

        progress.Report(1);
        return outputPath;
    }

    private static RunningWork StartComWork(OfficeApp app, string inputPath, string outputPath, string target)
    {
        var session = new Session();

        var work = Sta.Run(() =>
        {
            // Office won't always overwrite, and the placeholder is empty anyway.
            File.Delete(outputPath);
            switch (app)
            {
                case OfficeApp.Excel:
                    WithExcel(session, inputPath, outputPath);
                    break;
                case OfficeApp.PowerPoint:
                    WithPowerPoint(session, inputPath, outputPath);
                    break;
                default:
                    WithWord(session, inputPath, outputPath, target);
                    break;
            }
            return 0;
        }, "OfficeConverter");

        return new RunningWork(work, session.KillIfOurs);
    }

    /// <summary>
    /// Serializes conversions for one Office app. When a conversion is cancelled or times out while
    /// its COM worker is still running (e.g. attached to the user's open Office instance), the gate
    /// stays held until that worker task actually finishes, and waiters fail promptly instead of
    /// hanging forever or entering the busy Office instance concurrently.
    /// </summary>
    internal sealed class AppGate
    {
        private readonly object _sync = new();
        private readonly SemaphoreSlim _semaphore = new(1, 1);
        private bool _isAbandoned;
        private CancellationTokenSource _abandonedSignal = new();

        public int CurrentCount => _semaphore.CurrentCount;

        public async Task AcquireAsync(string appName, CancellationToken cancellationToken, TimeSpan abandonedWait)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool abandoned;
                CancellationToken abandonedToken;
                lock (_sync)
                {
                    abandoned = _isAbandoned;
                    abandonedToken = _abandonedSignal.Token;
                }

                if (abandoned)
                {
                    if (abandonedWait <= TimeSpan.Zero)
                    {
                        if (_semaphore.Wait(0))
                            return;
                        throw new InvalidOperationException($"{appName} is still busy with a previous conversion.");
                    }

                    using var graceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    graceCts.CancelAfter(abandonedWait);
                    try
                    {
                        await _semaphore.WaitAsync(graceCts.Token);
                        return;
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // If the stuck worker finished during our wait and another live job took over,
                        // return to normal waiting rather than reporting a stuck conversion.
                        lock (_sync)
                        {
                            if (!_isAbandoned)
                                continue;
                        }
                        throw new InvalidOperationException($"{appName} is still busy with a previous conversion.");
                    }
                }

                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, abandonedToken);
                try
                {
                    await _semaphore.WaitAsync(linked.Token);
                    return;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && abandonedToken.IsCancellationRequested)
                {
                    // The active holder was abandoned while we waited; re-check under the short grace period.
                }
            }
        }

        public void Release()
        {
            lock (_sync)
            {
                if (_isAbandoned)
                {
                    _isAbandoned = false;
                    // Don't dispose the old CTS: a concurrent waiter may still be linking to its token.
                    _abandonedSignal = new CancellationTokenSource();
                }
                _semaphore.Release();
            }
        }

        public void ReleaseWhenCompleted(Task workerTask)
        {
            CancellationTokenSource toSignal;
            lock (_sync)
            {
                _isAbandoned = true;
                toSignal = _abandonedSignal;
            }
            toSignal.Cancel();

            _ = workerTask.ContinueWith(
                t =>
                {
                    _ = t.Exception;
                    Release();
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private static void WithWord(Session session, string inputPath, string outputPath, string target)
    {
        dynamic word = session.Start("Word.Application", "WINWORD");
        bool wasIdle = word.Documents.Count == 0;
        session.OursToEnd = wasIdle;
        int alerts = word.DisplayAlerts;
        int security = word.AutomationSecurity;
        try
        {
            word.DisplayAlerts = WdAlertsNone;
            word.AutomationSecurity = MsoAutomationSecurityForceDisable;
            // FileName, ConfirmConversions, ReadOnly, AddToRecentFiles, PasswordDocument
            dynamic document = word.Documents.Open(inputPath, false, true, false, NoPassword);
            try
            {
                if (target == "txt")
                {
                    // Encoding is SaveAs2's 12th parameter.
                    var missing = Type.Missing;
                    document.SaveAs2(outputPath, WdFormatText, missing, missing, false, missing, missing, missing, missing, missing, missing, Utf8CodePage);
                }
                else
                {
                    document.SaveAs2(outputPath, target == "pdf" ? WdFormatPdf : WdFormatDocx);
                }
            }
            finally
            {
                document.Close(WdDoNotSaveChanges);
                Release(document);
            }
        }
        finally
        {
            word.DisplayAlerts = alerts;
            word.AutomationSecurity = security;
            if (wasIdle)
                word.Quit(WdDoNotSaveChanges);
            Release(word);
        }
    }

    private static void WithExcel(Session session, string inputPath, string outputPath)
    {
        dynamic excel = session.Start("Excel.Application", "EXCEL");
        bool wasIdle = excel.Workbooks.Count == 0;
        session.OursToEnd = wasIdle;
        bool alerts = excel.DisplayAlerts;
        int security = excel.AutomationSecurity;
        try
        {
            excel.DisplayAlerts = false;
            excel.AutomationSecurity = MsoAutomationSecurityForceDisable;
            // FileName, UpdateLinks (0 = don't), ReadOnly, Format, Password
            dynamic workbook = excel.Workbooks.Open(inputPath, 0, true, Type.Missing, NoPassword);
            try
            {
                workbook.ExportAsFixedFormat(XlTypePdf, outputPath);
            }
            finally
            {
                workbook.Close(false);
                Release(workbook);
            }
        }
        finally
        {
            excel.DisplayAlerts = alerts;
            excel.AutomationSecurity = security;
            if (wasIdle)
                excel.Quit();
            Release(excel);
        }
    }

    private static void WithPowerPoint(Session session, string inputPath, string outputPath)
    {
        dynamic powerPoint = session.Start("PowerPoint.Application", "POWERPNT");
        bool wasIdle = powerPoint.Presentations.Count == 0;
        session.OursToEnd = wasIdle;
        int security = powerPoint.AutomationSecurity;
        try
        {
            powerPoint.AutomationSecurity = MsoAutomationSecurityForceDisable;
            // FileName, ReadOnly, Untitled, WithWindow (no window, so nothing flashes on screen).
            // "::password::" on the end makes a protected file fail instead of prompting.
            dynamic presentation = powerPoint.Presentations.Open($"{inputPath}::{NoPassword}::", MsoTrue, MsoFalse, MsoFalse);
            try
            {
                presentation.SaveAs(outputPath, PpSaveAsPdf);
            }
            finally
            {
                presentation.Close();
                Release(presentation);
            }
        }
        finally
        {
            powerPoint.AutomationSecurity = security;
            if (wasIdle)
                powerPoint.Quit();
            Release(powerPoint);
        }
    }

    private static bool Installed(string progId) => Type.GetTypeFromProgID(progId) != null;

    private static void Release(object comObject)
    {
        if (Marshal.IsComObject(comObject))
            Marshal.FinalReleaseComObject(comObject);
    }

    /// <summary>Starts (or attaches to) an Office app and remembers which process, if any, we started.</summary>
    private sealed class Session
    {
        private volatile int _processId;

        public string AppName { get; private set; } = "Office";

        /// <summary>True only when the app had nothing open, i.e. it's ours and safe to end.</summary>
        public volatile bool OursToEnd;

        public dynamic Start(string progId, string processName)
        {
            AppName = progId.Split('.')[0];
            var before = Process.GetProcessesByName(processName).Select(p => p.Id).ToHashSet();
            dynamic app = Activator.CreateInstance(Type.GetTypeFromProgID(progId) ?? throw new InvalidOperationException($"{AppName} isn't installed."))!;
            // A brand-new process is the one we started; if none appeared, we attached to the user's.
            _processId = Process.GetProcessesByName(processName).Select(p => p.Id).FirstOrDefault(id => !before.Contains(id));
            return app;
        }

        public bool KillIfOurs()
        {
            if (!OursToEnd || _processId == 0)
                return false;
            try
            {
                using var process = Process.GetProcessById(_processId);
                process.Kill();
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // Already gone.
                return false;
            }
        }
    }
}
