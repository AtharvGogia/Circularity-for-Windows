using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace Circularity.Engine;

/// <summary>
/// Document conversions through an optional, user-installed LibreOffice:
///  - Documents:     DOCX / DOC / RTF / ODT → PDF, DOCX, TXT, ODT, RTF, EPUB
///  - Spreadsheets:  XLSX / XLS / ODS / CSV → PDF, XLSX, ODS, CSV (first sheet only)
///  - Presentations: PPTX / PPT / ODP → PDF, PPTX, ODP
///  - Extra formats: VSD / VSDX / PUB / PAGES / NUMBERS / KEY → PDF
///
/// Registered last in the queue so Microsoft Office stays first for everything it already does.
/// Runs headless with its own isolated profile, one job at a time (two processes sharing a profile
/// fail), with macros disabled and external links blocked. Every child process is placed in a
/// <see cref="ChildProcessJob"/> so a crash, timeout or cancellation never leaves LibreOffice running.
/// </summary>
internal sealed class LibreOfficeConverter : IConverter
{
    private static readonly byte[] ZipMagic = { 0x50, 0x4B, 0x03, 0x04 };
    private static readonly byte[] OleMagic = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };
    private static readonly byte[] RtfMagic = "{\\rtf"u8.ToArray();

    private static readonly HashSet<string> WordExtensions = new() { "docx", "doc", "rtf", "odt" };
    private static readonly HashSet<string> WordTargets = new() { "pdf", "docx", "txt", "odt", "rtf", "epub" };

    private static readonly HashSet<string> SheetExtensions = new() { "xlsx", "xls", "ods", "csv" };
    private static readonly HashSet<string> SheetTargets = new() { "pdf", "xlsx", "ods", "csv" };

    private static readonly HashSet<string> SlideExtensions = new() { "pptx", "ppt", "odp" };
    private static readonly HashSet<string> SlideTargets = new() { "pdf", "pptx", "odp" };

    private static readonly HashSet<string> PdfOnlyExtensions = new() { "vsd", "vsdx", "pub", "pages", "numbers", "key" };

    private static readonly XNamespace Oor = "http://openoffice.org/2001/registry";
    private static readonly XNamespace Xs = "http://www.w3.org/2001/XMLSchema";
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    // Security settings enforced in our isolated profile before every run: macros never run,
    // active content and untrusted external links are blocked, and Writer/Calc never refresh links.
    private static readonly (string Path, string Name, string Value)[] RequiredProfileSettings =
    {
        ("/org.openoffice.Office.Common/Security/Scripting", "MacroSecurityLevel", "3"),
        ("/org.openoffice.Office.Common/Security/Scripting", "DisableMacrosExecution", "true"),
        ("/org.openoffice.Office.Common/Security/Scripting", "DisableActiveContent", "true"),
        ("/org.openoffice.Office.Common/Security/Scripting", "BlockUntrustedRefererLinks", "true"),
        ("/org.openoffice.Office.Writer/Content/Update", "Link", "2"),
        ("/org.openoffice.Office.Calc/Content/Update", "Link", "2"),
    };

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(3);

    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly string _profileFolder;
    private readonly Func<string?, LibreOfficeInstallation?> _find;
    private readonly TimeSpan _timeout;

    private volatile bool _enabled;
    private volatile string? _chosenPath;

    /// <summary>Notified with the started process ID (used by smoke tests to cancel mid-job).</summary>
    internal Action<int>? OnProcessStarted { get; set; }

    public LibreOfficeConverter(
        bool enabled = true,
        string? chosenPath = null,
        string? profileFolder = null,
        Func<string?, LibreOfficeInstallation?>? find = null,
        TimeSpan? timeout = null)
    {
        _enabled = enabled;
        _chosenPath = chosenPath;
        _profileFolder = profileFolder ?? AppPaths.LibreOfficeFolder;
        _find = find ?? (path => LibreOffice.Find(path));
        _timeout = timeout ?? DefaultTimeout;
    }

    /// <summary>Updates the live settings from SettingsWindow/ApplySettings; safe to call while the queue checks CanHandle.</summary>
    public void Configure(bool enabled, string? chosenPath)
    {
        _enabled = enabled;
        _chosenPath = chosenPath;
    }

    /// <summary>Current LibreOffice installation, if enabled and found.</summary>
    public LibreOfficeInstallation? FindInstallation() => _enabled ? _find(_chosenPath) : null;

    public bool CanHandle(string inputPath, Operation operation)
    {
        if (operation is not ConvertTo { Target: var target })
            return false;
        if (!_enabled || _find(_chosenPath) == null)
            return false;

        string ext = Formats.NormalizedExtension(inputPath);
        if (!SupportsConversion(ext, target))
            return false;

        // .key and .pub are also common SSH key extensions; only offer conversion when the file
        // actually has a Keynote (ZIP) or Publisher (OLE) header.
        if (ext == "key")
            return HasHeader(inputPath, ZipMagic);
        if (ext == "pub")
            return HasHeader(inputPath, OleMagic);

        return true;
    }

    public string OutputExtension(string inputPath, Operation operation) => ((ConvertTo)operation).Target;

    internal static bool SupportsConversion(string ext, string target)
    {
        if (string.IsNullOrEmpty(ext) || string.IsNullOrEmpty(target) || ext == target)
            return false;
        if (WordExtensions.Contains(ext))
            return WordTargets.Contains(target);
        if (SheetExtensions.Contains(ext))
            return SheetTargets.Contains(target);
        if (SlideExtensions.Contains(ext))
            return SlideTargets.Contains(target);
        if (PdfOnlyExtensions.Contains(ext))
            return target == "pdf";
        return false;
    }

    public async Task<string> RunAsync(string inputPath, Operation operation, string outputPath, IProgress<double> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var install = FindInstallation()
            ?? throw new InvalidOperationException("LibreOffice isn't available.");

        string target = ((ConvertTo)operation).Target;
        string ext = Formats.NormalizedExtension(inputPath);

        // LibreOffice exits 0 even for garbage files (turning garbage .docx into a PDF of gibberish),
        // so verify the input's file signature and encryption state before starting LibreOffice.
        ValidateInputHeader(inputPath, ext);

        string? infilter = ext == "csv" ? DetectCsvImportFilterFromFile(inputPath) : null;

        string workDir = Path.Combine(Path.GetTempPath(), $"Circularity-lo-{Guid.NewGuid():N}");
        string outDir = Path.Combine(workDir, "out");
        string tempInput = Path.Combine(workDir, $"input.{ext}");

        try
        {
            Directory.CreateDirectory(outDir);
            File.Copy(inputPath, tempInput, overwrite: true);
            // A read-only original makes a read-only copy, which the clean-up below couldn't delete.
            File.SetAttributes(tempInput, FileAttributes.Normal);

            await _oneAtATime.WaitAsync(cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureProfileSecurity(_profileFolder);

                await RunSofficeAsync(install.RunnerPath, tempInput, outDir, target, infilter, cancellationToken);

                string expectedOutput = Path.Combine(outDir, $"input.{target}");
                if (!File.Exists(expectedOutput) || new FileInfo(expectedOutput).Length == 0)
                    throw new InvalidOperationException($"LibreOffice couldn't convert this .{ext} file to {target.ToUpperInvariant()}.");

                File.Move(expectedOutput, outputPath, overwrite: true);
            }
            finally
            {
                _oneAtATime.Release();
            }
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }

        progress.Report(1);
        return outputPath;
    }

    private async Task RunSofficeAsync(
        string runnerPath,
        string tempInput,
        string outDir,
        string target,
        string? infilter,
        CancellationToken cancellationToken)
    {
        string profileUri = new Uri(Path.GetFullPath(_profileFolder)).AbsoluteUri;
        var startInfo = new ProcessStartInfo(runnerPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(tempInput)!,
        };

        startInfo.ArgumentList.Add($"-env:UserInstallation={profileUri}");
        startInfo.ArgumentList.Add("--headless");
        startInfo.ArgumentList.Add("--invisible");
        startInfo.ArgumentList.Add("--norestore");
        startInfo.ArgumentList.Add("--nologo");
        startInfo.ArgumentList.Add("--nodefault");
        startInfo.ArgumentList.Add("--nolockcheck");
        if (infilter != null)
            startInfo.ArgumentList.Add($"--infilter={infilter}");
        startInfo.ArgumentList.Add("--convert-to");
        startInfo.ArgumentList.Add(ConvertToArgument(target));
        startInfo.ArgumentList.Add("--outdir");
        startInfo.ArgumentList.Add(outDir);
        startInfo.ArgumentList.Add(tempInput);

        using var job = ChildProcessJob.TryCreate();
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Couldn't start LibreOffice.");
        job?.TryAssign(process);
        OnProcessStarted?.Invoke(process.Id);

        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        try
        {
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
            throw new TimeoutException($"LibreOffice didn't finish within {_timeout.TotalMinutes:0} minutes, so it was stopped.");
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
            // Output pipes stayed open (e.g. a lingering grandchild); disposing `job` will clean it up.
        }

        if (process.ExitCode != 0)
        {
            string detail = FirstUsefulLine(stderr) ?? FirstUsefulLine(stdout) ?? $"exit code {process.ExitCode}";
            Log.Write($"LibreOffice failed (exit code {process.ExitCode}): {detail}");
            if (detail.Contains("password", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("encrypted", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("This file is password-protected, so it can't be converted.");
            }
            throw new InvalidOperationException($"LibreOffice couldn't convert this file ({detail}).");
        }
    }

    internal static string ConvertToArgument(string target) => target switch
    {
        "txt" => "txt:Text (encoded):UTF8",
        // Token 1: comma (44), 2: double quote (34), 3: UTF-8 (76), 4: first line (1),
        // 5: column formats (empty), 6: language (0), 7: quote all text cells (false), 8: save as shown (true).
        "csv" => "csv:Text - txt - csv (StarCalc):44,34,76,1,,0,false,true",
        _ => target,
    };

    /// <summary>
    /// Verifies that <paramref name="inputPath"/> matches the expected file signature for <paramref name="ext"/>
    /// and isn't password-protected. Throws a friendly <see cref="InvalidOperationException"/> otherwise.
    /// </summary>
    internal static void ValidateInputHeader(string inputPath, string ext)
    {
        using var stream = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var header = new byte[8];
        int read = ReadUpTo(stream, header);

        if (ext == "csv")
        {
            if (read == 0)
                throw DamagedError(ext);
            return;
        }

        bool isZip = read >= ZipMagic.Length && header.AsSpan(0, ZipMagic.Length).SequenceEqual(ZipMagic);
        bool isOle = read >= OleMagic.Length && header.AsSpan(0, OleMagic.Length).SequenceEqual(OleMagic);
        bool isRtf = read >= RtfMagic.Length && header.AsSpan(0, RtfMagic.Length).SequenceEqual(RtfMagic);

        switch (ext)
        {
            case "docx" or "xlsx" or "pptx" or "vsdx":
                // Encrypted OOXML files are wrapped in an OLE compound document container.
                if (isOle)
                    throw PasswordProtectedError();
                if (!isZip)
                    throw DamagedError(ext);
                break;

            case "odt" or "ods" or "odp":
                if (!isZip)
                    throw DamagedError(ext);
                if (IsEncryptedOdf(stream, ext))
                    throw PasswordProtectedError();
                break;

            case "pages" or "numbers" or "key":
                if (!isZip)
                    throw DamagedError(ext);
                break;

            case "doc" or "xls" or "ppt":
                // Real legacy Office files are OLE, though renamed OOXML (PK) and RTF-in-.doc also exist;
                // HTML or plain text masquerading as .doc/.xls should fail cleanly.
                if (!isOle && !isZip && !isRtf)
                    throw DamagedError(ext);
                break;

            case "vsd" or "pub":
                if (!isOle)
                    throw DamagedError(ext);
                break;

            case "rtf":
                if (!isRtf)
                    throw DamagedError(ext);
                break;
        }
    }

    private static bool IsEncryptedOdf(FileStream stream, string ext)
    {
        try
        {
            stream.Position = 0;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var manifest = archive.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName, "META-INF/manifest.xml", StringComparison.OrdinalIgnoreCase));
            if (manifest == null)
                return false;
            using var reader = new StreamReader(manifest.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var buffer = new char[64 * 1024];
            var text = new StringBuilder();
            int total = 0;
            int n;
            while (total < 1024 * 1024 && (n = reader.Read(buffer, 0, Math.Min(buffer.Length, 1024 * 1024 - total))) > 0)
            {
                text.Append(buffer, 0, n);
                total += n;
            }
            return text.ToString().Contains("encryption-data", StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidDataException)
        {
            throw DamagedError(ext);
        }
    }

    private static bool HasHeader(string path, byte[] magic)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[magic.Length];
            return ReadUpTo(stream, buffer) == magic.Length && buffer.AsSpan().SequenceEqual(magic);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static int ReadUpTo(Stream stream, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer, total, buffer.Length - total);
            if (n == 0)
                break;
            total += n;
        }
        return total;
    }

    private static InvalidOperationException DamagedError(string ext) =>
        new($"The file looks damaged, or isn't really a .{ext} file.");

    private static InvalidOperationException PasswordProtectedError() =>
        new("This file is password-protected, so it can't be converted.");

    /// <summary>
    /// Builds LibreOffice's <c>CSV:&lt;sep&gt;,34,&lt;charset&gt;</c> import filter by detecting the
    /// separator (comma, semicolon, or tab) and whether the file is valid UTF-8 (76) or Windows-1252 (1).
    /// </summary>
    internal static string DetectCsvImportFilterFromFile(string path)
    {
        const int MaxSampleBytes = 64 * 1024;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[MaxSampleBytes];
        int read = ReadUpTo(stream, buffer);
        bool truncated = read == MaxSampleBytes && stream.Position < stream.Length;
        return DetectCsvImportFilter(buffer.AsSpan(0, read), truncated);
    }

    internal static string DetectCsvImportFilter(ReadOnlySpan<byte> sample, bool truncated = false)
    {
        var bytes = sample;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            bytes = bytes[3..];
        if (truncated)
            bytes = TrimTrailingIncompleteUtf8(bytes);

        bool isUtf8 = TryDecodeUtf8(bytes, out string? text);
        int charset = isUtf8 ? 76 : 1; // 76 = UTF-8, 1 = Windows-1252
        text ??= Encoding.Latin1.GetString(bytes);

        int separator = DetectCsvSeparator(text);
        return $"CSV:{separator},34,{charset}";
    }

    private static ReadOnlySpan<byte> TrimTrailingIncompleteUtf8(ReadOnlySpan<byte> bytes)
    {
        // A fixed-size prefix read can split a multi-byte UTF-8 character at the end; trim up to 3 trailing bytes
        // belonging to an incomplete sequence so valid UTF-8 isn't misclassified as Windows-1252.
        int len = bytes.Length;
        int trimmed = 0;
        while (len > 0 && trimmed < 3 && (bytes[len - 1] & 0xC0) == 0x80)
        {
            len--;
            trimmed++;
        }
        if (len > 0 && (bytes[len - 1] & 0x80) != 0)
        {
            byte lead = bytes[len - 1];
            int expected = (lead & 0xE0) == 0xC0 ? 2
                : (lead & 0xF0) == 0xE0 ? 3
                : (lead & 0xF8) == 0xF0 ? 4
                : 0;
            if (expected > trimmed + 1)
                len--;
        }
        return bytes[..len];
    }

    private static bool TryDecodeUtf8(ReadOnlySpan<byte> bytes, out string? text)
    {
        try
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            text = utf8.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = null;
            return false;
        }
    }

    internal static int DetectCsvSeparator(string text)
    {
        var lines = new List<string>(20);
        using (var reader = new StringReader(text))
        {
            while (lines.Count < 20 && reader.ReadLine() is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                    lines.Add(line);
            }
        }
        if (lines.Count == 0)
            return ',';

        // Prefer comma on an exact tie; semicolon and tab are common alternatives.
        char[] candidates = { ',', ';', '\t' };
        char best = ',';
        (int AllLines, int LinesPresent, int ConsistentLines, int TotalCount) bestScore = (0, 0, 0, 0);

        foreach (char sep in candidates)
        {
            var counts = new int[lines.Count];
            int linesPresent = 0;
            int total = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                int c = CountOutsideQuotes(lines[i], sep);
                counts[i] = c;
                if (c > 0)
                    linesPresent++;
                total += c;
            }
            if (total == 0)
                continue;

            int firstCount = counts[0];
            int consistent = firstCount > 0 ? counts.Count(c => c == firstCount) : 0;
            int allLines = linesPresent == lines.Count ? 1 : 0;
            var score = (allLines, linesPresent, consistent, total);
            if (score.CompareTo(bestScore) > 0)
            {
                bestScore = score;
                best = sep;
            }
        }

        return best;
    }

    private static int CountOutsideQuotes(string line, char separator)
    {
        int count = 0;
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    i++; // Escaped quote inside a quoted field.
                else
                    inQuotes = !inQuotes;
            }
            else if (!inQuotes && c == separator)
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>
    /// Ensures <c>&lt;profile&gt;\user\registrymodifications.xcu</c> exists and holds all required
    /// security settings, merging into LibreOffice's rewritten file on later runs and recreating it
    /// cleanly if it's missing or corrupted.
    /// </summary>
    internal static void EnsureProfileSecurity(string profileFolder)
    {
        string userDir = Path.Combine(profileFolder, "user");
        Directory.CreateDirectory(userDir);
        string xcuPath = Path.Combine(userDir, "registrymodifications.xcu");

        XDocument doc;
        if (File.Exists(xcuPath))
        {
            try
            {
                doc = XDocument.Load(xcuPath);
                if (doc.Root == null || doc.Root.Name != Oor + "items")
                    doc = CreateEmptyXcu();
            }
            catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
            {
                Log.Write($"LibreOffice profile registry was unreadable ({ex.Message}); recreating it.");
                doc = CreateEmptyXcu();
            }
        }
        else
        {
            doc = CreateEmptyXcu();
        }

        var root = doc.Root!;
        foreach (var (path, name, value) in RequiredProfileSettings)
        {
            var matchingItems = root.Elements("item")
                .Where(item => string.Equals((string?)item.Attribute(Oor + "path"), path, StringComparison.Ordinal))
                .ToList();

            foreach (var item in matchingItems)
            {
                var matchingProps = item.Elements("prop")
                    .Where(prop => string.Equals((string?)prop.Attribute(Oor + "name"), name, StringComparison.Ordinal))
                    .ToList();
                foreach (var prop in matchingProps)
                    prop.Remove();
                if (!item.HasElements)
                    item.Remove();
            }

            root.Add(new XElement("item",
                new XAttribute(Oor + "path", path),
                new XElement("prop",
                    new XAttribute(Oor + "name", name),
                    new XAttribute(Oor + "op", "fuse"),
                    new XElement("value", value))));
        }

        string tempPath = Path.Combine(userDir, $"registrymodifications.{Guid.NewGuid():N}.tmp");
        try
        {
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                Indent = true,
            };
            using (var writer = XmlWriter.Create(tempPath, settings))
                doc.Save(writer);
            File.Move(tempPath, xcuPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static XDocument CreateEmptyXcu() => new(
        new XDeclaration("1.0", "UTF-8", null),
        new XElement(Oor + "items",
            new XAttribute(XNamespace.Xmlns + "oor", Oor.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "xs", Xs.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "xsi", Xsi.NamespaceName)));

    private static string? FirstUsefulLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(line => line.Length > 0);

    private static void KillProcessTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
            // Already exited or exiting.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
