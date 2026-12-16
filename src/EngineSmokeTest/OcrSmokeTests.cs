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
using Circularity;
using Circularity.Engine;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using PdfPigDocument = UglyToad.PdfPig.PdfDocument;

namespace EngineSmokeTest;

/// <summary>
/// End-to-end text recognition smoke tests with a real local Tesseract install:
///  - Image → TXT: normal, sideways 90°, small (< 1000 px), transparent background, Unicode path, blank image
///  - Scanned PDF → Searchable PDF: 3-page scan (text, word position vs ink, unchanged pixels, page count),
///    /Rotate 90 page, CropBox-offset page, mixed text+scan PDF, all-text refusal, cancel cleanup,
///    and a 10-page scan timing check
///  - PDF → TXT: mixed PDF in page order, and scanned PDF without Tesseract refusing with the guidance message
/// </summary>
internal static class OcrSmokeTests
{
    public static async Task Run(string dir, Action<string, bool, string> check)
    {
        var install = Tesseract.Find(bypassCache: true);
        if (install == null)
        {
            Console.WriteLine("skip OCR checks (Tesseract not installed)");
            return;
        }
        var langs = Tesseract.ListLanguages(install.ExePath, bypassCache: true);
        if (!langs.Codes.Contains("eng", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine($"skip OCR checks (Tesseract at {install.ExePath} doesn't have English installed)");
            return;
        }
        Console.WriteLine($"Tesseract: {install.Version ?? "unknown"} at {install.ExePath} ({string.Join(", ", langs.Codes)}{(langs.HasOsd ? ", osd" : "")})");

        string ocrDir = Path.Combine(dir, "ocr");
        Directory.CreateDirectory(ocrDir);

        var ocr = new OcrConverter(enabled: true, chosenPath: install.ExePath, languages: new[] { "eng" });
        var pdfWithOcr = new PdfConverter(ocr);
        var pdfWithoutOcr = new PdfConverter(ocr: null);
        using var queue = new ConversionQueue(new IConverter[] { pdfWithOcr, ocr });
        using var noOcrQueue = new ConversionQueue(new IConverter[] { pdfWithoutOcr });

        async Task<ConversionJob> Do(ConversionQueue q, string file, Operation op)
        {
            var done = new TaskCompletionSource<ConversionBatch>();
            void Handler(ConversionBatch b) => done.TrySetResult(b);
            q.BatchFinished += Handler;
            try
            {
                q.Enqueue(new[] { file }, op);
                return (await done.Task).Jobs[0];
            }
            finally
            {
                q.BatchFinished -= Handler;
            }
        }
        static string Name(ConversionJob job) =>
            job.State == JobState.Succeeded ? Path.GetFileName(job.OutputPath)! : $"{job.State}: {job.Error}";

        // 1. Generate test pictures with WPF on an STA thread.
        string normalPng = Path.Combine(ocrDir, "normal.png");
        string sidewaysPng = Path.Combine(ocrDir, "sideways.png");
        string smallPng = Path.Combine(ocrDir, "small.png");
        string transparentPng = Path.Combine(ocrDir, "transparent.png");
        string blankPng = Path.Combine(ocrDir, "blank.png");
        string unicodeFolder = Path.Combine(ocrDir, "café 日本語");
        Directory.CreateDirectory(unicodeFolder);
        string unicodePng = Path.Combine(unicodeFolder, "résumé 書類.png");

        await Sta.Run(() =>
        {
            WriteTextPng(normalPng, 1200, 320, "Circularity reads printed text clearly.", fontSize: 44, transparent: false, rotate90: false);
            WriteTextPng(sidewaysPng, 1200, 320, "Sideways document page heading.", fontSize: 44, transparent: false, rotate90: true);
            WriteTextPng(smallPng, 460, 120, "Small label text", fontSize: 22, transparent: false, rotate90: false);
            WriteTextPng(transparentPng, 1200, 320, "Transparent background phrase.", fontSize: 44, transparent: true, rotate90: false);
            WriteTextPng(unicodePng, 1200, 320, "Accented folder path works.", fontSize: 44, transparent: false, rotate90: false);
            WriteTextPng(blankPng, 800, 300, "", fontSize: 40, transparent: false, rotate90: false);
            return 0;
        }, "OcrSmokePictures");

        // 2. Image -> TXT checks.
        var normalJob = await Do(queue, normalPng, new ConvertTo("txt"));
        bool normalOk = normalJob.State == JobState.Succeeded
            && ReadNoBomUtf8(normalJob.OutputPath!, out string normalText)
            && normalText.Contains("Circularity", StringComparison.OrdinalIgnoreCase)
            && normalText.Contains("printed", StringComparison.OrdinalIgnoreCase);
        check("ocr: image -> txt (normal, UTF-8 no BOM)", normalOk, normalJob.State == JobState.Succeeded ? File.ReadAllText(normalJob.OutputPath!).Trim() : Name(normalJob));

        var sidewaysJob = await Do(queue, sidewaysPng, new ConvertTo("txt"));
        bool sidewaysOk = sidewaysJob.State == JobState.Succeeded
            && File.ReadAllText(sidewaysJob.OutputPath!).Contains("Sideways", StringComparison.OrdinalIgnoreCase)
            && File.ReadAllText(sidewaysJob.OutputPath!).Contains("heading", StringComparison.OrdinalIgnoreCase);
        check("ocr: image -> txt (sideways 90°)", sidewaysOk, sidewaysJob.State == JobState.Succeeded ? File.ReadAllText(sidewaysJob.OutputPath!).Trim() : Name(sidewaysJob));

        var smallJob = await Do(queue, smallPng, new ConvertTo("txt"));
        bool smallOk = smallJob.State == JobState.Succeeded
            && File.ReadAllText(smallJob.OutputPath!).Contains("Small", StringComparison.OrdinalIgnoreCase)
            && File.ReadAllText(smallJob.OutputPath!).Contains("label", StringComparison.OrdinalIgnoreCase);
        check("ocr: image -> txt (small, upscaled)", smallOk, smallJob.State == JobState.Succeeded ? File.ReadAllText(smallJob.OutputPath!).Trim() : Name(smallJob));

        var transJob = await Do(queue, transparentPng, new ConvertTo("txt"));
        bool transOk = transJob.State == JobState.Succeeded
            && File.ReadAllText(transJob.OutputPath!).Contains("Transparent", StringComparison.OrdinalIgnoreCase)
            && File.ReadAllText(transJob.OutputPath!).Contains("phrase", StringComparison.OrdinalIgnoreCase);
        check("ocr: image -> txt (transparent background)", transOk, transJob.State == JobState.Succeeded ? File.ReadAllText(transJob.OutputPath!).Trim() : Name(transJob));

        var unicodeJob = await Do(queue, unicodePng, new ConvertTo("txt"));
        bool unicodeOk = unicodeJob.State == JobState.Succeeded
            && File.ReadAllText(unicodeJob.OutputPath!).Contains("Accented", StringComparison.OrdinalIgnoreCase)
            && File.ReadAllText(unicodeJob.OutputPath!).Contains("works", StringComparison.OrdinalIgnoreCase);
        check("ocr: image -> txt (accents + Japanese path)", unicodeOk, unicodeJob.State == JobState.Succeeded ? File.ReadAllText(unicodeJob.OutputPath!).Trim() : Name(unicodeJob));

        var blankJob = await Do(queue, blankPng, new ConvertTo("txt"));
        check("ocr: blank picture fails with message",
            blankJob.State == JobState.Failed
            && blankJob.Error == "No text was found in this picture."
            && !File.Exists(Path.Combine(ocrDir, "blank.txt")),
            $"{blankJob.State}: {blankJob.Error}");

        if (!Qpdf.IsAvailable)
        {
            Console.WriteLine("skip OCR searchable PDF checks (qpdf not available)");
            return;
        }

        // 3. 3-page scanned PDF (images only) -> searchable PDF.
        string scan3Pdf = Path.Combine(ocrDir, "scan3.pdf");
        string[] pageWords = { "Albatross", "Bumblebee", "Chameleon" };
        await BuildScannedPdfAsync(scan3Pdf, pageWords.Select(w => $"Page marker word {w}").ToArray(), ocrDir);

        var scan3Job = await Do(queue, scan3Pdf, new MakeSearchable());
        bool scan3Ok = false;
        string scan3Detail = Name(scan3Job);
        if (scan3Job.State == JobState.Succeeded && Path.GetFileName(scan3Job.OutputPath) == "scan3 (searchable).pdf")
        {
            var (aligned, detail) = VerifySearchablePdf(scan3Pdf, scan3Job.OutputPath!, pageWords);
            scan3Ok = aligned;
            scan3Detail = detail;
        }
        check("ocr: 3-page scan -> searchable (words, positions, pixels)", scan3Ok, scan3Detail);

        // 4. Scanned PDF with /Rotate 90, 180 and 270 pages -> searchable PDF.
        foreach (int rot in new[] { 90, 180, 270 })
        {
            string rotBase = Path.Combine(ocrDir, $"rot{rot}-base.pdf");
            string rotPdf = Path.Combine(ocrDir, $"rot{rot}.pdf");
            string markerWord = rot switch { 90 => "Dragonfly", 180 => "Kingfisher", _ => "Nightingale" };
            await BuildScannedPdfAsync(rotBase, new[] { $"Rotated page marker {markerWord}" }, ocrDir, preRotateDegrees: (360 - rot) % 360);
            var rotResult = await Qpdf.RunAsync(new[] { rotBase, $"--rotate=+{rot}:1", rotPdf }, CancellationToken.None, TimeSpan.FromSeconds(30));
            if (rotResult.Succeeded && File.Exists(rotPdf))
            {
                var rotJob = await Do(queue, rotPdf, new MakeSearchable());
                bool rotOk = false;
                string rotDetail = Name(rotJob);
                if (rotJob.State == JobState.Succeeded)
                {
                    var (aligned, detail) = VerifySearchablePdf(rotPdf, rotJob.OutputPath!, new[] { markerWord });
                    rotOk = aligned;
                    rotDetail = detail;
                }
                check($"ocr: /Rotate {rot} scan -> searchable (position + pixels)", rotOk, rotDetail);
            }
            else
            {
                check($"ocr: /Rotate {rot} scan -> searchable (position + pixels)", false, "couldn't prepare rotated test PDF");
            }
        }

        // 5. Scanned PDF with CropBox offset inside larger MediaBox -> searchable PDF.
        string cropPdf = Path.Combine(ocrDir, "cropped.pdf");
        await BuildCroppedScanPdfAsync(cropPdf, "Cropped margin word Elephant", ocrDir);
        var cropJob = await Do(queue, cropPdf, new MakeSearchable());
        bool cropOk = false;
        string cropDetail = Name(cropJob);
        if (cropJob.State == JobState.Succeeded)
        {
            var (aligned, detail) = VerifySearchablePdf(cropPdf, cropJob.OutputPath!, new[] { "Elephant" });
            cropOk = aligned;
            cropDetail = detail;
        }
        check("ocr: CropBox offset scan -> searchable (position + pixels)", cropOk, cropDetail);

        // 6. Mixed PDF (page 1 text, page 2 scanned) -> TXT in page order and -> searchable without doubling text.
        string mixedPdf = Path.Combine(ocrDir, "mixed.pdf");
        await BuildMixedPdfAsync(mixedPdf, "FirstPageNativeText", "SecondPageScannedFlamingo", ocrDir);

        var mixedTxtJob = await Do(queue, mixedPdf, new ConvertTo("txt"));
        bool mixedTxtOk = false;
        string mixedTxtDetail = Name(mixedTxtJob);
        if (mixedTxtJob.State == JobState.Succeeded)
        {
            string txt = File.ReadAllText(mixedTxtJob.OutputPath!);
            int i1 = txt.IndexOf("FirstPageNativeText", StringComparison.OrdinalIgnoreCase);
            int i2 = txt.IndexOf("Flamingo", StringComparison.OrdinalIgnoreCase);
            mixedTxtOk = i1 >= 0 && i2 > i1;
            mixedTxtDetail = $"idx1={i1}, idx2={i2}";
        }
        check("ocr: mixed PDF -> txt keeps page order", mixedTxtOk, mixedTxtDetail);

        var mixedSearchJob = await Do(queue, mixedPdf, new MakeSearchable());
        bool mixedSearchOk = false;
        string mixedSearchDetail = Name(mixedSearchJob);
        if (mixedSearchJob.State == JobState.Succeeded)
        {
            using var orig = PdfPigDocument.Open(mixedPdf);
            using var result = PdfPigDocument.Open(mixedSearchJob.OutputPath!);
            int origP1Words = orig.GetPage(1).GetWords().Count();
            int newP1Words = result.GetPage(1).GetWords().Count();
            string p2Text = result.GetPage(2).Text;
            mixedSearchOk = result.NumberOfPages == 2
                && newP1Words == origP1Words
                && p2Text.Contains("Flamingo", StringComparison.OrdinalIgnoreCase);
            mixedSearchDetail = $"p1 words {origP1Words}->{newP1Words}, p2='{p2Text.Trim()}'";
        }
        check("ocr: mixed PDF -> searchable skips text page without doubling", mixedSearchOk, mixedSearchDetail);

        // 7. All-text PDF refuses MakeSearchable politely.
        string allTextPdf = Path.Combine(ocrDir, "alltext.pdf");
        BuildAllTextPdf(allTextPdf, "This PDF already contains real selectable text.");
        var allTextJob = await Do(queue, allTextPdf, new MakeSearchable());
        check("ocr: all-text PDF refuses searchable politely",
            allTextJob.State == JobState.Failed
            && allTextJob.Error == "This PDF already has text you can select."
            && !File.Exists(Path.Combine(ocrDir, "alltext (searchable).pdf")),
            $"{allTextJob.State}: {allTextJob.Error}");

        // 8. Scanned PDF -> TXT without Tesseract gives the helpful Settings message.
        var noOcrTxtJob = await Do(noOcrQueue, scan3Pdf, new ConvertTo("txt"));
        check("ocr: scanned PDF -> txt without Tesseract fails with guidance",
            noOcrTxtJob.State == JobState.Failed
            && noOcrTxtJob.Error == "This PDF is a scan, so there's no text to copy. Text recognition can read it: see Settings > Features > Extras."
            && !File.Exists(Path.Combine(ocrDir, "scan3.txt")),
            $"{noOcrTxtJob.State}: {noOcrTxtJob.Error}");

        // 9. Cancel mid-job kills our tesseract processes and leaves no output file behind.
        string cancelPdf = Path.Combine(ocrDir, "cancel-scan.pdf");
        await BuildScannedPdfAsync(cancelPdf, Enumerable.Range(1, 6).Select(i => $"Cancel test page number {i} Giraffe").ToArray(), ocrDir);
        var startedPids = new ConcurrentBag<int>();
        var startedSignal = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelOcr = new OcrConverter(enabled: true, chosenPath: install.ExePath, languages: new[] { "eng" })
        {
            OnProcessStarted = pid =>
            {
                startedPids.Add(pid);
                startedSignal.TrySetResult(pid);
            },
        };
        using var cancelQueue = new ConversionQueue(new IConverter[] { cancelOcr });
        var cancelDone = new TaskCompletionSource<ConversionBatch>();
        cancelQueue.BatchFinished += b => cancelDone.TrySetResult(b);
        cancelQueue.Enqueue(new[] { cancelPdf }, new MakeSearchable());
        await startedSignal.Task.WaitAsync(TimeSpan.FromSeconds(15));
        cancelQueue.CancelAll();
        var cancelBatch = await cancelDone.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var cancelJob = cancelBatch.Jobs[0];
        await Task.Delay(300);
        bool anyAlive = startedPids.Distinct().Any(IsProcessAlive);
        bool leftovers = Directory.GetFiles(ocrDir, "cancel-scan*searchable*.pdf").Length > 0;
        check("ocr: cancel mid-job kills our tesseract and leaves no output",
            cancelJob.State == JobState.Cancelled && !anyAlive && !leftovers,
            $"state={cancelJob.State}, pids={startedPids.Distinct().Count()}, anyAlive={anyAlive}, leftovers={leftovers}");

        // 10. 10-page realistic multi-line scan benchmark + verification.
        string scan10Pdf = Path.Combine(ocrDir, "scan10.pdf");
        string[] tenWords = { "Apricot", "Blueberry", "Cranberry", "Datepalm", "Elderberry", "Figtree", "Grapefruit", "Hazelnut", "Jackfruit", "Kumquat" };
        const string BodyBlock =
            "Circularity runs text recognition locally on your computer with Tesseract.\n" +
            "Every scanned page is rendered at three hundred dots per inch and processed\n" +
            "in parallel so multi-page documents finish quickly while keeping memory low.\n" +
            "Original page pictures stay completely untouched while invisible selectable\n" +
            "text is overlaid cleanly over each word on the page for searching and copying.\n" +
            "Pages that already have selectable text are skipped so nothing is doubled.";
        await BuildScannedPdfAsync(
            scan10Pdf,
            tenWords.Select((w, idx) => $"Page {idx + 1} specimen {w}\n\n{BodyBlock}\n\n{BodyBlock}").ToArray(),
            ocrDir);
        var sw = Stopwatch.StartNew();
        var scan10Job = await Do(queue, scan10Pdf, new MakeSearchable());
        sw.Stop();
        bool scan10Ok = false;
        string scan10Detail = Name(scan10Job);
        if (scan10Job.State == JobState.Succeeded)
        {
            using var doc = PdfPigDocument.Open(scan10Job.OutputPath!);
            int hits = 0;
            for (int i = 0; i < tenWords.Length && i < doc.NumberOfPages; i++)
            {
                if (doc.GetPage(i + 1).Text.Contains(tenWords[i], StringComparison.OrdinalIgnoreCase))
                    hits++;
            }
            scan10Ok = doc.NumberOfPages == 10 && hits == 10;
            scan10Detail = $"{hits}/10 pages in {sw.Elapsed.TotalSeconds:F2} s ({sw.Elapsed.TotalSeconds / 10.0:F2} s/page)";
        }
        check("ocr: 10-page scan -> searchable (timing)", scan10Ok, scan10Detail);
    }

    /// <summary>
    /// Verifies that every page has the expected word via PdfPig, that the word's bounding box in
    /// visual page coordinates matches the rendered image's dark-ink box within a few points, and
    /// that the rendered page pictures before and after making searchable are virtually identical.
    /// </summary>
    private static (bool Ok, string Detail) VerifySearchablePdf(string originalPdf, string searchablePdf, string[] expectedWords)
    {
        using var origPdfium = PdfiumDocument.Open(originalPdf);
        using var newPdfium = PdfiumDocument.Open(searchablePdf);
        if (origPdfium.PageCount != expectedWords.Length || newPdfium.PageCount != expectedWords.Length)
            return (false, $"page count {origPdfium.PageCount} -> {newPdfium.PageCount}");

        using var pig = PdfPigDocument.Open(searchablePdf);
        double maxPosError = 0;
        double maxPixelDiff = 0;

        for (int i = 0; i < expectedWords.Length; i++)
        {
            var origImg = origPdfium.RenderPage(i, 1.0, 2000);
            var newImg = newPdfium.RenderPage(i, 1.0, 2000);
            double diff = MeanPixelDiff(origImg, newImg);
            maxPixelDiff = Math.Max(maxPixelDiff, diff);
            if (diff > 1.0)
                return (false, $"page {i + 1} image shifted/changed (mean diff {diff:F2})");

            var page = pig.GetPage(i + 1);
            var word = page.GetWords().FirstOrDefault(w => w.Text.Contains(expectedWords[i], StringComparison.OrdinalIgnoreCase));
            if (word == null)
                return (false, $"page {i + 1} missing '{expectedWords[i]}' (got '{page.Text.Trim()}')");

            // Compute visual bounding box of all dark ink on the rendered page in visual PDF points
            // (origin at visual bottom-left, width = page.Width, height = page.Height).
            var inkBox = FindInkBoundsVisualPoints(origImg, page.Width, page.Height);
            if (inkBox == null)
                return (false, $"page {i + 1} rendered image had no ink");

            // PdfPig already maps word coordinates into [0..page.Width, 0..page.Height] visual
            // coordinates (accounting for both CropBox origin and page /Rotate).
            var wordVis = word.BoundingBox;

            // Check that the word's bounding box sits inside (or within 12 pt of) the rendered text ink line.
            double errLeft = Math.Max(0, inkBox.Value.Left - wordVis.Left);
            double errRight = Math.Max(0, wordVis.Right - inkBox.Value.Right);
            double errBottom = Math.Max(0, inkBox.Value.Bottom - wordVis.Bottom);
            double errTop = Math.Max(0, wordVis.Top - inkBox.Value.Top);
            double verticalCenterDiff = Math.Abs(((wordVis.Bottom + wordVis.Top) / 2.0) - ((inkBox.Value.Bottom + inkBox.Value.Top) / 2.0));
            double err = Math.Max(Math.Max(errLeft, errRight), Math.Max(Math.Max(errBottom, errTop), verticalCenterDiff));
            maxPosError = Math.Max(maxPosError, err);
            if (err > 12.0)
            {
                return (false,
                    $"page {i + 1} '{expectedWords[i]}' misaligned by {err:F1} pt: word=({wordVis.Left:F1},{wordVis.Bottom:F1},{wordVis.Right:F1},{wordVis.Top:F1}) vs ink=({inkBox.Value.Left:F1},{inkBox.Value.Bottom:F1},{inkBox.Value.Right:F1},{inkBox.Value.Top:F1})");
            }
        }

        return (true, $"{expectedWords.Length}p, max pos err {maxPosError:F1} pt, max pixel diff {maxPixelDiff:F2}");
    }

    private static PdfRectangle? FindInkBoundsVisualPoints(BitmapSource img, double pageWidthPt, double pageHeightPt)
    {
        var gray = new FormatConvertedBitmap(img, PixelFormats.Gray8, null, 0);
        int w = gray.PixelWidth;
        int h = gray.PixelHeight;
        var pixels = new byte[w * h];
        gray.CopyPixels(pixels, w, 0);

        int minX = w, maxX = -1, minY = h, maxY = -1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                if (pixels[row + x] < 160)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }
        if (maxX < minX)
            return null;

        double left = minX * pageWidthPt / w;
        double right = (maxX + 1) * pageWidthPt / w;
        // Image y=0 is top; PDF visual y=0 is bottom.
        double top = (h - minY) * pageHeightPt / h;
        double bottom = (h - (maxY + 1)) * pageHeightPt / h;
        return new PdfRectangle(left, bottom, right, top);
    }

