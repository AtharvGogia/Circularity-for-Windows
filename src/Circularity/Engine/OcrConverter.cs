using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;
using PdfPigDocument = UglyToad.PdfPig.PdfDocument;

namespace Circularity.Engine;

/// <summary>
/// Optional text recognition via a user-installed Tesseract:
///  - Image → TXT (any image format Circularity can read, flattened on white and upscaled when small)
///  - Scanned PDF → searchable PDF (<see cref="MakeSearchable"/>), overlaying invisible text on
///    scanned pages via qpdf while keeping original pictures untouched and skipping pages with text
///  - Scanned-page recognition helper used by <see cref="PdfConverter"/> for PDF → TXT
///
/// Tesseract on Windows can't open paths with non-ASCII characters, so every run uses a fresh temp
/// folder as <c>WorkingDirectory</c> and passes only simple ASCII relative file names. Every child
/// process runs inside a <see cref="ChildProcessJob"/> with <c>OMP_THREAD_LIMIT=1</c> so multiple
/// pages can run in parallel and cancellation leaves no orphan process behind.
/// </summary>
internal sealed class OcrConverter : IConverter
{
    internal const int PageRenderDpi = 300;
    internal const int MaxRenderSide = 5000;
    private const int SmallImageThreshold = 1000;
    private const int SmallImageScale = 2;

    private static readonly TimeSpan DefaultPerPageTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan QpdfTimeout = TimeSpan.FromMinutes(3);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Func<string?, TesseractInstallation?> _find;
    private readonly Func<string, TesseractLanguages> _listLanguages;
    private readonly Func<bool> _isQpdfAvailable;
    private readonly Func<string, bool> _needsPassword;
    private readonly TimeSpan _perPageTimeout;

    private volatile bool _enabled;
    private volatile string? _chosenPath;
    private volatile string[] _savedLanguages;

    /// <summary>Notified with each started Tesseract process ID (used by smoke tests to cancel mid-job).</summary>
    internal Action<int>? OnProcessStarted { get; set; }

    public OcrConverter(
        bool enabled = true,
        string? chosenPath = null,
        IReadOnlyList<string>? languages = null,
        Func<string?, TesseractInstallation?>? find = null,
        Func<string, TesseractLanguages>? listLanguages = null,
        Func<bool>? isQpdfAvailable = null,
        Func<string, bool>? needsPassword = null,
        TimeSpan? perPageTimeout = null)
    {
        _enabled = enabled;
        _chosenPath = chosenPath;
        _savedLanguages = languages?.ToArray() ?? Array.Empty<string>();
        _find = find ?? (path => Tesseract.Find(path));
        _listLanguages = listLanguages ?? (exe => Tesseract.ListLanguages(exe));
        _isQpdfAvailable = isQpdfAvailable ?? (() => Qpdf.IsAvailable);
        _needsPassword = needsPassword ?? PdfiumDocument.NeedsPassword;
        _perPageTimeout = perPageTimeout ?? DefaultPerPageTimeout;
    }

    /// <summary>Updates live settings from SettingsWindow/ApplySettings; safe while the queue checks CanHandle.</summary>
    public void Configure(bool enabled, string? chosenPath, IReadOnlyList<string>? languages)
    {
        _enabled = enabled;
        _chosenPath = chosenPath;
        _savedLanguages = languages?.ToArray() ?? Array.Empty<string>();
    }

    /// <summary>Current Tesseract installation, if enabled and found.</summary>
    public TesseractInstallation? FindInstallation() => _enabled ? _find(_chosenPath) : null;

    /// <summary>True when text recognition is enabled, Tesseract is found, and at least one language is installed.</summary>
    public bool IsAvailable
    {
        get
        {
            var install = FindInstallation();
            return install != null && _listLanguages(install.ExePath).Codes.Count > 0;
        }
    }

    public bool CanHandle(string inputPath, Operation operation)
    {
        if (operation is ConvertTo { Target: "txt" })
            return Formats.KindOf(inputPath) == FileKind.Image && IsAvailable;

        if (operation is MakeSearchable)
        {
            return Formats.NormalizedExtension(inputPath) == "pdf"
                && _isQpdfAvailable()
                && IsAvailable
                && !_needsPassword(inputPath);
        }

        return false;
    }

