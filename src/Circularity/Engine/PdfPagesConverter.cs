using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Circularity.Engine;

/// <summary>
/// Reorders, rotates, deletes, extracts and splits PDF pages through the bundled qpdf binary.
/// Keeping all source pages preserves document-level outlines via primary-input mode; subsets
/// (deletions, extractions and splits) build from <c>--empty</c> so no broken bookmarks point
/// at removed pages while form fields and internal links between kept pages stay intact.
/// </summary>
internal sealed class PdfPagesConverter : IConverter
{
    private static readonly TimeSpan MinTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(10);
    private static readonly Regex SplitPartNumber = new(@"part-(\d+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly Func<bool> _isQpdfAvailable;
    private readonly Func<string, bool> _needsPassword;

    public PdfPagesConverter(
        Func<bool>? isQpdfAvailable = null,
        Func<string, bool>? needsPassword = null)
    {
        _isQpdfAvailable = isQpdfAvailable ?? (() => Qpdf.IsAvailable);
        _needsPassword = needsPassword ?? PdfiumDocument.NeedsPassword;
    }

    public bool CanHandle(string inputPath, Operation operation)
    {
        if (operation is not (ArrangePages or SplitPages))
            return false;
        if (!_isQpdfAvailable())
            return false;
        return Formats.NormalizedExtension(inputPath) == "pdf" && !_needsPassword(inputPath);
    }

    public string OutputExtension(string inputPath, Operation operation) => "pdf";

    public async Task<string> RunAsync(string inputPath, Operation operation, string outputPath, IProgress<double> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return operation switch
        {
            ArrangePages arrange => await ArrangeAsync(inputPath, arrange.Pages, outputPath, keepMetadataWhenComplete: !arrange.Extract, progress, cancellationToken),
            SplitPages split => await SplitAsync(inputPath, split.Pages, split.PagesPerFile, outputPath, progress, cancellationToken),
            _ => throw new NotSupportedException($"Can't do '{operation.Describe()}' here."),
        };
    }

    /// <summary>
    /// Collapses 0-based source page indices into 1-based qpdf page range text, folding ascending
    /// consecutive runs into ranges (e.g. <c>[2, 0, 4, 5, 6]</c> → <c>"3,1,5-7"</c>).
    /// </summary>
    internal static string BuildPageRangeText(IReadOnlyList<PageRef> pages)
    {
        if (pages.Count == 0)
            throw new ArgumentException("At least one page is required.", nameof(pages));

        var oneBased = new int[pages.Count];
        for (int i = 0; i < pages.Count; i++)
            oneBased[i] = pages[i].SourceIndex + 1;
        return BuildRangeText(oneBased);
    }

    /// <summary>Collapses 1-based page numbers into compact qpdf range syntax, e.g. <c>"1-3,5,7-9"</c>.</summary>
    internal static string BuildRangeText(IReadOnlyList<int> oneBasedNumbers)
    {
        if (oneBasedNumbers.Count == 0)
            return "";

        var sb = new StringBuilder();
        int runStart = oneBasedNumbers[0];
        int runEnd = runStart;

        for (int i = 1; i < oneBasedNumbers.Count; i++)
        {
            int next = oneBasedNumbers[i];
            if (next == runEnd + 1)
            {
                runEnd = next;
            }
            else
            {
                AppendRun(sb, runStart, runEnd);
                runStart = runEnd = next;
            }
        }
        AppendRun(sb, runStart, runEnd);
        return sb.ToString();
    }

    /// <summary>
    /// Builds qpdf <c>--rotate=+angle:range</c> arguments using 1-based OUTPUT page positions,
    /// since qpdf applies rotation after <c>--pages</c> selects and reorders pages.
    /// </summary>
    internal static List<string> BuildRotateArguments(IReadOnlyList<PageRef> pages)
    {
        var byAngle = new Dictionary<int, List<int>>
        {
            [90] = new(),
            [180] = new(),
            [270] = new(),
        };

        for (int i = 0; i < pages.Count; i++)
        {
            int angle = PageArrangement.NormalizeRotation(pages[i].Rotation);
            if (angle != 0)
                byAngle[angle].Add(i + 1);
        }

        var args = new List<string>();
        foreach (int angle in new[] { 90, 180, 270 })
        {
            if (byAngle[angle].Count > 0)
                args.Add($"--rotate=+{angle}:{BuildRangeText(byAngle[angle])}");
        }
        return args;
    }

    /// <summary>Formats a split part's filename by 1-based position, e.g. "report 01.pdf" or "report 01-04.pdf".</summary>
    internal static string FormatSplitFileName(string baseName, int startPosition, int endPosition, int digits)
    {
        string start = startPosition.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
        if (startPosition == endPosition)
            return $"{baseName} {start}.pdf";
        string end = endPosition.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
        return $"{baseName} {start}-{end}.pdf";
    }

    /// <summary>Scales qpdf's timeout from a 2-minute floor up to 10 minutes for very large PDFs.</summary>
    internal static TimeSpan TimeoutFor(long fileBytes, int pageCount)
    {
        double extraSeconds = Math.Max(0, fileBytes) / (2.0 * 1024 * 1024) + Math.Max(0, pageCount) / 20.0;
        var scaled = MinTimeout + TimeSpan.FromSeconds(extraSeconds);
        return scaled > MaxTimeout ? MaxTimeout : scaled;
    }

    private async Task<string> ArrangeAsync(
        string inputPath,
        IReadOnlyList<PageRef> pages,
        string outputPath,
        bool keepMetadataWhenComplete,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        if (pages.Count == 0)
            throw new InvalidOperationException("Pick at least one page to save.");

        string sourcePdf = Path.GetFullPath(inputPath);
        int sourcePageCount = ReadAndValidateSource(sourcePdf, pages);
        TimeSpan timeout = TimeoutFor(SafeFileSize(sourcePdf), Math.Max(sourcePageCount, pages.Count));

        string tempDir = Path.Combine(Path.GetTempPath(), $"Circularity-pages-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);
            string tempOut = Path.Combine(tempDir, "arranged.pdf");

            bool keepPrimary = keepMetadataWhenComplete && AllSourcePagesPresent(pages, sourcePageCount);
            var args = BuildArrangeArguments(sourcePdf, pages, tempOut, keepPrimary);

            var result = await Qpdf.RunAsync(args, cancellationToken, timeout);
            if (!result.Succeeded || !File.Exists(tempOut) || new FileInfo(tempOut).Length == 0)
                throw FriendlyQpdfError(result, isSplit: false);

            progress.Report(0.85);
            cancellationToken.ThrowIfCancellationRequested();

            VerifyPageCount(tempOut, pages.Count, "Saving changed the number of pages, so nothing was saved.");

            File.Move(tempOut, outputPath, overwrite: true);
            progress.Report(1);
            return outputPath;
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private async Task<string> SplitAsync(
        string inputPath,
        IReadOnlyList<PageRef> pages,
        int pagesPerFile,
        string outputPath,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        if (pages.Count == 0)
            throw new InvalidOperationException("There aren't any pages to split.");
        if (pagesPerFile < 1)
            throw new InvalidOperationException("Pages per file must be at least 1.");

        var ranges = PageArrangement.SplitRanges(pages.Count, pagesPerFile);
        if (ranges.Count == 1)
            return await ArrangeAsync(inputPath, pages, outputPath, keepMetadataWhenComplete: false, progress, cancellationToken);

        string sourcePdf = Path.GetFullPath(inputPath);
        int sourcePageCount = ReadAndValidateSource(sourcePdf, pages);
        TimeSpan timeout = TimeoutFor(SafeFileSize(sourcePdf), Math.Max(sourcePageCount, pages.Count));

        File.Delete(outputPath);
        OutputPaths.Forget(outputPath);
        string folder = OutputPaths.ReserveFolder(inputPath, "split");

        string tempDir = Path.Combine(Path.GetTempPath(), $"Circularity-pages-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);
            string arrangedTemp = Path.Combine(tempDir, "arranged.pdf");
            string partsDir = Path.Combine(tempDir, "parts");
            Directory.CreateDirectory(partsDir);

            // Step 1: apply the current page order, deletions and rotations once (using --empty so no
            // broken outlines carry into split files).
            var arrangeArgs = BuildArrangeArguments(sourcePdf, pages, arrangedTemp, keepPrimary: false);
            var arrangeResult = await Qpdf.RunAsync(arrangeArgs, cancellationToken, timeout);
            if (!arrangeResult.Succeeded || !File.Exists(arrangedTemp) || new FileInfo(arrangedTemp).Length == 0)
                throw FriendlyQpdfError(arrangeResult, isSplit: true);

            progress.Report(0.25);
            cancellationToken.ThrowIfCancellationRequested();

            // Step 2: split the arranged PDF in a single qpdf pass, which scales cleanly to hundreds of pages.
            string partBase = Path.Combine(partsDir, "part.pdf");
            var splitArgs = new[] { arrangedTemp, $"--split-pages={pagesPerFile}", partBase };
            var splitResult = await Qpdf.RunAsync(splitArgs, cancellationToken, timeout);
            if (!splitResult.Succeeded)
                throw FriendlyQpdfError(splitResult, isSplit: true);

            string[] splitFiles = Directory.GetFiles(partsDir, "part-*.pdf")
                .OrderBy(ExtractSplitOrder)
                .ToArray();
            if (splitFiles.Length != ranges.Count)
            {
                Log.Write($"qpdf split produced {splitFiles.Length} file(s), expected {ranges.Count}.");
                throw new InvalidOperationException("Splitting didn't produce the expected files, so nothing was saved.");
            }

            progress.Report(0.5);

            string baseName = Path.GetFileNameWithoutExtension(inputPath);
            int digits = Math.Max(2, pages.Count.ToString(CultureInfo.InvariantCulture).Length);

            for (int i = 0; i < ranges.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (start, count) = ranges[i];
                string partFile = splitFiles[i];
                VerifyPageCount(partFile, count, "Splitting changed the number of pages, so nothing was saved.");

                string targetName = FormatSplitFileName(baseName, start + 1, start + count, digits);
                File.Move(partFile, Path.Combine(folder, targetName), overwrite: true);
                progress.Report(0.5 + 0.5 * (i + 1) / ranges.Count);
            }

            return folder;
        }
        catch
        {
            TryDeleteDirectory(folder);
            OutputPaths.Forget(folder);
            throw;
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static List<string> BuildArrangeArguments(string sourcePdf, IReadOnlyList<PageRef> pages, string outputPdf, bool keepPrimary)
    {
        string range = BuildPageRangeText(pages);
        var args = new List<string>();
        if (keepPrimary)
        {
            args.Add(sourcePdf);
            args.Add("--pages");
            args.Add(".");
            args.Add(range);
            args.Add("--");
        }
        else
        {
            args.Add("--empty");
            args.Add("--pages");
            args.Add($"--file={sourcePdf}");
            args.Add($"--range={range}");
            args.Add("--");
        }
        args.AddRange(BuildRotateArguments(pages));
        args.Add(outputPdf);
        return args;
    }

    private static bool AllSourcePagesPresent(IReadOnlyList<PageRef> pages, int sourcePageCount)
    {
        if (pages.Count != sourcePageCount)
            return false;
        var seen = new bool[sourcePageCount];
        foreach (var page in pages)
        {
            if (page.SourceIndex < 0 || page.SourceIndex >= sourcePageCount || seen[page.SourceIndex])
                return false;
            seen[page.SourceIndex] = true;
        }
        return true;
    }

    private int ReadAndValidateSource(string sourcePdf, IReadOnlyList<PageRef> pages)
    {
        if (_needsPassword(sourcePdf))
            throw new InvalidOperationException("This PDF is password-protected. Use Unlock first.");

        int sourcePageCount;
        using (var doc = PdfiumDocument.Open(sourcePdf))
            sourcePageCount = doc.PageCount;

        foreach (var page in pages)
        {
            if (page.SourceIndex < 0 || page.SourceIndex >= sourcePageCount)
                throw new InvalidOperationException("One of the chosen pages isn't in this PDF.");
        }
        return sourcePageCount;
    }

    private static void VerifyPageCount(string pdfPath, int expectedPages, string errorMessage)
    {
        using var verify = PdfiumDocument.Open(pdfPath);
        if (verify.PageCount != expectedPages)
            throw new InvalidOperationException(errorMessage);
    }

    private static InvalidOperationException FriendlyQpdfError(QpdfResult result, bool isSplit)
    {
        Log.Write($"qpdf pages failed (exit code {result.ExitCode}).");
        if (result.IsInvalidPassword)
            return new InvalidOperationException("This PDF is password-protected. Use Unlock first.");

        string combined = result.StandardError + "\n" + result.StandardOutput;
        if (combined.Contains("permission", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("not allowed", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("assemble", StringComparison.OrdinalIgnoreCase))
        {
            return new InvalidOperationException("This PDF doesn't allow changing its pages.");
        }

        return new InvalidOperationException(isSplit ? "Couldn't split this PDF." : "Couldn't save the updated PDF.");
    }

    private static int ExtractSplitOrder(string path)
    {
        var match = SplitPartNumber.Match(Path.GetFileName(path));
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
            ? n
            : int.MaxValue;
    }

    private static long SafeFileSize(string path)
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

    private static void AppendRun(StringBuilder sb, int start, int end)
    {
        if (sb.Length > 0)
            sb.Append(',');
        if (start == end)
            sb.Append(start.ToString(CultureInfo.InvariantCulture));
        else
            sb.Append(start.ToString(CultureInfo.InvariantCulture)).Append('-').Append(end.ToString(CultureInfo.InvariantCulture));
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