    private static double MeanPixelDiff(BitmapSource a, BitmapSource b)
    {
        if (a.PixelWidth != b.PixelWidth || a.PixelHeight != b.PixelHeight)
            return 255;
        static byte[] Grab(BitmapSource s)
        {
            var bgr = new FormatConvertedBitmap(s, PixelFormats.Bgr32, null, 0);
            var bytes = new byte[bgr.PixelWidth * bgr.PixelHeight * 4];
            bgr.CopyPixels(bytes, bgr.PixelWidth * 4, 0);
            return bytes;
        }
        byte[] pa = Grab(a), pb = Grab(b);
        long total = 0;
        for (int i = 0; i < pa.Length; i++)
        {
            if (i % 4 != 3)
                total += Math.Abs(pa[i] - pb[i]);
        }
        return total / (pa.Length * 0.75);
    }

    private static void WriteTextPng(string path, int width, int height, string text, double fontSize, bool transparent, bool rotate90)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (!transparent)
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));

            if (!string.IsNullOrEmpty(text))
            {
                var ft = new FormattedText(
                    text,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Arial"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                    fontSize,
                    Brushes.Black,
                    1.0);
                double x = Math.Max(24, (width - ft.Width) / 2);
                double y = Math.Max(24, (height - ft.Height) / 2);
                dc.DrawText(ft, new Point(x, y));
            }
        }

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        BitmapSource output = rotate90 ? new TransformedBitmap(rtb, new RotateTransform(90)) : rtb;

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(output));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static async Task BuildScannedPdfAsync(string pdfPath, string[] lines, string scratchDir, int preRotateDegrees = 0)
    {
        var pngPaths = new string[lines.Length];
        await Sta.Run(() =>
        {
            for (int i = 0; i < lines.Length; i++)
            {
                string png = Path.Combine(scratchDir, $"scan-{Guid.NewGuid():N}.png");
                // Draw text offset in upper-left/mid area so position verification is non-trivial.
                WriteScanPagePng(png, lines[i], preRotateDegrees);
                pngPaths[i] = png;
            }
            return 0;
        }, "OcrBuildScan");

        try
        {
            var builder = new PdfDocumentBuilder();
            foreach (string png in pngPaths)
            {
                double w = 612, h = 792;
                var page = builder.AddPage(w, h);
                page.AddPng(File.ReadAllBytes(png), new PdfRectangle(0, 0, w, h));
            }
            File.WriteAllBytes(pdfPath, builder.Build());
        }
        finally
        {
            foreach (string png in pngPaths)
            {
                if (File.Exists(png))
                    File.Delete(png);
            }
        }
    }

    private static void WriteScanPagePng(string path, string text, int preRotateDegrees)
    {
        // Portrait US Letter at 150 dpi (1275 × 1650). Drawing at preRotateDegrees (e.g. 270° before
        // PDF /Rotate 90) ensures the page appears upright after the PDF viewer applies /Rotate.
        int w = 1275, h = 1650;
        // RenderTargetBitmap maps DIPs to pixels by 150/96; work in DIPs matching the bitmap bounds.
        double dipW = w * 96.0 / 150.0, dipH = h * 96.0 / 150.0;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, dipW, dipH));
            if (preRotateDegrees == 270)
            {
                dc.PushTransform(new TranslateTransform(0, dipH));
                dc.PushTransform(new RotateTransform(-90));
            }
            else if (preRotateDegrees == 180)
            {
                dc.PushTransform(new TranslateTransform(dipW, dipH));
                dc.PushTransform(new RotateTransform(180));
            }
            else if (preRotateDegrees == 90)
            {
                dc.PushTransform(new TranslateTransform(dipW, 0));
                dc.PushTransform(new RotateTransform(90));
            }
            var ft = new FormattedText(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Arial"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                text.Contains('\n') ? 16 : 32,
                Brushes.Black,
                1.0);
            // Place well off-centre (near upper-left) so any flip or offset bug is caught immediately.
            dc.DrawText(ft, new Point(80, 120));
            if (preRotateDegrees != 0)
            {
                dc.Pop();
                dc.Pop();
            }
        }
        var rtb = new RenderTargetBitmap(w, h, 150, 150, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>Builds a 1-page scan PDF with MediaBox [0 0 800 1000] and CropBox [100 50 712 842], image inside the CropBox.</summary>
    private static async Task BuildCroppedScanPdfAsync(string pdfPath, string text, string scratchDir)
    {
        string png = Path.Combine(scratchDir, $"crop-{Guid.NewGuid():N}.png");
        string rawPdf = Path.Combine(scratchDir, $"crop-raw-{Guid.NewGuid():N}.pdf");
        string patchJson = Path.Combine(scratchDir, $"crop-patch-{Guid.NewGuid():N}.json");
        await Sta.Run(() =>
        {
            WriteScanPagePng(png, text, preRotateDegrees: 0);
            return 0;
        }, "OcrBuildCrop");

        try
        {
            var builder = new PdfDocumentBuilder();
            var page = builder.AddPage(800, 1000);
            page.AddPng(File.ReadAllBytes(png), new PdfRectangle(100, 50, 712, 842));
            File.WriteAllBytes(rawPdf, builder.Build());

            // Add /CropBox [100 50 712 842] via qpdf JSON update.
            var pagesRes = await Qpdf.RunAsync(new[] { rawPdf, "--json", "--json-key=pages" }, CancellationToken.None, TimeSpan.FromSeconds(30));
            string objRef = JsonNode.Parse(pagesRes.StandardOutput)!["pages"]![0]!["object"]!.GetValue<string>();
            var objRes = await Qpdf.RunAsync(new[] { rawPdf, "--json", "--json-key=qpdf", $"--json-object={objRef}" }, CancellationToken.None, TimeSpan.FromSeconds(30));
            var qpdfArr = JsonNode.Parse(objRes.StandardOutput)!["qpdf"]!.AsArray();
            qpdfArr[1]![$"obj:{objRef}"]!["value"]!.AsObject()["/CropBox"] = new JsonArray(100, 50, 712, 842);
            File.WriteAllText(patchJson, new JsonObject { ["qpdf"] = qpdfArr.DeepClone() }.ToJsonString(), new UTF8Encoding(false));
            await Qpdf.RunAsync(new[] { rawPdf, $"--update-from-json={patchJson}", pdfPath }, CancellationToken.None, TimeSpan.FromSeconds(30));
        }
        finally
        {
            foreach (string f in new[] { png, rawPdf, patchJson })
            {
                if (File.Exists(f))
                    File.Delete(f);
            }
        }
    }

    private static async Task BuildMixedPdfAsync(string pdfPath, string textPageContent, string scanPageContent, string scratchDir)
    {
        string png = Path.Combine(scratchDir, $"mix-{Guid.NewGuid():N}.png");
        await Sta.Run(() =>
        {
            WriteScanPagePng(png, scanPageContent, preRotateDegrees: 0);
            return 0;
        }, "OcrBuildMixed");

        try
        {
            var builder = new PdfDocumentBuilder();
            var font = builder.AddStandard14Font(Standard14Font.Helvetica);
            var p1 = builder.AddPage(612, 792);
            p1.AddText(textPageContent, 18, new PdfPoint(72, 700), font);

            var p2 = builder.AddPage(612, 792);
            p2.AddPng(File.ReadAllBytes(png), new PdfRectangle(0, 0, 612, 792));
            File.WriteAllBytes(pdfPath, builder.Build());
        }
        finally
        {
            if (File.Exists(png))
                File.Delete(png);
        }
    }

    private static void BuildAllTextPdf(string pdfPath, string text)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var p = builder.AddPage(612, 792);
        p.AddText(text, 16, new PdfPoint(72, 700), font);
        File.WriteAllBytes(pdfPath, builder.Build());
    }

    private static bool ReadNoBomUtf8(string path, out string text)
    {
        byte[] bytes = File.ReadAllBytes(path);
        bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        text = Encoding.UTF8.GetString(bytes);
        return !hasBom;
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