    public string OutputExtension(string inputPath, Operation operation) =>
        operation is MakeSearchable ? "pdf" : "txt";

    public async Task<string> RunAsync(string inputPath, Operation operation, string outputPath, IProgress<double> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return operation switch
        {
            ConvertTo { Target: "txt" } => await ImageToTextAsync(inputPath, outputPath, progress, cancellationToken),
            MakeSearchable => await MakeSearchableAsync(inputPath, outputPath, progress, cancellationToken),
            _ => throw new NotSupportedException($"Can't do '{operation.Describe()}' here."),
        };
    }

    /// <summary>
    /// Whether extracted PDF page text holds real readable text rather than empty space or stray punctuation.
    /// At least three letters or digits counts as text (lone page numbers aren't filtered out).
    /// </summary>
    internal static bool HasReadableText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        int count = 0;
        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c) && ++count >= 3)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Builds Tesseract command-line arguments using only relative ASCII file names. Uses <c>--psm 1</c>
    /// when <c>osd</c> is installed so sideways pages are read accurately, and <c>--psm 3</c> otherwise.
    /// </summary>
    internal static IReadOnlyList<string> BuildArguments(
        string inputFile,
        string outputBase,
        string languageSpec,
        bool hasOsd,
        int dpi,
        bool searchablePdf)
    {
        var args = new List<string>(10)
        {
            inputFile,
            outputBase,
            "-l",
            languageSpec,
            "--psm",
            hasOsd ? "1" : "3",
            "--dpi",
            dpi.ToString(CultureInfo.InvariantCulture),
        };
        if (searchablePdf)
        {
            args.Add("-c");
            args.Add("textonly_pdf=1");
            args.Add("pdf");
        }
        else
        {
            args.Add("txt");
        }
        return args;
    }

    /// <summary>
    /// Normalises recognised text to CRLF, turns form feeds between pages into a single blank line,
    /// and trims trailing blanks from every line and the end of the text.
    /// </summary>
    internal static string CleanUpText(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return "";

        string normalized = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        var segments = normalized.Split('\f');
        var cleaned = new List<string>(segments.Length);

        foreach (string segment in segments)
        {
            var lines = segment.Split('\n');
            for (int i = 0; i < lines.Length; i++)
                lines[i] = lines[i].TrimEnd(' ', '\t');

            int start = 0;
            while (start < lines.Length && lines[start].Length == 0)
                start++;
            int end = lines.Length - 1;
            while (end >= start && lines[end].Length == 0)
                end--;

            if (start <= end)
                cleaned.Add(string.Join("\r\n", lines, start, end - start + 1));
        }

        return string.Join("\r\n\r\n", cleaned);
    }

    /// <summary>
    /// Recognises text on the requested 0-based pages of <paramref name="pdfPath"/> in parallel
    /// (called by <see cref="PdfConverter"/> for PDF → TXT). One bad page is logged and skipped; if
    /// every requested page fails, throws the first error.
    /// </summary>
    internal async Task<Dictionary<int, string>> RecognizePdfPagesAsync(
        string pdfPath,
        IReadOnlyList<int> pageIndices,
        int totalPages,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        var (exePath, langSpec, hasOsd) = ResolveRuntime();
        var results = new ConcurrentDictionary<int, string>();
        if (pageIndices.Count == 0)
            return new Dictionary<int, string>();

        string workDir = CreateWorkDir();
        try
        {
            using var pdf = PdfiumDocument.Open(pdfPath);
            int maxWorkers = WorkerCount(pageIndices.Count);
            int completed = 0;
            int succeeded = 0;
            Exception? firstError = null;
            int alreadyTextCount = Math.Max(0, totalPages - pageIndices.Count);

            await Parallel.ForEachAsync(
                pageIndices,
                new ParallelOptions { MaxDegreeOfParallelism = maxWorkers, CancellationToken = cancellationToken },
                async (pageIndex, ct) =>
                {
                    string pngName = $"p{pageIndex}.png";
                    string outBase = $"t{pageIndex}";
                    string pngPath = Path.Combine(workDir, pngName);
                    string txtPath = Path.Combine(workDir, outBase + ".txt");

                    try
                    {
                        int dpi = RenderPageToPng(pdf, pageIndex, pngPath);
                        var args = BuildArguments(pngName, outBase, langSpec, hasOsd, dpi, searchablePdf: false);
                        await RunTesseractAsync(exePath, workDir, args, ct);

                        string raw = File.Exists(txtPath) ? await File.ReadAllTextAsync(txtPath, Utf8NoBom, ct) : "";
                        results[pageIndex] = CleanUpText(raw);
                        Interlocked.Increment(ref succeeded);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"Text recognition failed on page {pageIndex + 1} of {Path.GetFileName(pdfPath)}: {ex.Message}");
                        Interlocked.CompareExchange(ref firstError, ex, null);
                    }
                    finally
                    {
                        TryDeleteFile(pngPath);
                        TryDeleteFile(txtPath);
                        int done = Interlocked.Increment(ref completed);
                        if (totalPages > 0)
                            progress.Report((alreadyTextCount + done) / (double)totalPages);
                    }
                });

            if (succeeded == 0 && firstError != null)
                throw firstError;

            return results.ToDictionary(pair => pair.Key, pair => pair.Value);
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    private async Task<string> ImageToTextAsync(string inputPath, string outputPath, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var (exePath, langSpec, hasOsd) = ResolveRuntime();
        string workDir = CreateWorkDir();

        try
        {
            string pngName = "page.png";
            string outBase = "out";
            string pngPath = Path.Combine(workDir, pngName);
            string txtPath = Path.Combine(workDir, outBase + ".txt");

            await Sta.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                PrepareImageForOcr(inputPath, pngPath);
                return 0;
            }, "OcrConverter");

            progress.Report(0.2);

            var args = BuildArguments(pngName, outBase, langSpec, hasOsd, PageRenderDpi, searchablePdf: false);
            await RunTesseractAsync(exePath, workDir, args, cancellationToken);

            string raw = File.Exists(txtPath) ? await File.ReadAllTextAsync(txtPath, Utf8NoBom, cancellationToken) : "";
            string cleaned = CleanUpText(raw);
            if (cleaned.Length == 0)
                throw new InvalidOperationException("No text was found in this picture.");

            await File.WriteAllTextAsync(outputPath, cleaned, Utf8NoBom, cancellationToken);
            progress.Report(1);
            return outputPath;
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    private async Task<string> MakeSearchableAsync(string inputPath, string outputPath, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var (exePath, langSpec, hasOsd) = ResolveRuntime();
        if (!_isQpdfAvailable())
            throw new InvalidOperationException("qpdf isn't available. Reinstalling Circularity should fix it.");
        if (_needsPassword(inputPath))
            throw new InvalidOperationException("This PDF is password-protected. Use Unlock first.");

        string sourcePdf = Path.GetFullPath(inputPath);
        int pageCount;
        var scannedPages = new List<int>();
        var croppedPages = new Dictionary<int, PdfRectangle>();

        try
        {
            using var doc = PdfPigDocument.Open(sourcePdf);
            pageCount = doc.NumberOfPages;
            if (pageCount == 0)
                throw new InvalidOperationException("This PDF has no pages.");

            for (int i = 0; i < pageCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = doc.GetPage(i + 1);
                string text = ContentOrderTextExtractor.GetText(page);
                if (HasReadableText(text))
                    continue;

                scannedPages.Add(i);
                var media = page.MediaBox.Bounds;
                var crop = page.CropBox.Bounds;
                var visible = IntersectBox(media, crop);
                if (BoxesDiffer(media, visible))
                    croppedPages[i] = visible;
            }
        }
        catch (PdfDocumentEncryptedException)
        {
            throw new InvalidOperationException("This PDF is password-protected. Use Unlock first.");
        }

        if (scannedPages.Count == 0)
            throw new InvalidOperationException("This PDF already has text you can select.");

        string workDir = CreateWorkDir();
        try
        {
            var pagePdfs = new ConcurrentDictionary<int, string>();
            Exception? firstError = null;
            int completed = 0;

            using (var pdf = PdfiumDocument.Open(sourcePdf))
            {
                int maxWorkers = WorkerCount(scannedPages.Count);
                await Parallel.ForEachAsync(
                    scannedPages,
                    new ParallelOptions { MaxDegreeOfParallelism = maxWorkers, CancellationToken = cancellationToken },
                    async (pageIndex, ct) =>
                    {
                        string pngName = $"r{pageIndex}.png";
                        string outBase = $"t{pageIndex}";
                        string pngPath = Path.Combine(workDir, pngName);
                        string pagePdfPath = Path.Combine(workDir, outBase + ".pdf");

                        try
                        {
                            int dpi = RenderPageToPng(pdf, pageIndex, pngPath);
                            var args = BuildArguments(pngName, outBase, langSpec, hasOsd, dpi, searchablePdf: true);
                            await RunTesseractAsync(exePath, workDir, args, ct);

                            if (!File.Exists(pagePdfPath) || new FileInfo(pagePdfPath).Length == 0)
                                throw new InvalidOperationException($"Tesseract didn't write a text layer for page {pageIndex + 1}.");

                            pagePdfs[pageIndex] = pagePdfPath;
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            Log.Write($"Text recognition failed on page {pageIndex + 1} of {Path.GetFileName(inputPath)}: {ex.Message}");
                            TryDeleteFile(pagePdfPath);
                            Interlocked.CompareExchange(ref firstError, ex, null);
                        }
                        finally
                        {
                            TryDeleteFile(pngPath);
                            int done = Interlocked.Increment(ref completed);
                            progress.Report(0.9 * done / scannedPages.Count);
                        }
                    });
            }

            var orderedSucceeded = scannedPages.Where(pagePdfs.ContainsKey).ToList();
            if (orderedSucceeded.Count == 0)
                throw firstError ?? new InvalidOperationException("Text recognition couldn't read any page of this PDF.");

            cancellationToken.ThrowIfCancellationRequested();

            // Join the per-page invisible text PDFs in order (skip a qpdf call when there's only one).
            string textPdf;
            if (orderedSucceeded.Count == 1)
            {
                textPdf = pagePdfs[orderedSucceeded[0]];
            }
            else
            {
                textPdf = Path.Combine(workDir, "text.pdf");
                var joinArgs = new List<string>(orderedSucceeded.Count + 4) { "--empty", "--pages" };
                foreach (int pageIndex in orderedSucceeded)
                    joinArgs.Add(pagePdfs[pageIndex]);
                joinArgs.Add("--");
                joinArgs.Add(textPdf);

                var joinResult = await Qpdf.RunAsync(joinArgs, cancellationToken, QpdfTimeout);
                if (!joinResult.Succeeded || !File.Exists(textPdf) || new FileInfo(textPdf).Length == 0)
                    throw FriendlyQpdfError(joinResult);
            }

            // qpdf's --overlay centres the original page's CropBox-sized Form XObject inside MediaBox
            // when CropBox != MediaBox, which would shift the page picture. Normalising MediaBox to the
            // visible CropBox on just those pages keeps every picture and text layer aligned to the pixel.
            var boxesToNormalize = orderedSucceeded
                .Where(croppedPages.ContainsKey)
                .ToDictionary(i => i, i => croppedPages[i]);
            string overlayBase = boxesToNormalize.Count > 0
                ? await NormalizeMediaBoxesAsync(sourcePdf, boxesToNormalize, workDir, cancellationToken)
                : sourcePdf;

            string tempOut = Path.Combine(workDir, "searchable.pdf");
            string toRange = PdfPagesConverter.BuildRangeText(orderedSucceeded.Select(i => i + 1).ToList());
            var overlayArgs = new[]
            {
                overlayBase,
                "--overlay",
                $"--file={textPdf}",
                $"--to={toRange}",
                "--",
                tempOut,
            };

            var overlayResult = await Qpdf.RunAsync(overlayArgs, cancellationToken, QpdfTimeout);
            if (!overlayResult.Succeeded || !File.Exists(tempOut) || new FileInfo(tempOut).Length == 0)
                throw FriendlyQpdfError(overlayResult);

            using (var verify = PdfiumDocument.Open(tempOut))
            {
                if (verify.PageCount != pageCount)
                    throw new InvalidOperationException("Adding searchable text changed the number of pages, so nothing was saved.");
            }

            File.Move(tempOut, outputPath, overwrite: true);
            progress.Report(1);
            return outputPath;
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    /// <summary>
    /// Sets <c>/MediaBox</c> (and <c>/CropBox</c>) to the visible crop rectangle on pages whose
    /// CropBox differs from MediaBox, using qpdf's per-object JSON update so all streams, pictures,
    /// outlines and other pages remain byte-for-byte intact.
    /// </summary>
    private static async Task<string> NormalizeMediaBoxesAsync(
        string sourcePdf,
        Dictionary<int, PdfRectangle> boxesByPageIndex,
        string workDir,
        CancellationToken cancellationToken)
    {
        var pagesResult = await Qpdf.RunAsync(
            new[] { sourcePdf, "--json", "--json-key=pages" },
            cancellationToken,
            QpdfTimeout);
        if (!pagesResult.Succeeded || string.IsNullOrWhiteSpace(pagesResult.StandardOutput))
            throw CantPreparePages();

        var pagesDoc = JsonNode.Parse(pagesResult.StandardOutput);
        if (pagesDoc?["pages"] is not JsonArray pagesArray)
            throw CantPreparePages();

        var refByPageIndex = new Dictionary<int, string>();
        foreach (int pageIndex in boxesByPageIndex.Keys)
        {
            if (pageIndex >= 0 && pageIndex < pagesArray.Count
                && pagesArray[pageIndex]?["object"]?.GetValue<string>() is { Length: > 0 } objRef)
            {
                refByPageIndex[pageIndex] = objRef;
            }
        }
        if (refByPageIndex.Count == 0)
            throw CantPreparePages();

        var dumpArgs = new List<string>(refByPageIndex.Count + 3) { sourcePdf, "--json", "--json-key=qpdf" };
        foreach (string objRef in refByPageIndex.Values.Distinct())
            dumpArgs.Add($"--json-object={objRef}");

        var objResult = await Qpdf.RunAsync(dumpArgs, cancellationToken, QpdfTimeout);
        if (!objResult.Succeeded || string.IsNullOrWhiteSpace(objResult.StandardOutput))
            throw CantPreparePages();

        var objDoc = JsonNode.Parse(objResult.StandardOutput);
        if (objDoc?["qpdf"] is not JsonArray qpdfArray || qpdfArray.Count < 2 || qpdfArray[1] is not JsonObject objectsNode)
            throw CantPreparePages();

        foreach (var (pageIndex, box) in boxesByPageIndex)
        {
            if (!refByPageIndex.TryGetValue(pageIndex, out string? objRef))
                throw CantPreparePages();
            if (objectsNode[$"obj:{objRef}"]?["value"] is not JsonObject pageDict)
                throw CantPreparePages();

            pageDict["/MediaBox"] = BoxArray(box);
            pageDict["/CropBox"] = BoxArray(box);
        }

        string patchPath = Path.Combine(workDir, "box-patch.json");
        string normalizedPdf = Path.Combine(workDir, "normalized.pdf");
        var patchRoot = new JsonObject { ["qpdf"] = qpdfArray.DeepClone() };
        await File.WriteAllTextAsync(patchPath, patchRoot.ToJsonString(), Utf8NoBom, cancellationToken);

        var updateResult = await Qpdf.RunAsync(
            new[] { sourcePdf, $"--update-from-json={patchPath}", normalizedPdf },
            cancellationToken,
            QpdfTimeout);
        if (!updateResult.Succeeded || !File.Exists(normalizedPdf) || new FileInfo(normalizedPdf).Length == 0)
            throw CantPreparePages();

        return normalizedPdf;
    }

    /// <summary>Carrying on without the new boxes would shift the page's picture, so nothing is saved instead.</summary>
    private static InvalidOperationException CantPreparePages() => new("Couldn't save the searchable PDF.");

    private static JsonArray BoxArray(PdfRectangle box) => new(
        Math.Round(box.Left, 4),
        Math.Round(box.Bottom, 4),
        Math.Round(box.Right, 4),
        Math.Round(box.Top, 4));

    private static PdfRectangle IntersectBox(PdfRectangle media, PdfRectangle crop)
    {
        double left = Math.Max(media.Left, crop.Left);
        double bottom = Math.Max(media.Bottom, crop.Bottom);
        double right = Math.Min(media.Right, crop.Right);
        double top = Math.Min(media.Top, crop.Top);
        return right > left && top > bottom ? new PdfRectangle(left, bottom, right, top) : media;
    }

    private static bool BoxesDiffer(PdfRectangle a, PdfRectangle b) =>
        Math.Abs(a.Left - b.Left) > 0.5
        || Math.Abs(a.Bottom - b.Bottom) > 0.5
        || Math.Abs(a.Right - b.Right) > 0.5
        || Math.Abs(a.Top - b.Top) > 0.5;

    private (string ExePath, string LanguageSpec, bool HasOsd) ResolveRuntime()
    {
        var install = FindInstallation()
            ?? throw new InvalidOperationException("Tesseract isn't available.");
        var available = _listLanguages(install.ExePath);
        var chosen = Tesseract.ResolveLanguages(_savedLanguages, available.Codes);
        if (chosen.Count == 0)
            throw new InvalidOperationException("No Tesseract languages are installed. Run Tesseract's installer again and tick a language.");
        return (install.ExePath, Tesseract.JoinLanguages(chosen), available.HasOsd);
    }

    /// <summary>Loads an image via <see cref="ImageConverter.LoadOriented"/>, flattens transparency on white, upscales small pictures, and writes a PNG.</summary>
    private static void PrepareImageForOcr(string inputPath, string outputPngPath)
    {
        BitmapSource image = ImageConverter.LoadOriented(inputPath);
        int srcW = image.PixelWidth;
        int srcH = image.PixelHeight;
        int longest = Math.Max(srcW, srcH);

        int dstW = srcW;
        int dstH = srcH;
        if (longest > 0 && longest < SmallImageThreshold)
        {
            dstW = srcW * SmallImageScale;
            dstH = srcH * SmallImageScale;
        }
        else if (longest > MaxRenderSide)
        {
            double shrink = MaxRenderSide / (double)longest;
            dstW = Math.Max(1, (int)Math.Round(srcW * shrink));
            dstH = Math.Max(1, (int)Math.Round(srcH * shrink));
        }

        // Drawing onto a white canvas handles both alpha flattening and high-quality scaling in one pass.
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, dstW, dstH));
            dc.DrawImage(image, new Rect(0, 0, dstW, dstH));
        }
        var target = new RenderTargetBitmap(dstW, dstH, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        var opaque = new FormatConvertedBitmap(target, PixelFormats.Bgr24, null, 0);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(opaque));
        using var stream = File.Create(outputPngPath);
        encoder.Save(stream);
    }

    private static int RenderPageToPng(PdfiumDocument pdf, int pageIndex, string pngPath)
    {
        var (bitmap, effectiveDpi) = pdf.RenderPageAtDpi(pageIndex, PageRenderDpi, MaxRenderSide);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(pngPath);
        encoder.Save(stream);
        return effectiveDpi;
    }

    private async Task RunTesseractAsync(
        string exePath,
        string workDir,
        IReadOnlyList<string> args,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var startInfo = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
            WorkingDirectory = workDir,
        };
        startInfo.Environment["OMP_THREAD_LIMIT"] = "1";
        foreach (string arg in args)
            startInfo.ArgumentList.Add(arg);

        using var job = ChildProcessJob.TryCreate();
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Couldn't start Tesseract.");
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
        timeoutCts.CancelAfter(_perPageTimeout);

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
            throw new TimeoutException($"Tesseract didn't finish a page within {_perPageTimeout.TotalMinutes:0} minutes, so it was stopped.");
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

        if (process.ExitCode != 0)
        {
            string combined = stderr + "\n" + stdout;
            string detail = FirstUsefulLine(stderr) ?? FirstUsefulLine(stdout) ?? $"exit code {process.ExitCode}";
            Log.Write($"Tesseract failed (exit code {process.ExitCode}): {detail}");
            if (combined.Contains("Error opening data file", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Tesseract couldn't load the selected language data. Check Settings → Features → Extras.");
            throw new InvalidOperationException($"Tesseract couldn't read this page ({detail}).");
        }
    }

    private static int WorkerCount(int pageCount) =>
        Math.Max(1, Math.Min(pageCount, Math.Min(4, Math.Max(1, Environment.ProcessorCount / 2))));

    private static string CreateWorkDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"Circularity-ocr-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static InvalidOperationException FriendlyQpdfError(QpdfResult result)
    {
        Log.Write($"qpdf overlay failed (exit code {result.ExitCode}).");
        if (result.IsInvalidPassword)
            return new InvalidOperationException("This PDF is password-protected. Use Unlock first.");
        return new InvalidOperationException("Couldn't save the searchable PDF.");
    }

    private static string? FirstUsefulLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(line => line.Length > 0);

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

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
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
