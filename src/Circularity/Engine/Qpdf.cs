using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Circularity.Engine;

/// <summary>Outcome of one qpdf run. Exit code 0 is clean; 3 means it succeeded with warnings.</summary>
internal sealed record QpdfResult(int ExitCode, string StandardOutput, string StandardError)
{
    public bool Succeeded => ExitCode is 0 or 3;

    public bool IsInvalidPassword =>
        StandardError.Contains("invalid password", StringComparison.OrdinalIgnoreCase)
        || StandardOutput.Contains("invalid password", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Locates and runs the bundled qpdf binary for PDF encryption and decryption.
/// Arguments are always piped over UTF-8 stdin (<c>qpdf @-</c>) so passwords and file paths
/// never appear on any process command line.
/// </summary>
internal static class Qpdf
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Optional test hook called with the started qpdf process ID before stdin is closed, so smoke
    /// tests can inspect the live process command line reliably without racing its exit.
    /// </summary>
    internal static Action<int>? OnProcessStarted { get; set; }

    public static bool IsAvailable => Locate() != null;

    /// <summary>
    /// Finds qpdf.exe: <c>QPDF_PATH</c>, then <c>&lt;app&gt;\qpdf\qpdf.exe</c>, then
    /// <c>build\qpdf\out\qpdf.exe</c> found by walking up in development builds, then <c>PATH</c>.
    /// Never the current folder: passwords are handed to whatever is found here.
    /// </summary>
    public static string? Locate() => Locate(
        AppContext.BaseDirectory,
        Environment.GetEnvironmentVariable("QPDF_PATH"),
        Environment.GetEnvironmentVariable("PATH"));

    internal static string? Locate(string? baseDirectory, string? envPath, string? pathVar)
    {
        if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath))
            return Path.GetFullPath(envPath);

        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            string bundled = Path.Combine(baseDirectory, "qpdf", "qpdf.exe");
            if (File.Exists(bundled))
                return bundled;

            if (WalkUpForDevBuild(baseDirectory) is { } fromBase)
                return fromBase;
        }

        if (!string.IsNullOrWhiteSpace(pathVar))
        {
            foreach (string dir in pathVar.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string trimmed = dir.Trim('"');
                if (trimmed.Length == 0)
                    continue;
                string candidate = Path.Combine(trimmed, "qpdf.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    /// <summary>Rejects arguments containing line breaks, which would split <c>qpdf @-</c> input.</summary>
    internal static void ValidateArguments(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i] ?? throw new ArgumentException("qpdf arguments cannot be null.", nameof(args));
            if (arg.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                throw new ArgumentException("qpdf arguments cannot contain line breaks.", nameof(args));
        }
    }

    /// <summary>
    /// Runs <c>qpdf @-</c>, passing every argument on its own UTF-8 line over stdin so passwords
    /// never appear on the command line. Never logs arguments.
    /// </summary>
    public static async Task<QpdfResult> RunAsync(
        IReadOnlyList<string> args,
        CancellationToken cancellationToken,
        TimeSpan timeout,
        string? qpdfPath = null)
    {
        ValidateArguments(args);
        cancellationToken.ThrowIfCancellationRequested();

        string exe = qpdfPath ?? Locate()
            ?? throw new InvalidOperationException("qpdf isn't available. Reinstalling Circularity should fix it.");

        var startInfo = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };
        startInfo.ArgumentList.Add("@-");

        using var job = ChildProcessJob.TryCreate();
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Couldn't start qpdf.");
        job?.TryAssign(process);
        OnProcessStarted?.Invoke(process.Id);

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            var payload = new StringBuilder();
            foreach (string arg in args)
            {
                payload.Append(arg);
                payload.Append('\n');
            }
            byte[] bytes = Utf8NoBom.GetBytes(payload.ToString());
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(bytes, timeoutCts.Token);
                await process.StandardInput.BaseStream.FlushAsync(timeoutCts.Token);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // qpdf can close stdin early on an immediate error; WaitForExitAsync collects its exit code.
            }

            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
            try
            {
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (TimeoutException)
            {
            }
            _ = stdoutTask.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            _ = stderrTask.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);

            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"qpdf didn't finish within {timeout.TotalSeconds:0} seconds, so it was stopped.");
        }

        string stdout = "";
        string stderr = "";
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(5));
            stdout = stdoutTask.Result;
            stderr = stderrTask.Result;
        }
        catch (TimeoutException)
        {
        }

        return new QpdfResult(process.ExitCode, stdout, stderr);
    }

    /// <summary>Version and path for Diagnostics, or null if qpdf isn't found.</summary>
    public static string? Version(string? qpdfPath = null)
    {
        string? path = qpdfPath ?? Locate();
        if (path == null)
            return null;
        try
        {
            var startInfo = new ProcessStartInfo(path)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Utf8NoBom,
            };
            startInfo.ArgumentList.Add("--version");
            using var job = ChildProcessJob.TryCreate();
            using var process = Process.Start(startInfo);
            if (process == null)
                return $"qpdf (couldn't be run) at {path}";
            job?.TryAssign(process);
            var outputTask = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                KillProcessTree(process);
                return $"qpdf (couldn't be run) at {path}";
            }
            string first = (outputTask.GetAwaiter().GetResult().Split('\n').FirstOrDefault() ?? "").Trim();
            // "qpdf version 12.4.3" → "qpdf 12.4.3"
            var parts = first.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string label = parts.Length >= 3 && parts[1] == "version" ? $"qpdf {parts[2]}" : "qpdf";
            return $"{label} at {path}";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            return $"qpdf (couldn't be run) at {path}";
        }
    }

    private static string? WalkUpForDevBuild(string startDirectory)
    {
        try
        {
            var dir = new DirectoryInfo(startDirectory);
            for (int depth = 0; depth < 12 && dir != null; depth++, dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "build", "qpdf", "out", "qpdf.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return null;
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
        }
    }
}
