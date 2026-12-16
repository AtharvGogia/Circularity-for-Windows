using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Circularity;
using Circularity.Engine;

namespace EngineSmokeTest;

/// <summary>
/// Generates small sample files with FFmpeg, pushes every supported conversion through the real
/// ConversionQueue, and checks the results. Exit code 0 means everything passed.
///
///   dotnet run --project src/EngineSmokeTest
///   dotnet run --project src/EngineSmokeTest -- --render-previews &lt;folder&gt;   (PNGs of the UI)
///   dotnet run --project src/EngineSmokeTest -- --render-designs &lt;folder&gt;    (experimental wheel PNGs)
///   dotnet run --project src/EngineSmokeTest -c Release -- --bench-wheel   (wheel timings)
///   dotnet run --project src/EngineSmokeTest -c Release -- --fps-test [--software] [--style &lt;name&gt;]
/// </summary>
internal static class Program
{
    private static readonly List<(string Name, bool Passed, string Detail)> Results = new();

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--render-previews")
            return Previews.Render(args[1]);
        if (args.Length == 2 && args[0] == "--render-designs")
            return DesignPreviews.Render(args[1]);
        if (args.Length == 1 && args[0] == "--bench-wheel")
            return WheelBench.Run();
        if (args.Length > 0 && args[0] == "--fps-test")
            return WheelFpsTest.Run(args[1..]);
        if (args.Length == 1 && args[0] == "--drag-test")
            return DragTest.Run();
        if (args.Length == 1 && args[0] == "--startup-test")
            return StartupTest.Run();
        if (args.Length == 1 && args[0] == "--interaction-test")
            return InteractionTest.Run();
        if (args.Length == 2 && args[0] == "--render-readme-media")
            return ReadmeMedia.Render(args[1]);
        if (args.Length == 1 && args[0] == "--notification-test")
            return NotificationTest.Run();
        if (args.Length >= 1 && args[0] == "--crash-test")
            return CrashTest.Run(args.Length > 1 ? args[1] : null);
        if (args.Length >= 1 && args[0] == "--update-test")
            return await UpdateTest.Run(args.Length > 1 ? args[1] : null);
        if (args.Length == 2 && args[0] == "--write-icon")
        {
            AppIcon.WriteIco(args[1], new Settings().Accent);
            Console.WriteLine($"Icon written to {args[1]}");
            return 0;
        }

        // Built with --artifacts-path, the tests run from outside the repository, where the app wouldn't
        // find the downloaded qpdf. They're started from the repository's folder, so point at it.
        string devQpdf = Path.GetFullPath(Path.Combine("build", "qpdf", "out", "qpdf.exe"));
        if (Qpdf.Locate() == null && File.Exists(devQpdf))
            Environment.SetEnvironmentVariable("QPDF_PATH", devQpdf);

        var ffmpeg = new FfmpegConverter();
        if (ffmpeg.FfmpegPath == null)
        {
            Console.WriteLine("FFmpeg not found; install it or set FFMPEG_PATH.");
            return 2;
        }
        Console.WriteLine($"FFmpeg: {ffmpeg.FfmpegPath} (H.264 via {(ffmpeg.UsesWindowsH264 ? "Windows Media Foundation" : "x264")})");

        string dir = Path.Combine(Path.GetTempPath(), "CircularitySmoke-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            string video = Path.Combine(dir, "clip.mkv");
            string longVideo = Path.Combine(dir, "long.mkv");
            string audio = Path.Combine(dir, "tone.wav");
            string image = Path.Combine(dir, "pic.png");
            string photo = Path.Combine(dir, "photo.png");
            string unknown = Path.Combine(dir, "notes.xyz");

            // Sample files use encoders both the full development FFmpeg and the slim shipped one have.
            // 2 s of test pattern with an odd width (to exercise the even-size filter) plus a tone.
            Ffmpeg(ffmpeg.FfmpegPath, "-f", "lavfi", "-i", "testsrc=size=321x240:rate=25:duration=2",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=2", "-shortest", "-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "8", "-c:a", "pcm_s16le", video);
            // Long enough that the VP9 encode is still running when we cancel it.
            Ffmpeg(ffmpeg.FfmpegPath, "-f", "lavfi", "-i", "testsrc=size=640x360:rate=30:duration=60", "-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "8", longVideo);
            Ffmpeg(ffmpeg.FfmpegPath, "-f", "lavfi", "-i", "sine=frequency=440:duration=2", audio);
            Ffmpeg(ffmpeg.FfmpegPath, "-f", "lavfi", "-i", "testsrc=size=200x150", "-frames:v", "1", image);
            // A 12-megapixel frame with film-grain noise, which compresses like a real photo (badly).
            Ffmpeg(ffmpeg.FfmpegPath, "-f", "lavfi", "-i", "testsrc2=size=4000x3000", "-vf", "noise=alls=25:allf=t", "-frames:v", "1", photo);
            File.WriteAllText(unknown, "a format nothing understands");

            using var webPdf = new WebPdfConverter();
            var office = new OfficeConverter();
            var libreOffice = new LibreOfficeConverter();
            var slides = new SlidesConverter(new IConverter[] { office, libreOffice });
            var protect = new PdfProtectConverter(new IConverter[] { webPdf, office, libreOffice });
            var pages = new PdfPagesConverter();
            var ocr = new OcrConverter();
            using var queue = new ConversionQueue(new IConverter[] { new ImageConverter(ffmpeg), ffmpeg, new PdfConverter(ocr), webPdf, office, libreOffice, slides, protect, pages, ocr });

            // 1. Every supported conversion succeeds and produces a file FFmpeg can read back.
            var cases = new (string Input, string[] Targets)[]
            {
                (video, new[] { "mp4", "webm", "mov", "gif", "mp3" }),
                (audio, new[] { "mp3", "wav", "flac", "ogg", "m4a" }),
                (image, new[] { "jpg", "webp", "bmp", "gif", "tiff" }),
            };
            foreach (var (input, targets) in cases)
            {
                foreach (string target in targets)
                {
                    var batch = await Run(queue, new[] { input }, new ConvertTo(target));
                    var job = batch.Jobs[0];
                    string name = $"{Path.GetFileName(input)} -> {target}";
                    if (job.State != JobState.Succeeded)
                        Check(name, false, $"{job.State}: {job.Error}");
                    else
                        Check(name, IsReadable(ffmpeg.FfmpegPath, job.OutputPath!), Path.GetFileName(job.OutputPath)!);
                }
            }

            // 2. Converting again never overwrites: the second copy gets a " (1)" name.
            {
                var batch = await Run(queue, new[] { audio }, new ConvertTo("mp3"));
                string? output = batch.Jobs[0].OutputPath;
                Check("second conversion gets a new name", Path.GetFileName(output) == "tone (1).mp3", Path.GetFileName(output) ?? "none");
            }

            // 3. Unsupported conversions fail cleanly with a readable message and leave no file behind.
            {
                var batch = await Run(queue, new[] { unknown }, new ConvertTo("pdf"));
                var job = batch.Jobs[0];
                Check("unsupported conversion fails cleanly",
                    job.State == JobState.Failed && job.Error!.Contains("isn't supported") && !File.Exists(Path.Combine(dir, "notes.pdf")),
                    job.Error ?? "");
            }

            // 4. Documents.
            await DocumentChecks(queue, dir, image);
            await LibreOfficeChecks(dir);
            await OcrSmokeTests.Run(dir, Check);
            await SlidesChecks(dir);
            await AppleFormatChecks(queue, ffmpeg.FfmpegPath, dir);
            await CompressAndTrimChecks(queue, ffmpeg, dir, longVideo, audio, photo);
            await SvgChecks(queue, dir);
            await OutputFolderChecks(queue, dir, image);
            await HeicAvifOutputChecks(queue, ffmpeg, dir, photo);
            await ResizeBackgroundChecks(queue, dir);
            await WatchedFolderChecks(queue, dir, image);

            // The default colour moved from orange to violet in 0.5.1: settings still on the old default
            // move with it, but an orange someone picked (or any other colour) stays.
            Check("settings left on the old orange default become violet",
                Settings.FromJson("{\"AccentColor\":\"#FF8A1E\"}").AccentColor == Settings.DefaultAccent, Settings.FromJson("{\"AccentColor\":\"#FF8A1E\"}").AccentColor);
            Check("a picked orange, or another colour, is kept",
                Settings.FromJson("{\"AccentColor\":\"#FF8A1E\",\"AccentChosen\":true}").AccentColor == "#FF8A1E" && Settings.FromJson("{\"AccentColor\":\"#22C55E\"}").AccentColor == "#22C55E", "");
            Check("new settings start violet", new Settings().AccentColor == "#8B5CF6", new Settings().AccentColor);

            // The updater reads release tags with three or four numbers, and orders them properly.
            Version Tag(string tag) => UpdateChecker.TryParseVersion(tag, out var v) ? v : new Version(0, 0, 0, 0);
            Check("updater: v0.3.3.1 is newer than v0.3.3, v0.3.3 equals 0.3.3.0, v0.3.4 is newer still",
                Tag("v0.3.3.1") > Tag("v0.3.3") && Tag("v0.3.3") == new Version(0, 3, 3, 0) && Tag("v0.3.4") > Tag("v0.3.3.1") && Tag("0.3.3.1.5") == new Version(0, 0, 0, 0),
                $"{Tag("v0.3.3.1")}, {Tag("v0.3.3")}, {Tag("v0.3.4")}");

            await UsagePingTest.Run(Check);

            // 5. A multi-file batch reports once, with every job finished.
            {
                var batch = await Run(queue, new[] { image, image }, new ConvertTo("bmp"));
                Check("batch of two finishes together",
                    batch.Jobs.All(j => j.State == JobState.Succeeded) && batch.Jobs[0].OutputPath != batch.Jobs[1].OutputPath,
                    string.Join(", ", batch.Jobs.Select(j => Path.GetFileName(j.OutputPath))));
            }

            // 6. Resize and crop produce the right pixel sizes and names, for images (200×150) and video (321×240).
            {
                var imageEdits = new (string Name, Operation Operation, int Width, int Height)[]
                {
                    ("image resize fit 100x100", new ResizeTo(new ResizeSpec(ResizeKind.Fit, 100, 100)), 100, 75),
                    ("image resize stretch 100x100", new ResizeTo(new ResizeSpec(ResizeKind.Stretch, 100, 100)), 100, 100),
                    ("image resize fit upscales 400x400", new ResizeTo(new ResizeSpec(ResizeKind.Fit, 400, 400)), 400, 300),
                    ("image crop 50x40", new CropTo(new PixelRect(10, 10, 50, 40)), 50, 40),
                };
                foreach (var (name, operation, width, height) in imageEdits)
                {
                    var job = (await Run(queue, new[] { image }, operation)).Jobs[0];
                    if (job.State != JobState.Succeeded)
                    {
                        Check(name, false, $"{job.State}: {job.Error}");
                        continue;
                    }
                    var size = ImageConverter.ReadSize(job.OutputPath!);
                    Check(name, size == (width, height), $"{size.Width}x{size.Height} -> {Path.GetFileName(job.OutputPath)}");
                }

                var videoEdits = new (string Name, Operation Operation, int Width, int Height)[]
                {
                    // 321×240 fitted into 161×161 is 161×120; H.264 needs even sizes, so 160×120.
                    ("video resize fit 161x161", new ResizeTo(new ResizeSpec(ResizeKind.Fit, 161, 161)), 160, 120),
                    // Odd crop values are rounded down to even ones.
                    ("video crop 101x81", new CropTo(new PixelRect(11, 11, 101, 81)), 100, 80),
                };
                foreach (var (name, operation, width, height) in videoEdits)
                {
                    var job = (await Run(queue, new[] { video }, operation)).Jobs[0];
                    if (job.State != JobState.Succeeded)
                    {
                        Check(name, false, $"{job.State}: {job.Error}");
                        continue;
                    }
                    var size = await ffmpeg.ProbeVideoSizeAsync(job.OutputPath!);
                    Check(name, size == (width, height) && IsReadable(ffmpeg.FfmpegPath, job.OutputPath!),
                        $"{size.Width}x{size.Height} -> {Path.GetFileName(job.OutputPath)}");
                }

                var audioResize = (await Run(queue, new[] { audio }, new ResizeTo(new ResizeSpec(ResizeKind.Fit, 100, 100)))).Jobs[0];
                Check("resizing audio is refused", audioResize.State == JobState.Failed, audioResize.Error ?? "");
            }

            // 7. Compression: lower quality means smaller files, and a size limit is always met.
            {
                long Size(ConversionJob job) => job.OutputPath == null ? -1 : new FileInfo(job.OutputPath).Length;

                var high = (await Run(queue, new[] { photo }, new CompressTo(new CompressSpec(Quality: 90)))).Jobs[0];
                var low = (await Run(queue, new[] { photo }, new CompressTo(new CompressSpec(Quality: 30)))).Jobs[0];
                Check("compress: 30% quality is smaller than 90%",
                    high.State == JobState.Succeeded && low.State == JobState.Succeeded && Size(low) < Size(high),
                    $"{FileSizes.Format(Size(high))} at 90%, {FileSizes.Format(Size(low))} at 30% -> {Path.GetFileName(low.OutputPath)}");

                foreach (long limit in new[] { 300 * FileSizes.KB, 40 * FileSizes.KB })
                {
                    var job = (await Run(queue, new[] { photo }, new CompressTo(new CompressSpec(MaxBytes: limit)))).Jobs[0];
                    bool ok = job.State == JobState.Succeeded && Size(job) <= limit && IsReadable(ffmpeg.FfmpegPath, job.OutputPath!);
                    string detail = job.State == JobState.Succeeded
                        ? $"{FileSizes.Format(Size(job))}, {ImageConverter.ReadSize(job.OutputPath!).Width} px wide"
                        : $"{job.State}: {job.Error}";
                    Check($"compress: fits under {FileSizes.Format(limit)}", ok, detail);
                }

                var transparent = (await Run(queue, new[] { image }, new CompressTo(new CompressSpec(Quality: 80)))).Jobs[0];
                Check("compress: PNG input becomes JPG", transparent.OutputPath?.EndsWith(".jpg") == true, Path.GetFileName(transparent.OutputPath) ?? "none");
            }

            // 8. Progress is reported while FFmpeg runs, and cancelling kills it and removes the partial file.
            {
                double maxProgress = 0;
                queue.JobChanged += job =>
                {
                    if (job.InputPath == longVideo && job.State == JobState.Running)
                        maxProgress = Math.Max(maxProgress, job.Progress);
                };

                var finished = new TaskCompletionSource<ConversionBatch>();
                queue.BatchFinished += b => { if (b.Jobs[0].InputPath == longVideo) finished.TrySetResult(b); };
                var batch = queue.Enqueue(new[] { longVideo }, new ConvertTo("webm"));

                var deadline = DateTime.UtcNow.AddSeconds(30);
                while (maxProgress == 0 && DateTime.UtcNow < deadline)
                    await Task.Delay(100);
                queue.CancelAll();

                var done = await finished.Task.WaitAsync(TimeSpan.FromSeconds(30));
                var job = done.Jobs[0];
                // The partial file can only be deleted once FFmpeg has exited and released it.
                bool leftovers = Directory.GetFiles(dir, "long*.webm").Length > 0;
                Check("progress is reported", maxProgress > 0 && maxProgress < 1, $"{maxProgress:P1} before cancel");
                Check("cancel stops the job and removes the partial file",
                    job.State == JobState.Cancelled && !leftovers,
                    $"state {job.State}, leftovers {leftovers}");
            }
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                Console.WriteLine($"(Couldn't delete {dir})");
            }
        }

        Console.WriteLine();
        foreach (var (name, passed, detail) in Results)
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")}  {name,-42} {detail}");
        int failures = Results.Count(r => !r.Passed);
        Console.WriteLine();
        Console.WriteLine(failures == 0 ? $"All {Results.Count} checks passed." : $"{failures} of {Results.Count} checks failed.");
        return failures == 0 ? 0 : 1;
    }

    private static async Task DocumentChecks(ConversionQueue queue, string dir, string image)
    {
        const string Marker = "Pineapple";
        string markdown = Path.Combine(dir, "notes.md");
        string text = Path.Combine(dir, "readme.txt");
        string html = Path.Combine(dir, "page.html");
        string rtf = Path.Combine(dir, "letter.rtf");
        string csv = Path.Combine(dir, "scores.csv");

        // Three pages: raw HTML page breaks pass straight through Markdown.
        const string PageBreak = "\n\n<div style=\"page-break-after: always\"></div>\n\n";
        File.WriteAllText(markdown, $"# Notes\n\nA list:\n\n- {Marker}\n- Mango\n\n| a | b |\n|---|---|\n| 1 | 2 |" +
            PageBreak + "## Page two\n\nMore text." + PageBreak + "## Page three\n\nThe end.");
        File.WriteAllText(text, $"Plain text with a {Marker} in it.\nSecond line.");
        File.WriteAllText(html, $"<!doctype html><html><body><h1>Hello</h1><p>{Marker}</p></body></html>");
        File.WriteAllText(rtf, $"{{\\rtf1\\ansi{{\\fonttbl{{\\f0 Calibri;}}}}\\f0\\fs24 A letter about a {Marker}.\\par}}");
        File.WriteAllText(csv, "Name,Score\nAda,10\nLinus,9\n");

        async Task<ConversionJob> Convert(string file, string target) => (await Run(queue, new[] { file }, new ConvertTo(target))).Jobs[0];
        string Name(ConversionJob job) => job.State == JobState.Succeeded ? Path.GetFileName(job.OutputPath)! : $"{job.State}: {job.Error}";

        // Markdown → HTML and → PDF (laid out by Edge).
        var mdHtml = await Convert(markdown, "html");
        Check("md -> html", mdHtml.State == JobState.Succeeded && File.ReadAllText(mdHtml.OutputPath!).Contains("<h1"), Name(mdHtml));

        var mdPdf = await Convert(markdown, "pdf");
        bool mdPdfOk = mdPdf.State == JobState.Succeeded && PdfPages(mdPdf.OutputPath!) == 3 && PdfText(mdPdf.OutputPath!).Contains(Marker);
        Check("md -> pdf (3 pages, text kept)", mdPdfOk, mdPdf.State == JobState.Succeeded ? $"{PdfPages(mdPdf.OutputPath!)} pages" : Name(mdPdf));

        var txtPdf = await Convert(text, "pdf");
        Check("txt -> pdf", txtPdf.State == JobState.Succeeded && PdfText(txtPdf.OutputPath!).Contains(Marker), Name(txtPdf));
        var htmlPdf = await Convert(html, "pdf");
        Check("html -> pdf", htmlPdf.State == JobState.Succeeded && PdfText(htmlPdf.OutputPath!).Contains(Marker), Name(htmlPdf));

        // Someone else's page: its script doesn't run, it can't reach a server (one on this PC listens for
        // any attempt), and it can't send the browser to another page before printing.
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        int contacted = 0;
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    Interlocked.Increment(ref contacted);
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or System.Net.Sockets.SocketException)
            {
            }
        });
        string hostile = Path.Combine(dir, "someone's page.html");
        File.WriteAllText(Path.Combine(dir, "elsewhere.html"), "<!doctype html><p>Elsewhere</p>");
        File.WriteAllText(hostile,
            "<!doctype html><html><head><meta http-equiv=\"refresh\" content=\"0; url=elsewhere.html\">" +
            $"<link rel=\"stylesheet\" href=\"http://127.0.0.1:{port}/style.css\"></head><body><p>Kept</p><p id=\"s\"></p>" +
            $"<img src=\"http://127.0.0.1:{port}/pixel.png\"><iframe src=\"http://127.0.0.1:{port}/frame\"></iframe>" +
            "<script>document.getElementById('s').textContent = 'Scripted';</script></body></html>");
        var hostilePdf = await Convert(hostile, "pdf");
        await Task.Delay(300);
        listener.Stop();
        string hostileText = hostilePdf.State == JobState.Succeeded ? PdfText(hostilePdf.OutputPath!) : "";
        Check("html -> pdf: no scripts, no network, stays on the page",
            hostilePdf.State == JobState.Succeeded && hostileText.Contains("Kept") && !hostileText.Contains("Scripted") &&
            !hostileText.Contains("Elsewhere") && Volatile.Read(ref contacted) == 0,
            hostilePdf.State == JobState.Succeeded ? $"server contacted {contacted} time(s); text: {hostileText.Trim()}" : Name(hostilePdf));
        if (!mdPdfOk || txtPdf.State != JobState.Succeeded)
            return; // Everything below needs these PDFs.

        // PDF → images: several pages become a folder, one page a single file.
        var pages = await Convert(mdPdf.OutputPath!, "png");
        string[] pngs = pages.State == JobState.Succeeded && Directory.Exists(pages.OutputPath) ? Directory.GetFiles(pages.OutputPath!, "*.png") : Array.Empty<string>();
        Check("pdf (3 pages) -> folder of 3 png", pngs.Length == 3 && pngs.All(p => ImageConverter.ReadSize(p).Width > 500),
            pages.State == JobState.Succeeded ? $"{Path.GetFileName(pages.OutputPath)}: {string.Join(", ", pngs.Select(Path.GetFileName))}" : Name(pages));

        var single = await Convert(txtPdf.OutputPath!, "jpg");
        Check("pdf (1 page) -> jpg file", single.State == JobState.Succeeded && File.Exists(single.OutputPath) && single.OutputPath!.EndsWith(".jpg"), Name(single));

        // The rendered page really has the text on it (dark pixels on the white page), not a blank sheet.
        if (pngs.Length > 0)
        {
            double ink = InkFraction(pngs.OrderBy(p => p).First());
            Check("rendered page has text on it", ink > 0.001 && ink < 0.5, $"{ink:P2} dark pixels");
        }

        // PDFium is given UTF-8 paths, so names outside plain ASCII must work.
        string unicodeDir = Path.Combine(dir, "Документы 文档");
        Directory.CreateDirectory(unicodeDir);
        string unicodePdf = Path.Combine(unicodeDir, "résumé.pdf");
        File.Copy(txtPdf.OutputPath!, unicodePdf);
        var unicodeJpg = await Convert(unicodePdf, "jpg");
        Check("pdf -> jpg with a non-English path", unicodeJpg.State == JobState.Succeeded && File.Exists(unicodeJpg.OutputPath), Name(unicodeJpg));

        string broken = Path.Combine(dir, "broken.pdf");
        File.WriteAllText(broken, "%PDF-1.7 this is not really a PDF");
        var brokenPng = await Convert(broken, "png");
        Check("damaged pdf fails with a readable message", brokenPng.State == JobState.Failed && brokenPng.Error?.Contains("damaged") == true,
            $"{brokenPng.State}: {brokenPng.Error}");

        var pdfText = await Convert(mdPdf.OutputPath!, "txt");
        Check("pdf -> txt", pdfText.State == JobState.Succeeded && File.ReadAllText(pdfText.OutputPath!).Contains(Marker), Name(pdfText));

        // Images into PDFs.
        var imagePdf = await Convert(image, "pdf");
        Check("image -> pdf (1 page)", imagePdf.State == JobState.Succeeded && PdfPages(imagePdf.OutputPath!) == 1, Name(imagePdf));

        var combined = (await Run(queue, new[] { image }, new CombineIntoPdf(new[] { image, mdPdf.OutputPath!, image }))).Jobs[0];
        Check("combine image + 3-page pdf + image -> 5 pages",
            combined.State == JobState.Succeeded && PdfPages(combined.OutputPath!) == 5,
            combined.State == JobState.Succeeded ? $"{PdfPages(combined.OutputPath!)} pages -> {Path.GetFileName(combined.OutputPath)}" : Name(combined));

        // Office, if installed.
        if (Type.GetTypeFromProgID("Word.Application") != null)
        {
            var rtfPdf = await Convert(rtf, "pdf");
            Check("Word: rtf -> pdf", rtfPdf.State == JobState.Succeeded && PdfText(rtfPdf.OutputPath!).Contains(Marker), Name(rtfPdf));
            var rtfDocx = await Convert(rtf, "docx");
            bool isZip = rtfDocx.State == JobState.Succeeded && File.ReadAllBytes(rtfDocx.OutputPath!).AsSpan(0, 2).SequenceEqual("PK"u8);
            Check("Word: rtf -> docx", isZip, Name(rtfDocx));
            if (isZip)
            {
                var docxPdf = await Convert(rtfDocx.OutputPath!, "pdf");
                Check("Word: docx -> pdf", docxPdf.State == JobState.Succeeded && PdfText(docxPdf.OutputPath!).Contains(Marker), Name(docxPdf));
                var docxTxt = await Convert(rtfDocx.OutputPath!, "txt");
                Check("Word: docx -> txt", docxTxt.State == JobState.Succeeded && File.ReadAllText(docxTxt.OutputPath!).Contains(Marker), Name(docxTxt));
            }
        }
        else
        {
            Console.WriteLine("skip Word checks (Word not installed)");
        }

        if (Type.GetTypeFromProgID("Excel.Application") != null)
        {
            var csvPdf = await Convert(csv, "pdf");
            Check("Excel: csv -> pdf", csvPdf.State == JobState.Succeeded && PdfText(csvPdf.OutputPath!).Contains("Linus"), Name(csvPdf));
        }
        else
        {
            Console.WriteLine("skip Excel checks (Excel not installed)");
        }

        // What the wheel offers for documents, using the same converters as the app.
        string Offer(params string[] names)
        {
            var (label, actions) = Formats.ActionsFor(names, queue.CanHandle);
            return $"{label}: {string.Join(" ", actions.Select(a => a.Label))}";
        }
        if (Type.GetTypeFromProgID("Word.Application") != null)
        {
            string docx = Offer("a.docx");
            Check("wheel offers Word buttons for a .docx", docx.Contains("PDF") && docx.Contains("TXT"), docx);
            string pptx = Offer("a.pptx");
            Check("wheel offers PDF for a .pptx", pptx.Contains("PDF"), pptx);
        }
        string mixed = Offer("a.pdf", "b.pub");
        Check("documents with nothing in common don't blame Office", mixed.StartsWith("No format in common"), mixed);

        await ProtectAndUnlockChecks(queue, dir, image, mdPdf.OutputPath!, txtPdf.OutputPath!, markdown, Marker);
        await PdfPagesChecks(queue, dir);
        WheelButtonChecks();
    }

    /// <summary>
    /// End-to-end qpdf Protect and Unlock checks: encryption, verification, right/wrong passwords,
    /// Unicode/quote passwords, protecting a non-PDF document, locked PDF friendly errors, tricky
    /// file names, and live command-line inspection confirming passwords never appear in argv.
    /// </summary>
    private static async Task ProtectAndUnlockChecks(ConversionQueue queue, string dir, string image, string mdPdf, string txtPdf, string markdown, string marker)
    {
        if (!Qpdf.IsAvailable)
        {
            Check("qpdf is available", false, "qpdf.exe not found; run build\\qpdf\\get-qpdf.ps1");
            return;
        }
        Console.WriteLine($"qpdf: {Qpdf.Version()}");

        string pDir = Path.Combine(dir, "protect");
        Directory.CreateDirectory(pDir);
        async Task<ConversionJob> Do(string file, Operation op) => (await Run(queue, new[] { file }, op)).Jobs[0];
        string Name(ConversionJob job) => job.State == JobState.Succeeded ? Path.GetFileName(job.OutputPath)! : $"{job.State}: {job.Error}";

        // 1. Protect a 3-page PDF, inspecting the live qpdf process command line to confirm the password isn't there.
        const string Password = "SentinelPassword-7f3a9c!";
        string srcPdf = Path.Combine(pDir, "report.pdf");
        File.Copy(mdPdf, srcPdf);
        string? observedCommandLine = null;
        Qpdf.OnProcessStarted = pid =>
        {
            observedCommandLine ??= TryReadProcessCommandLine(pid);
        };
        ConversionJob protectedJob;
        try
        {
            protectedJob = await Do(srcPdf, new ProtectPdf(Password));
        }
        finally
        {
            Qpdf.OnProcessStarted = null;
        }

        bool protectOk = protectedJob.State == JobState.Succeeded
            && Path.GetFileName(protectedJob.OutputPath) == "report (protected).pdf"
            && PdfiumDocument.NeedsPassword(protectedJob.OutputPath!);
        Check("protect: pdf is locked and named (protected)", protectOk, Name(protectedJob));
        Check("protect: password never appears on qpdf command line",
            observedCommandLine != null && observedCommandLine.Contains("@-") && !observedCommandLine.Contains(Password),
            observedCommandLine ?? "(could not read command line)");

        if (protectOk)
        {
            string lockedPdf = protectedJob.OutputPath!;

            // Reopen with right vs wrong password.
            bool rightOpens = false;
            try
            {
                using var doc = PdfiumDocument.Open(lockedPdf, Password);
                rightOpens = doc.PageCount == 3;
            }
            catch (Exception)
            {
            }
            string? wrongError = null;
            try
            {
                using var _ = PdfiumDocument.Open(lockedPdf, "wrong-password");
            }
            catch (InvalidOperationException ex)
            {
                wrongError = ex.Message;
            }
            bool checkRight = await PdfProtectConverter.CheckPasswordAsync(lockedPdf, Password, CancellationToken.None);
            bool checkWrong = await PdfProtectConverter.CheckPasswordAsync(lockedPdf, "wrong-password", CancellationToken.None);
            Check("protect: reopens with right password and rejects wrong one",
                rightOpens && wrongError == "That isn't the right password for this PDF." && checkRight && !checkWrong,
                $"rightOpens={rightOpens}, wrongErr={wrongError}, checkRight={checkRight}, checkWrong={checkWrong}");

            // Wheel offers ONLY Unlock for a locked PDF.
            var lockedButtons = Formats.ActionsFor(new[] { lockedPdf }, queue.CanHandle).Actions.Select(a => a.Id).ToArray();
            Check("wheel offers only Unlock for a locked PDF", lockedButtons.SequenceEqual(new[] { "unlock" }), string.Join(" ", lockedButtons));

            // Locked PDF dropped onto PNG, TXT, or Combine fails with the friendly message.
            var lockedPng = await Do(lockedPdf, new ConvertTo("png"));
            Check("locked pdf -> png fails with friendly message",
                lockedPng.State == JobState.Failed && lockedPng.Error == "This PDF is password-protected. Use Unlock first.",
                $"{lockedPng.State}: {lockedPng.Error}");

            var lockedTxt = await Do(lockedPdf, new ConvertTo("txt"));
            Check("locked pdf -> txt fails with friendly message",
                lockedTxt.State == JobState.Failed && lockedTxt.Error == "This PDF is password-protected. Use Unlock first.",
                $"{lockedTxt.State}: {lockedTxt.Error}");

            var lockedCombine = (await Run(queue, new[] { image }, new CombineIntoPdf(new[] { image, lockedPdf }))).Jobs[0];
            Check("combine with a locked pdf fails with friendly message",
                lockedCombine.State == JobState.Failed && lockedCombine.Error == "This PDF is password-protected. Use Unlock first.",
                $"{lockedCombine.State}: {lockedCombine.Error}");

            // Unlock with wrong password fails cleanly.
            var wrongUnlock = await Do(lockedPdf, new UnlockPdf("nope"));
            Check("unlock: wrong password gives friendly message",
                wrongUnlock.State == JobState.Failed && wrongUnlock.Error == "That isn't the right password for this PDF.",
                $"{wrongUnlock.State}: {wrongUnlock.Error}");

            // Unlock with right password preserves page count and text.
            var rightUnlock = await Do(lockedPdf, new UnlockPdf(Password));
            bool unlockOk = rightUnlock.State == JobState.Succeeded
                && !PdfiumDocument.NeedsPassword(rightUnlock.OutputPath!)
                && PdfPages(rightUnlock.OutputPath!) == 3
                && PdfText(rightUnlock.OutputPath!).Contains(marker);
            Check("unlock: preserves page count and text", unlockOk, Name(rightUnlock));
        }

        // 2. Password with quotes, apostrophes, accents and Japanese.
        const string TrickyPassword = "p@ss \"quote\" 'apos' café 秘密";
        string trickySrc = Path.Combine(pDir, "unicode-pw.pdf");
        File.Copy(txtPdf, trickySrc);
        var trickyProtected = await Do(trickySrc, new ProtectPdf(TrickyPassword));
        bool trickyOk = false;
        if (trickyProtected.State == JobState.Succeeded && PdfiumDocument.NeedsPassword(trickyProtected.OutputPath!))
        {
            var trickyUnlocked = await Do(trickyProtected.OutputPath!, new UnlockPdf(TrickyPassword));
            trickyOk = trickyUnlocked.State == JobState.Succeeded && PdfText(trickyUnlocked.OutputPath!).Contains(marker);
        }
        Check("protect & unlock: quotes, accents and Japanese password", trickyOk, Name(trickyProtected));

        // 3. Protect a non-PDF document (.md) -> becomes a locked PDF, original untouched.
        string mdCopy = Path.Combine(pDir, "draft.md");
        File.Copy(markdown, mdCopy);
        string mdOriginalText = File.ReadAllText(mdCopy);
        var mdProtected = await Do(mdCopy, new ProtectPdf("doc-secret"));
        bool mdProtectOk = false;
        if (mdProtected.State == JobState.Succeeded
            && Path.GetFileName(mdProtected.OutputPath) == "draft (protected).pdf"
            && PdfiumDocument.NeedsPassword(mdProtected.OutputPath!)
            && File.ReadAllText(mdCopy) == mdOriginalText)
        {
            var mdUnlocked = await Do(mdProtected.OutputPath!, new UnlockPdf("doc-secret"));
            mdProtectOk = mdUnlocked.State == JobState.Succeeded
                && PdfPages(mdUnlocked.OutputPath!) == 3
                && PdfText(mdUnlocked.OutputPath!).Contains(marker);
        }
        Check("protect: .md becomes a locked PDF and unlocks cleanly", mdProtectOk, Name(mdProtected));

        // 4. Tricky file name: leading "-", apostrophe, spaces, accents.
        string trickyFile = Path.Combine(pDir, "-O'Brien's résumé draft.pdf");
        File.Copy(txtPdf, trickyFile);
        var trickyNameProtected = await Do(trickyFile, new ProtectPdf("file-pass"));
        bool trickyNameOk = false;
        if (trickyNameProtected.State == JobState.Succeeded && PdfiumDocument.NeedsPassword(trickyNameProtected.OutputPath!))
        {
            var trickyNameUnlocked = await Do(trickyNameProtected.OutputPath!, new UnlockPdf("file-pass"));
            trickyNameOk = trickyNameUnlocked.State == JobState.Succeeded && PdfText(trickyNameUnlocked.OutputPath!).Contains(marker);
        }
        Check("protect & unlock: leading '-', apostrophe, spaces, accents", trickyNameOk, Name(trickyNameProtected));
    }

    /// <summary>
    /// End-to-end PDF Pages checks with real qpdf and PdfPig verification: reorder + rotate + delete,
    /// rotating an already-rotated page, extraction, split per page / every N / single-part, cancel
    /// cleanup, tricky filenames, owner-restricted PDFs, 300-page throughput, off-screen PagesWindow
    /// interaction, and 500-page open latency.
    /// </summary>
    private static async Task PdfPagesChecks(ConversionQueue queue, string dir)
    {
        if (!Qpdf.IsAvailable)
            return;

        string pagesDir = Path.Combine(dir, "pages");
        Directory.CreateDirectory(pagesDir);
        async Task<ConversionJob> Do(string file, Operation op) => (await Run(queue, new[] { file }, op)).Jobs[0];
        string Name(ConversionJob job) => job.State == JobState.Succeeded ? Path.GetFileName(job.OutputPath)! : $"{job.State}: {job.Error}";

        // Generate a 6-page PDF with distinct text and distinct page sizes.
        var pageSizes = new (double W, double H)[]
        {
            (300, 400),
            (500, 350),
            (420, 595),
            (360, 360),
            (280, 500),
            (612, 396),
        };
        var pageMarkers = new[] { "Marker-One", "Marker-Two", "Marker-Three", "Marker-Four", "Marker-Five", "Marker-Six" };
        string deckPdf = Path.Combine(pagesDir, "deck.pdf");
        BuildNumberedPdf(deckPdf, pageSizes, pageMarkers);

        // 1. Reorder + rotate + delete, verified with PdfPig for text order, rotation and page sizes.
        var plan = new[]
        {
            new PageRef(5, 90),  // Marker-Six, 612x396 rotated 90 -> 396x612
            new PageRef(0, 180), // Marker-One, 300x400 rotated 180 -> 300x400
            new PageRef(2, 0),   // Marker-Three, 420x595 rotated 0 -> 420x595
            new PageRef(3, 270), // Marker-Four, 360x360 rotated 270 -> 360x360
        };
        var edited = await Do(deckPdf, new ArrangePages(plan));
        bool editOk = false;
        string editDetail = Name(edited);
        if (edited.State == JobState.Succeeded && Path.GetFileName(edited.OutputPath) == "deck (edited).pdf")
        {
            using var doc = UglyToad.PdfPig.PdfDocument.Open(edited.OutputPath!);
            var expectedText = new[] { "Marker-Six", "Marker-One", "Marker-Three", "Marker-Four" };
            var expectedRot = new[] { 90, 180, 0, 270 };
            var expectedSize = new (int W, int H)[] { (396, 612), (300, 400), (420, 595), (360, 360) };
            if (doc.NumberOfPages == 4)
            {
                editOk = true;
                for (int i = 0; i < 4; i++)
                {
                    var p = doc.GetPage(i + 1);
                    bool textMatch = p.Text.Contains(expectedText[i]);
                    bool rotMatch = p.Rotation.Value == expectedRot[i];
                    bool sizeMatch = Math.Abs(p.Width - expectedSize[i].W) < 2 && Math.Abs(p.Height - expectedSize[i].H) < 2;
                    if (!textMatch || !rotMatch || !sizeMatch)
                    {
                        editOk = false;
                        editDetail = $"page {i + 1}: text='{p.Text.Trim()}', rot={p.Rotation.Value}, size={p.Width:0}x{p.Height:0}";
                        break;
                    }
                }
            }
        }
        Check("pages: reorder + rotate + delete verified with PdfPig", editOk, editDetail);

        // 2. Rotating a page that already has /Rotate 90 adds relative clockwise rotation.
        bool reRotateOk = false;
        string reRotateDetail = "skipped";
        if (editOk)
        {
            string rotatedSrc = edited.OutputPath!; // page 1 has /Rotate 90, page 2 has /Rotate 180
            var reRotated = await Do(rotatedSrc, new ArrangePages(new[]
            {
                new PageRef(0, 90),  // 90 + 90 -> 180
                new PageRef(1, 270), // 180 + 270 -> 90
            }));
            if (reRotated.State == JobState.Succeeded)
            {
                using var doc = UglyToad.PdfPig.PdfDocument.Open(reRotated.OutputPath!);
                int r1 = doc.GetPage(1).Rotation.Value;
                int r2 = doc.GetPage(2).Rotation.Value;
                reRotateOk = r1 == 180 && r2 == 90;
                reRotateDetail = $"rotations {r1}, {r2}";
            }
            else
            {
                reRotateDetail = Name(reRotated);
            }
        }
        Check("pages: rotating already-rotated page is relative", reRotateOk, reRotateDetail);

        // 3. Extraction writes "(pages).pdf" with selected pages in current order & rotation.
        var extracted = await Do(deckPdf, new ArrangePages(new[] { new PageRef(4, 90), new PageRef(1, 0) }, Extract: true));
        bool extractOk = false;
        if (extracted.State == JobState.Succeeded && Path.GetFileName(extracted.OutputPath) == "deck (pages).pdf")
        {
            using var doc = UglyToad.PdfPig.PdfDocument.Open(extracted.OutputPath!);
            extractOk = doc.NumberOfPages == 2
                && doc.GetPage(1).Text.Contains("Marker-Five") && doc.GetPage(1).Rotation.Value == 90
                && doc.GetPage(2).Text.Contains("Marker-Two") && doc.GetPage(2).Rotation.Value == 0;
        }
        Check("pages: extract selected writes (pages).pdf", extractOk, Name(extracted));

        // 4. Split per page with reordered & rotated pages.
        var splitOrder = new[]
        {
            new PageRef(5, 90),
            new PageRef(0, 0),
            new PageRef(1, 0),
            new PageRef(2, 0),
            new PageRef(3, 0),
            new PageRef(4, 0),
        };
        var splitPerPage = await Do(deckPdf, new SplitPages(splitOrder, PagesPerFile: 1));
        bool perPageOk = false;
        if (splitPerPage.State == JobState.Succeeded && Directory.Exists(splitPerPage.OutputPath) && Path.GetFileName(splitPerPage.OutputPath) == "deck (split)")
        {
            var files = Directory.GetFiles(splitPerPage.OutputPath!, "*.pdf").Select(Path.GetFileName).OrderBy(n => n).ToArray();
            var expectedNames = Enumerable.Range(1, 6).Select(i => $"deck {i:00}.pdf").ToArray();
            if (files.SequenceEqual(expectedNames))
            {
                using var first = UglyToad.PdfPig.PdfDocument.Open(Path.Combine(splitPerPage.OutputPath!, "deck 01.pdf"));
                perPageOk = first.NumberOfPages == 1 && first.GetPage(1).Text.Contains("Marker-Six") && first.GetPage(1).Rotation.Value == 90;
            }
        }
        Check("pages: split one PDF per page", perPageOk, Name(splitPerPage));

        // 5. Split every 4 pages on a 6-page PDF -> 4 + 2.
        var splitFour = await Do(deckPdf, new SplitPages(Enumerable.Range(0, 6).Select(i => new PageRef(i)).ToArray(), PagesPerFile: 4));
        bool splitFourOk = false;
        if (splitFour.State == JobState.Succeeded && Directory.Exists(splitFour.OutputPath))
        {
            string f1 = Path.Combine(splitFour.OutputPath!, "deck 01-04.pdf");
            string f2 = Path.Combine(splitFour.OutputPath!, "deck 05-06.pdf");
            splitFourOk = File.Exists(f1) && File.Exists(f2)
                && Directory.GetFiles(splitFour.OutputPath!, "*.pdf").Length == 2
                && PdfPages(f1) == 4 && PdfPages(f2) == 2;
        }
        Check("pages: split every 4 pages (4 + 2)", splitFourOk, Name(splitFour));

        // 6. Split giving one file produces a single file (no folder).
        var splitOne = await Do(deckPdf, new SplitPages(Enumerable.Range(0, 6).Select(i => new PageRef(i)).ToArray(), PagesPerFile: 10));
        Check("pages: split yielding one part writes one PDF",
            splitOne.State == JobState.Succeeded && File.Exists(splitOne.OutputPath) && Path.GetFileName(splitOne.OutputPath) == "deck (split).pdf" && PdfPages(splitOne.OutputPath!) == 6,
            Name(splitOne));

        // 7. File name with apostrophe, accent and leading "-".
        string trickyPdf = Path.Combine(pagesDir, "-O'Brien's résumé.pdf");
        File.Copy(deckPdf, trickyPdf);
        var trickyJob = await Do(trickyPdf, new ArrangePages(new[] { new PageRef(2, 90), new PageRef(0, 0) }));
        bool trickyOk = false;
        if (trickyJob.State == JobState.Succeeded)
        {
            using var doc = UglyToad.PdfPig.PdfDocument.Open(trickyJob.OutputPath!);
            trickyOk = doc.NumberOfPages == 2 && doc.GetPage(1).Text.Contains("Marker-Three") && doc.GetPage(1).Rotation.Value == 90;
        }
        Check("pages: leading '-', apostrophe and accent filename", trickyOk, Name(trickyJob));

        // 8. Owner-restricted PDF (--assemble=n, empty user password): qpdf allows rearranging it cleanly.
        string restrictedPdf = Path.Combine(pagesDir, "restricted.pdf");
        var restrictRes = await Qpdf.RunAsync(
            new[] { "--encrypt", "", "owner-secret", "256", "--assemble=n", "--modify=none", "--", deckPdf, restrictedPdf },
            CancellationToken.None,
            TimeSpan.FromSeconds(30));
        bool restrictedOk = false;
        string restrictedDetail = $"encrypt exit {restrictRes.ExitCode}";
        if (restrictRes.Succeeded && File.Exists(restrictedPdf))
        {
            var restrJob = await Do(restrictedPdf, new ArrangePages(new[] { new PageRef(1, 90), new PageRef(0, 0) }));
            restrictedOk = restrJob.State == JobState.Succeeded && PdfPages(restrJob.OutputPath!) == 2;
            restrictedDetail = Name(restrJob);
        }
        Check("pages: owner-restricted (--assemble=n) PDF handled cleanly", restrictedOk, restrictedDetail);

        // 9. 300-page PDF arranged in reasonable time.
        string pdf300 = Path.Combine(pagesDir, "big300.pdf");
        BuildLargePdf(pdf300, 300);
        var plan300 = Enumerable.Range(0, 300).Reverse().Select((src, idx) => new PageRef(src, idx % 50 == 0 ? 90 : 0)).ToArray();
        var sw300 = Stopwatch.StartNew();
        var job300 = await Do(pdf300, new ArrangePages(plan300));
        sw300.Stop();
        bool ok300 = false;
        if (job300.State == JobState.Succeeded && sw300.Elapsed < TimeSpan.FromSeconds(15))
        {
            using var doc = UglyToad.PdfPig.PdfDocument.Open(job300.OutputPath!);
            ok300 = doc.NumberOfPages == 300
                && doc.GetPage(1).Text.Contains("BigPage-300")
                && doc.GetPage(1).Rotation.Value == 90
                && doc.GetPage(300).Text.Contains("BigPage-1");
        }
        Check("pages: 300-page PDF arranged quickly", ok300, $"{sw300.ElapsedMilliseconds} ms, {Name(job300)}");

        // 10. Cancelling a split leaves no output file, no split folder and no temp folder behind.
        string cancelDir = Path.Combine(pagesDir, "cancel");
        Directory.CreateDirectory(cancelDir);
        string cancelPdf = Path.Combine(cancelDir, "cancel300.pdf");
        File.Copy(pdf300, cancelPdf);
        var tempBefore = Directory.GetDirectories(Path.GetTempPath(), "Circularity-pages-*").ToHashSet(StringComparer.OrdinalIgnoreCase);
        using (var cancelQueue = new ConversionQueue(new IConverter[] { new PdfPagesConverter() }, maxParallel: 1))
        {
            var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var finished = new TaskCompletionSource<ConversionBatch>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancelQueue.BatchFinished += b => finished.TrySetResult(b);
            Qpdf.OnProcessStarted = pid => started.TrySetResult(pid);
            try
            {
                cancelQueue.Enqueue(new[] { cancelPdf }, new SplitPages(Enumerable.Range(0, 300).Select(i => new PageRef(i)).ToArray(), PagesPerFile: 1));
                await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
                cancelQueue.CancelAll();
            }
            finally
            {
                Qpdf.OnProcessStarted = null;
            }
            var cancelledJob = (await finished.Task.WaitAsync(TimeSpan.FromSeconds(30))).Jobs[0];
            bool leftoverOut = Directory.GetFiles(cancelDir, "cancel300 (*").Length > 0
                || Directory.GetDirectories(cancelDir, "cancel300*").Length > 0;
            bool leftoverTmp = Directory.GetDirectories(Path.GetTempPath(), "Circularity-pages-*").Any(d => !tempBefore.Contains(d));
            Check("pages: cancel leaves no output or temp files",
                cancelledJob.State == JobState.Cancelled && !leftoverOut && !leftoverTmp,
                $"state={cancelledJob.State}, leftoverOut={leftoverOut}, leftoverTmp={leftoverTmp}");
        }

        // 11. Off-screen PagesWindow interaction check + 500-page open-time measurement.
        string pdf500 = Path.Combine(pagesDir, "big500.pdf");
        BuildLargePdf(pdf500, 500);

        bool uiOk = false;
        string uiDetail = "";
        long open500Ms = -1;
        var sta = new Thread(() =>
        {
            bool prevSuppress = WindowHelpers.SuppressForeground;
            WindowHelpers.SuppressForeground = true;
            try
            {
                // Drive select / rotate / move / delete / save on the 6-page PDF.
                var win = new PagesWindow(deckPdf)
                {
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };
                win.Show();
                win.UpdateLayout();
                win.SelectIndices(1, 3);     // pages 2 and 4 (0-based 1, 3)
                win.RotateSelected(+90);     // both rotated 90
                win.MoveSelectedBy(-1);      // [1(90), 0, 3(90), 2, 4, 5]
                win.SelectIndices(5);        // page 6
                win.DeleteSelected();        // [1(90), 0, 3(90), 2, 4]
                win.CommitSave();

                if (win.Result is ArrangePages { Extract: false } result)
                {
                    var expected = new[]
                    {
                        new PageRef(1, 90),
                        new PageRef(0, 0),
                        new PageRef(3, 90),
                        new PageRef(2, 0),
                        new PageRef(4, 0),
                    };
                    uiOk = result.Pages.SequenceEqual(expected);
                    uiDetail = string.Join(", ", result.Pages.Select(p => $"{p.SourceIndex + 1}@{p.Rotation}"));
                }
                else
                {
                    uiDetail = $"unexpected result: {win.Result}";
                }

                // Measure time until PagesWindow is visible for a 500-page PDF.
                var sw500 = Stopwatch.StartNew();
                var bigWin = new PagesWindow(pdf500)
                {
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };
                bigWin.Show();
                bigWin.UpdateLayout();
                sw500.Stop();
                open500Ms = sw500.ElapsedMilliseconds;
                bigWin.Close();
            }
            catch (Exception ex)
            {
                uiDetail = ex.ToString();
            }
            finally
            {
                WindowHelpers.SuppressForeground = prevSuppress;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        Check("pages UI: off-screen select/rotate/move/delete -> operation", uiOk, uiDetail);
        Check("pages UI: 500-page PDF window opens under 1 second", open500Ms >= 0 && open500Ms < 1000, $"{open500Ms} ms");
    }

    private static void BuildNumberedPdf(string path, (double W, double H)[] sizes, string[] texts)
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        for (int i = 0; i < sizes.Length; i++)
        {
            var page = builder.AddPage(sizes[i].W, sizes[i].H);
            page.AddText(texts[i], 20, new UglyToad.PdfPig.Core.PdfPoint(24, sizes[i].H - 48), font);
        }
        File.WriteAllBytes(path, builder.Build());
    }

    private static void BuildLargePdf(string path, int pageCount)
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        for (int i = 1; i <= pageCount; i++)
        {
            var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            if (i == 1 || i == pageCount || i % 50 == 0)
                page.AddText($"BigPage-{i}", 18, new UglyToad.PdfPig.Core.PdfPoint(40, 760), font);
        }
        File.WriteAllBytes(path, builder.Build());
    }

    /// <summary>
    /// Slides to pictures (via LibreOffice if installed): generates a 3-slide and 1-slide PPTX from
    /// .fodp, renders to PNG/JPG at presentation width (1920..2560), and confirms cancellation leaves
    /// nothing behind.
    /// </summary>
    private static async Task SlidesChecks(string dir)
    {
        var install = LibreOffice.Find(bypassCache: true);
        if (install == null)
        {
            Console.WriteLine("skip Slides checks (LibreOffice not installed)");
            return;
        }

        string sDir = Path.Combine(dir, "slides");
        string profileDir = Path.Combine(sDir, "profile");
        Directory.CreateDirectory(sDir);

        string fodp3 = Path.Combine(sDir, "deck.fodp");
        WriteSampleFodp(fodp3, "Slide One", "Slide Two", "Slide Three");
        string fodp1 = Path.Combine(sDir, "single.fodp");
        WriteSampleFodp(fodp1, "Only Slide");

        var lo = new LibreOfficeConverter(enabled: true, profileFolder: profileDir);
        string? pptx3 = ConvertFodpToPptx(install.RunnerPath, profileDir, fodp3, sDir);
        string? pptx1 = ConvertFodpToPptx(install.RunnerPath, profileDir, fodp1, sDir);
        if (pptx3 == null || pptx1 == null)
        {
            Check("slides: generate sample pptx from .fodp", false, "LibreOffice didn't produce sample .pptx");
            return;
        }

        var slides = new SlidesConverter(new IConverter[] { lo });
        using var slideQueue = new ConversionQueue(new IConverter[] { slides }, maxParallel: 1);

        // 1. 3-slide PPTX -> "deck (slides)" folder with 3 PNGs, longest side 1920..2560.
        var multi = (await Run(slideQueue, new[] { pptx3 }, new ConvertTo("png"))).Jobs[0];
        string[] multiPngs = multi.State == JobState.Succeeded && Directory.Exists(multi.OutputPath)
            ? Directory.GetFiles(multi.OutputPath!, "*.png").OrderBy(p => p).ToArray()
            : Array.Empty<string>();
        bool multiWidthsOk = multiPngs.Length == 3 && multiPngs.All(p =>
        {
            var (w, h) = ImageConverter.ReadSize(p);
            int longest = Math.Max(w, h);
            return longest is >= 1920 and <= 2560;
        });
        Check("slides: 3-slide pptx -> (slides) folder at 1920..2560 px",
            multi.State == JobState.Succeeded
            && Path.GetFileName(multi.OutputPath) == "deck (slides)"
            && multiWidthsOk
            && InkFraction(multiPngs[0]) > 0.001,
            multi.State == JobState.Succeeded
                ? $"{Path.GetFileName(multi.OutputPath)}: {string.Join(", ", multiPngs.Select(p => $"{Path.GetFileName(p)} ({ImageConverter.ReadSize(p).Width}x{ImageConverter.ReadSize(p).Height})"))}"
                : $"{multi.State}: {multi.Error}");

        // 2. 1-slide PPTX -> single file "single.jpg" (no folder).
        var single = (await Run(slideQueue, new[] { pptx1 }, new ConvertTo("jpg"))).Jobs[0];
        bool singleOk = single.State == JobState.Succeeded
            && File.Exists(single.OutputPath)
            && Path.GetFileName(single.OutputPath) == "single.jpg"
            && Math.Max(ImageConverter.ReadSize(single.OutputPath!).Width, ImageConverter.ReadSize(single.OutputPath!).Height) is >= 1920 and <= 2560;
        Check("slides: 1-slide pptx -> single jpg file",
            singleOk,
            single.State == JobState.Succeeded
                ? $"{Path.GetFileName(single.OutputPath)} ({ImageConverter.ReadSize(single.OutputPath!).Width}x{ImageConverter.ReadSize(single.OutputPath!).Height})"
                : $"{single.State}: {single.Error}");

        // 3. Cancelling mid-job leaves no output file, no (slides) folder, and no temp folder behind.
        string cancelDir = Path.Combine(sDir, "cancel");
        string cancelProfile = Path.Combine(cancelDir, "profile");
        Directory.CreateDirectory(cancelDir);
        string cancelDeck = Path.Combine(cancelDir, "cancel-deck.pptx");
        File.Copy(pptx3, cancelDeck);

        var tempDirsBefore = Directory.GetDirectories(Path.GetTempPath(), "Circularity-slides-*").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var startedPid = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelLo = new LibreOfficeConverter(enabled: true, profileFolder: cancelProfile)
        {
            OnProcessStarted = pid => startedPid.TrySetResult(pid),
        };
        using var cancelQueue = new ConversionQueue(new IConverter[] { new SlidesConverter(new IConverter[] { cancelLo }) }, maxParallel: 1);
        var cancelFinished = new TaskCompletionSource<ConversionBatch>(TaskCreationOptions.RunContinuationsAsynchronously);
        cancelQueue.BatchFinished += b => cancelFinished.TrySetResult(b);
        cancelQueue.Enqueue(new[] { cancelDeck }, new ConvertTo("png"));

        await startedPid.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(250);
        cancelQueue.CancelAll();
        var cancelledJob = (await cancelFinished.Task.WaitAsync(TimeSpan.FromSeconds(30))).Jobs[0];

        bool leftoverOutput = Directory.GetFiles(cancelDir, "cancel-deck*.png").Length > 0
            || Directory.GetDirectories(cancelDir, "cancel-deck*").Length > 0;
        bool leftoverTemp = Directory.GetDirectories(Path.GetTempPath(), "Circularity-slides-*")
            .Any(d => !tempDirsBefore.Contains(d));
        Check("slides: cancel leaves no output or temp files behind",
            cancelledJob.State == JobState.Cancelled && !leftoverOutput && !leftoverTemp,
            $"state {cancelledJob.State}, leftoverOutput={leftoverOutput}, leftoverTemp={leftoverTemp}");
    }

    private static void WriteSampleFodp(string path, params string[] slideTitles)
    {
        var pages = string.Join("\n", slideTitles.Select((title, i) => $"""
                  <draw:page draw:name="page{i + 1}" draw:master-page-name="Default">
                    <draw:frame svg:width="22cm" svg:height="4cm" svg:x="3cm" svg:y="5cm">
                      <draw:text-box>
                        <text:p text:style-name="P1">{System.Security.SecurityElement.Escape(title)}</text:p>
                      </draw:text-box>
                    </draw:frame>
                  </draw:page>
            """));
        string xml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <office:document
              xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
              xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0"
              xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
              xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0"
              xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0"
              xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0"
              office:version="1.2"
              office:mimetype="application/vnd.oasis.opendocument.presentation">
              <office:automatic-styles>
                <style:page-layout style:name="PM1">
                  <style:page-layout-properties fo:page-width="28cm" fo:page-height="15.75cm" style:print-orientation="landscape"/>
                </style:page-layout>
                <style:style style:name="P1" style:family="paragraph">
                  <style:text-properties fo:font-size="44pt" fo:color="#111111" fo:font-weight="bold"/>
                </style:style>
              </office:automatic-styles>
              <office:master-styles>
                <style:master-page style:name="Default" style:page-layout-name="PM1"/>
              </office:master-styles>
              <office:body>
                <office:presentation>
            {pages}
                </office:presentation>
              </office:body>
            </office:document>
            """;
        File.WriteAllText(path, xml, new System.Text.UTF8Encoding(false));
    }

    private static string? ConvertFodpToPptx(string runnerPath, string profileFolder, string fodpPath, string outDir)
    {
        LibreOfficeConverter.EnsureProfileSecurity(profileFolder);
        string profileUri = new Uri(Path.GetFullPath(profileFolder)).AbsoluteUri;
        var startInfo = new ProcessStartInfo(runnerPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in new[] { $"-env:UserInstallation={profileUri}", "--headless", "--invisible", "--norestore", "--nologo", "--nodefault", "--nolockcheck", "--convert-to", "pptx", "--outdir", outDir, fodpPath })
            startInfo.ArgumentList.Add(arg);
        using var job = ChildProcessJob.TryCreate();
        using var process = Process.Start(startInfo);
        if (process == null)
            return null;
        job?.TryAssign(process);
        var outTask = process.StandardOutput.ReadToEndAsync();
        var errTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
            }
            return null;
        }
        Task.WaitAll(new Task[] { outTask, errTask }, 5000);
        string expected = Path.Combine(outDir, Path.GetFileNameWithoutExtension(fodpPath) + ".pptx");
        return process.ExitCode == 0 && File.Exists(expected) ? expected : null;
    }

    /// <summary>Reads the command line of a live process via NtQueryInformationProcess (ProcessCommandLineInformation).</summary>
    private static string? TryReadProcessCommandLine(int pid)
    {
        const int ProcessCommandLineInformation = 60;
        const uint ProcessQueryLimitedInformation = 0x1000;
        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
            return null;
        try
        {
            int size = 8192;
            IntPtr buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
            try
            {
                int status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, size, out _);
                if (status != 0)
                    return null;
                ushort length = (ushort)System.Runtime.InteropServices.Marshal.ReadInt16(buffer);
                IntPtr strPtr = System.Runtime.InteropServices.Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return length == 0 || strPtr == IntPtr.Zero
                    ? ""
                    : System.Runtime.InteropServices.Marshal.PtrToStringUni(strPtr, length / 2);
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr processHandle, int processInformationClass, IntPtr processInformation, int processInformationLength, out int returnLength);

    /// <summary>
    /// End-to-end LibreOffice checks in a queue WITHOUT OfficeConverter so Microsoft Office can't
    /// mask anything: format conversions, CSV round trip, garbage input rejection, concurrent jobs,
    /// mid-job cancellation, external-image blocking, and spaces/non-ASCII input paths.
    /// </summary>
    private static async Task LibreOfficeChecks(string dir)
    {
        var install = LibreOffice.Find(bypassCache: true);
        if (install == null)
        {
            Console.WriteLine("skip LibreOffice checks (LibreOffice not installed)");
            return;
        }
        Console.WriteLine($"LibreOffice: {install.Version ?? "unknown"} at {install.ExePath}");

        string loDir = Path.Combine(dir, "libreoffice");
        string profileDir = Path.Combine(loDir, "profile");
        Directory.CreateDirectory(loDir);

        var converter = new LibreOfficeConverter(enabled: true, profileFolder: profileDir);
        using var loQueue = new ConversionQueue(new IConverter[] { converter }, maxParallel: 2);

        async Task<ConversionJob> Convert(string file, string target) => (await Run(loQueue, new[] { file }, new ConvertTo(target))).Jobs[0];
        string Name(ConversionJob job) => job.State == JobState.Succeeded ? Path.GetFileName(job.OutputPath)! : $"{job.State}: {job.Error}";
        bool IsZip(string path) => File.Exists(path) && File.ReadAllBytes(path) is { Length: >= 4 } b && b.AsSpan(0, 4).SequenceEqual(new byte[] { 0x50, 0x4B, 0x03, 0x04 });

        const string Marker = "Pineapple";
        string rtf = Path.Combine(loDir, "letter.rtf");
        File.WriteAllText(rtf, $"{{\\rtf1\\ansi{{\\fonttbl{{\\f0 Calibri;}}}}\\f0\\fs24 A letter about a {Marker}.\\par}}");

        // 1. rtf -> docx, then docx -> pdf / odt / epub / txt / rtf.
        var rtfDocx = await Convert(rtf, "docx");
        bool docxOk = rtfDocx.State == JobState.Succeeded && IsZip(rtfDocx.OutputPath!);
        Check("LibreOffice: rtf -> docx", docxOk, Name(rtfDocx));
        if (docxOk)
        {
            string docx = rtfDocx.OutputPath!;

            var docxPdf = await Convert(docx, "pdf");
            Check("LibreOffice: docx -> pdf", docxPdf.State == JobState.Succeeded && PdfText(docxPdf.OutputPath!).Contains(Marker), Name(docxPdf));

            var docxOdt = await Convert(docx, "odt");
            bool odtOk = false;
            if (docxOdt.State == JobState.Succeeded && IsZip(docxOdt.OutputPath!))
            {
                using var archive = System.IO.Compression.ZipFile.OpenRead(docxOdt.OutputPath!);
                var content = archive.GetEntry("content.xml");
                if (content != null)
                {
                    using var reader = new StreamReader(content.Open());
                    odtOk = reader.ReadToEnd().Contains(Marker);
                }
            }
            Check("LibreOffice: docx -> odt", odtOk, Name(docxOdt));

            var docxEpub = await Convert(docx, "epub");
            Check("LibreOffice: docx -> epub", docxEpub.State == JobState.Succeeded && IsZip(docxEpub.OutputPath!), Name(docxEpub));

            var docxTxt = await Convert(docx, "txt");
            Check("LibreOffice: docx -> txt", docxTxt.State == JobState.Succeeded && File.ReadAllText(docxTxt.OutputPath!).Contains(Marker), Name(docxTxt));

            var docxRtf = await Convert(docx, "rtf");
            string rtfOut = docxRtf.State == JobState.Succeeded ? File.ReadAllText(docxRtf.OutputPath!) : "";
            Check("LibreOffice: docx -> rtf", docxRtf.State == JobState.Succeeded && rtfOut.StartsWith(@"{\rtf", StringComparison.Ordinal) && rtfOut.Contains(Marker), Name(docxRtf));
        }

        // 2. CSV (semicolon, accents, quoted comma) -> xlsx -> csv round trip, plain cells unquoted.
        string csvIn = Path.Combine(loDir, "people.csv");
        File.WriteAllText(csvIn, "Name;City;Note\r\nRené;São Paulo;\"a, b\"\r\nAda;London;plain\r\n", new System.Text.UTF8Encoding(false));
        var csvXlsx = await Convert(csvIn, "xlsx");
        bool xlsxOk = csvXlsx.State == JobState.Succeeded && IsZip(csvXlsx.OutputPath!);
        Check("LibreOffice: csv (semicolon, accents) -> xlsx", xlsxOk, Name(csvXlsx));
        if (xlsxOk)
        {
            var xlsxCsv = await Convert(csvXlsx.OutputPath!, "csv");
            string csvOut = xlsxCsv.State == JobState.Succeeded ? File.ReadAllText(xlsxCsv.OutputPath!) : "";
            bool roundTripOk = xlsxCsv.State == JobState.Succeeded
                && csvOut.Contains("René")
                && csvOut.Contains("São Paulo")
                && csvOut.Contains("\"a, b\"")
                && csvOut.Contains("Ada,London,plain")
                && !csvOut.Contains("\"Ada\"");
            Check("LibreOffice: xlsx -> csv round trip (unquoted plain cells)", roundTripOk,
                xlsxCsv.State == JobState.Succeeded ? csvOut.Replace("\r", "").Replace("\n", " | ") : Name(xlsxCsv));
        }

        // 3. Garbage .docx fails cleanly before LibreOffice runs and leaves no output.
        string garbage = Path.Combine(loDir, "garbage.docx");
        File.WriteAllText(garbage, "this is not a real docx file at all");
        var garbagePdf = await Convert(garbage, "pdf");
        Check("LibreOffice: garbage .docx fails cleanly",
            garbagePdf.State == JobState.Failed && garbagePdf.Error?.Contains("damaged") == true && !File.Exists(Path.Combine(loDir, "garbage.pdf")),
            $"{garbagePdf.State}: {garbagePdf.Error}");

        // 4. Two jobs at once in a parallel queue both succeed (serialized safely through the semaphore).
        string rtfA = Path.Combine(loDir, "pair-a.rtf");
        string rtfB = Path.Combine(loDir, "pair-b.rtf");
        File.WriteAllText(rtfA, @"{\rtf1\ansi First parallel document\par}");
        File.WriteAllText(rtfB, @"{\rtf1\ansi Second parallel document\par}");
        var parallelBatch = await Run(loQueue, new[] { rtfA, rtfB }, new ConvertTo("pdf"));
        Check("LibreOffice: two jobs at once both succeed",
            parallelBatch.Jobs.All(j => j.State == JobState.Succeeded)
            && PdfText(parallelBatch.Jobs[0].OutputPath!).Contains("First")
            && PdfText(parallelBatch.Jobs[1].OutputPath!).Contains("Second"),
            string.Join(", ", parallelBatch.Jobs.Select(Name)));

        // 5. Input path with spaces and non-ASCII characters.
        string unicodeDir = Path.Combine(loDir, "Отчёты 报告 with spaces");
        Directory.CreateDirectory(unicodeDir);
        string unicodeRtf = Path.Combine(unicodeDir, "résumé draft.rtf");
        File.Copy(rtf, unicodeRtf);
        var unicodePdf = await Convert(unicodeRtf, "pdf");
        Check("LibreOffice: spaces and non-ASCII input path",
            unicodePdf.State == JobState.Succeeded && File.Exists(unicodePdf.OutputPath) && PdfText(unicodePdf.OutputPath!).Contains(Marker),
            Name(unicodePdf));

        // 6. A document whose picture is at http://127.0.0.1:<port>/ never contacts the listener.
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        int contacted = 0;
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    Interlocked.Increment(ref contacted);
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or System.Net.Sockets.SocketException)
            {
            }
        });
        string hostileOdt = Path.Combine(loDir, "hostile.odt");
        WriteHostileOdt(hostileOdt, $"http://127.0.0.1:{port}/pixel.png");
        var hostilePdf = await Convert(hostileOdt, "pdf");
        await Task.Delay(300);
        listener.Stop();
        string hostileText = hostilePdf.State == JobState.Succeeded ? PdfText(hostilePdf.OutputPath!) : "";
        Check("LibreOffice: linked web image is never fetched",
            hostilePdf.State == JobState.Succeeded && hostileText.Contains("Kept") && Volatile.Read(ref contacted) == 0,
            hostilePdf.State == JobState.Succeeded ? $"server contacted {contacted} time(s)" : Name(hostilePdf));

        // 7. Cancelling mid-job stops the process we started and leaves no output or lingering profile lock.
        string cancelDir = Path.Combine(loDir, "cancel");
        string cancelProfile = Path.Combine(cancelDir, "profile");
        Directory.CreateDirectory(cancelDir);
        string cancelInput = Path.Combine(cancelDir, "cancel-me.rtf");
        File.Copy(rtf, cancelInput);

        var startedPid = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelConverter = new LibreOfficeConverter(enabled: true, profileFolder: cancelProfile)
        {
            OnProcessStarted = pid => startedPid.TrySetResult(pid),
        };
        using var cancelQueue = new ConversionQueue(new IConverter[] { cancelConverter }, maxParallel: 1);
        var cancelFinished = new TaskCompletionSource<ConversionBatch>(TaskCreationOptions.RunContinuationsAsynchronously);
        cancelQueue.BatchFinished += b => cancelFinished.TrySetResult(b);
        cancelQueue.Enqueue(new[] { cancelInput }, new ConvertTo("pdf"));

        int pid = await startedPid.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(300);
        cancelQueue.CancelAll();
        var cancelledBatch = await cancelFinished.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var cancelledJob = cancelledBatch.Jobs[0];

        bool pidAlive = false;
        try
        {
            using var p = Process.GetProcessById(pid);
            pidAlive = !p.HasExited;
        }
        catch (ArgumentException)
        {
        }

        // Wait briefly for OS handle release, then confirm our fresh profile isn't held by a lingering soffice.bin.
        bool profileUnlocked = false;
        for (int attempt = 0; attempt < 10 && !profileUnlocked; attempt++)
        {
            try
            {
                if (Directory.Exists(cancelProfile))
                    Directory.Delete(cancelProfile, recursive: true);
                profileUnlocked = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(150);
            }
        }
        bool cancelLeftovers = Directory.GetFiles(cancelDir, "cancel-me*.pdf").Length > 0;
        Check("LibreOffice: cancel mid-job stops process and leaves no output",
            cancelledJob.State == JobState.Cancelled && !pidAlive && profileUnlocked && !cancelLeftovers,
            $"state {cancelledJob.State}, pidAlive {pidAlive}, profileUnlocked {profileUnlocked}, leftovers {cancelLeftovers}");
    }

    private static void WriteHostileOdt(string path, string imageUrl)
    {
        using var stream = File.Create(path);
        using var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create);
        void Add(string name, string content, System.IO.Compression.CompressionLevel level = System.IO.Compression.CompressionLevel.Optimal)
        {
            var entry = archive.CreateEntry(name, level);
            using var writer = new StreamWriter(entry.Open(), new System.Text.UTF8Encoding(false));
            writer.Write(content);
        }
        Add("mimetype", "application/vnd.oasis.opendocument.text", System.IO.Compression.CompressionLevel.NoCompression);
        Add("META-INF/manifest.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <manifest:manifest xmlns:manifest="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0" manifest:version="1.2">
              <manifest:file-entry manifest:full-path="/" manifest:media-type="application/vnd.oasis.opendocument.text"/>
              <manifest:file-entry manifest:full-path="content.xml" manifest:media-type="text/xml"/>
            </manifest:manifest>
            """);
        Add("content.xml", $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <office:document-content
              xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
              xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
              xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0"
              xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0"
              xmlns:xlink="http://www.w3.org/1999/xlink"
              office:version="1.2">
              <office:body>
                <office:text>
                  <text:p>Kept</text:p>
                  <text:p>
                    <draw:frame draw:name="RemotePic" text:anchor-type="as-char" svg:width="2cm" svg:height="2cm">
                      <draw:image xlink:href="{imageUrl}" xlink:type="simple" xlink:show="embed" xlink:actuate="onLoad"/>
                    </draw:frame>
                  </text:p>
                </office:text>
              </office:body>
            </office:document-content>
            """);
    }

    /// <summary>
    /// HEIC and AVIF photos, through Windows' codec where this PC has one and through FFmpeg as on a
    /// PC without it; and Apple's audio containers. The samples are in Samples\, since the bundled
    /// FFmpeg can read these formats but not write them.
    /// </summary>
    private static async Task AppleFormatChecks(ConversionQueue queue, string ffmpegPath, string dir)
    {
        string Sample(string name)
        {
            string copy = Path.Combine(dir, name);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Samples", name), copy, overwrite: true);
            return copy;
        }
        async Task<ConversionJob> Do(string file, Operation operation) => (await Run(queue, new[] { file }, operation)).Jobs[0];
        string Describe(ConversionJob job) => job.State == JobState.Succeeded
            ? $"{ImageConverter.ReadSize(job.OutputPath!).Width}×{ImageConverter.ReadSize(job.OutputPath!).Height} {Path.GetFileName(job.OutputPath)}"
            : $"{job.State}: {job.Error}";
        bool Is(ConversionJob job, int width, int height) =>
            job.State == JobState.Succeeded && ImageConverter.ReadSize(job.OutputPath!) == (width, height);

        string upright = Sample("upright.heic"), rotated = Sample("rotated.heic"), avif = Sample("photo.avif");

        var heicPng = await Do(upright, new ConvertTo("png"));
        Check("heic -> png", Is(heicPng, 1200, 800), Describe(heicPng));
        var rotatedJpg = await Do(rotated, new ConvertTo("jpg"));
        Check("sideways heic comes out upright", Is(rotatedJpg, 800, 1200), Describe(rotatedJpg));

        // As on a PC without the HEIF/HEVC (or AV1) extensions: FFmpeg does the decoding.
        ImageConverter.SkipWindowsDecoder = true;
        try
        {
            var viaFfmpeg = await Do(rotated, new ConvertTo("png"));
            Check("heic without Windows' codec -> png, upright", Is(viaFfmpeg, 800, 1200), Describe(viaFfmpeg));
            var resized = await Do(upright, new ResizeTo(new ResizeSpec(ResizeKind.Fit, 600, 600)));
            Check("heic without Windows' codec: resize", Is(resized, 600, 400), Describe(resized));
            var compressed = await Do(upright, new CompressTo(new CompressSpec(Quality: 70)));
            Check("heic without Windows' codec: compress", compressed.State == JobState.Succeeded && compressed.OutputPath!.EndsWith(".jpg"), Describe(compressed));
            var avifPng = await Do(avif, new ConvertTo("png"));
            Check("avif without Windows' codec -> png", Is(avifPng, 600, 400), Describe(avifPng));
        }
        finally
        {
            ImageConverter.SkipWindowsDecoder = false;
        }

        foreach (var (name, target) in new[] { ("tone.caf", "mp3"), ("tone.aiff", "flac") })
        {
            var job = await Do(Sample(name), new ConvertTo(target));
            Check($"{Path.GetExtension(name).TrimStart('.')} (Apple audio) -> {target}",
                job.State == JobState.Succeeded && IsReadable(ffmpegPath, job.OutputPath!), job.State == JobState.Succeeded ? Path.GetFileName(job.OutputPath)! : $"{job.Error}");
        }

        var heicButtons = Formats.ActionsFor(new[] { "IMG_0001.HEIC" }, queue.CanHandle).Actions.Select(a => a.Label).ToList();
        Check("heic offers png/jpg but never heic", heicButtons.Contains("PNG") && heicButtons.Contains("JPG") && !heicButtons.Contains("HEIC"),
            string.Join(" ", heicButtons));
    }

    /// <summary>Compressing videos and PDFs, and trimming videos and audio.</summary>
    private static async Task CompressAndTrimChecks(ConversionQueue queue, FfmpegConverter ffmpeg, string dir, string longVideo, string audio, string photo)
    {
        async Task<ConversionJob> Do(string file, Operation operation) => (await Run(queue, new[] { file }, operation)).Jobs[0];
        string Name(ConversionJob job) => job.State == JobState.Succeeded ? Path.GetFileName(job.OutputPath)! : $"{job.State}: {job.Error}";
        long Bytes(string path) => new FileInfo(path).Length;

        // 5 s of 720p with film-grain noise at a deliberately high bitrate: something worth compressing.
        string clip = Path.Combine(dir, "holiday.webm");
        Ffmpeg(ffmpeg.FfmpegPath!, "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30:duration=5", "-f", "lavfi", "-i", "sine=frequency=330:duration=5",
            "-vf", "noise=alls=12:allf=t", "-c:v", "libvpx-vp9", "-b:v", "6M", "-deadline", "realtime", "-cpu-used", "8", "-c:a", "libopus", clip);
        long clipBytes = Bytes(clip);

        var balanced = await Do(clip, new CompressTo(new CompressSpec(Quality: 60)));
        var balancedInfo = balanced.State == JobState.Succeeded ? await ffmpeg.ProbeAsync(balanced.OutputPath!) : null;
        Check("video compress (balanced) is smaller, same size picture",
            balancedInfo != null && Bytes(balanced.OutputPath!) < clipBytes && balancedInfo is { Width: 1280, Height: 720 } && IsReadable(ffmpeg.FfmpegPath!, balanced.OutputPath!),
            balancedInfo != null ? $"{FileSizes.Format(clipBytes)} -> {FileSizes.Format(Bytes(balanced.OutputPath!))}, {balancedInfo.Width}×{balancedInfo.Height}" : Name(balanced));

        long target = clipBytes / 4;
        var sized = await Do(clip, new CompressTo(new CompressSpec(MaxBytes: target)));
        Check("video compress to a target size stays under it", sized.State == JobState.Succeeded && Bytes(sized.OutputPath!) <= target,
            sized.State == JobState.Succeeded ? $"{FileSizes.Format(Bytes(sized.OutputPath!))} (limit {FileSizes.Format(target)})" : Name(sized));

        var small = await Do(clip, new CompressTo(new CompressSpec(Quality: 60, MaxHeight: 480)));
        var smallInfo = small.State == JobState.Succeeded ? await ffmpeg.ProbeAsync(small.OutputPath!) : null;
        Check("video compress to 480p", smallInfo?.Height == 480, smallInfo != null ? $"{smallInfo.Width}×{smallInfo.Height}" : Name(small));

        // Trims: exact and quick, of the 60 s clip; and of a sound.
        var exact = await Do(longVideo, new TrimTo(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15), Exact: true));
        var exactLength = exact.State == JobState.Succeeded ? (await ffmpeg.ProbeAsync(exact.OutputPath!)).Duration.TotalSeconds : 0;
        Check("exact trim keeps 10-15 s", Math.Abs(exactLength - 5) < 0.2, exact.State == JobState.Succeeded ? $"{exactLength:0.00} s, {Path.GetFileName(exact.OutputPath)}" : Name(exact));

        var quick = await Do(longVideo, new TrimTo(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15), Exact: false));
        var quickLength = quick.State == JobState.Succeeded ? (await ffmpeg.ProbeAsync(quick.OutputPath!)).Duration.TotalSeconds : 0;
        Check("quick trim is about 5 s and keeps the format", quickLength is > 4.5 and < 8 && quick.OutputPath!.EndsWith(".mkv"),
            quick.State == JobState.Succeeded ? $"{quickLength:0.00} s, {Path.GetFileName(quick.OutputPath)}" : Name(quick));

        // The trim window's previews: a frame mid-way, and one at the very end (where there's no frame left to show).
        var frames = new List<string>();
        foreach (double at in new[] { 2.5, 5.0 })
        {
            string frame = Path.Combine(dir, $"frame-{at}.png");
            if (await ffmpeg.ExtractFrameAtAsync(clip, TimeSpan.FromSeconds(at), frame, 480))
                frames.Add($"{at} s: {ImageConverter.ReadSize(frame).Width} px wide");
        }
        Check("trim previews: frames mid-way and at the end", frames.Count == 2 && frames.All(f => f.EndsWith("480 px wide")), string.Join("; ", frames));

        var sound = await Do(audio, new TrimTo(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1.5), Exact: true));
        var soundLength = sound.State == JobState.Succeeded ? (await ffmpeg.ProbeAsync(sound.OutputPath!)).Duration.TotalSeconds : 0;
        Check("audio trim keeps 1 s", Math.Abs(soundLength - 1) < 0.05, sound.State == JobState.Succeeded ? $"{soundLength:0.000} s" : Name(sound));

        // A PDF page with a line of text and two pictures drawn far smaller than their pixel size, the
        // way scans and phone photos usually end up in PDFs: a 12-megapixel PNG and a JPEG.
        const string Marker = "Papaya";
        string pdf = Path.Combine(dir, "brochure.pdf");
        var photoPicture = ImageConverter.LoadOriented(photo);
        byte[] png = File.ReadAllBytes(photo);
        var jpegEncoder = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 95 };
        jpegEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(photoPicture));
        using (var jpegStream = new MemoryStream())
        {
            jpegEncoder.Save(jpegStream);
            var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
            var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            page.AddText($"Brochure {Marker}", 18, new UglyToad.PdfPig.Core.PdfPoint(50, 790), font);
            page.AddPng(png, new UglyToad.PdfPig.Core.PdfRectangle(50, 420, 545, 760));
            page.AddJpeg(jpegStream.ToArray(), new UglyToad.PdfPig.Core.PdfRectangle(50, 60, 545, 400));
            File.WriteAllBytes(pdf, builder.Build());
        }

        var compressedPdf = await Do(pdf, new CompressTo(new CompressSpec(Quality: 60)));
        bool pdfOk = compressedPdf.State == JobState.Succeeded;
        Check("pdf compress is much smaller",
            pdfOk && Bytes(compressedPdf.OutputPath!) < Bytes(pdf) / 3,
            pdfOk ? $"{FileSizes.Format(Bytes(pdf))} -> {FileSizes.Format(Bytes(compressedPdf.OutputPath!))}" : Name(compressedPdf));
        if (pdfOk)
        {
            Check("compressed pdf keeps its text and pages", PdfPages(compressedPdf.OutputPath!) == 1 && PdfText(compressedPdf.OutputPath!).Contains(Marker),
                PdfText(compressedPdf.OutputPath!));
            // Both pictures still there: the rendered page looks like the original's.
            using var before = PdfiumDocument.Open(pdf);
            using var after = PdfiumDocument.Open(compressedPdf.OutputPath!);
            double difference = MeanDifference(before.RenderPage(0, 0.5, 2000), after.RenderPage(0, 0.5, 2000));
            Check("compressed pdf looks the same", difference < 6, $"average difference {difference:0.0} of 255");
        }

        // Nothing to shrink in a text-only PDF: a clear message, and no file left behind.
        string textOnly = Directory.GetFiles(dir, "notes*.pdf").First();
        var nothing = await Do(textOnly, new CompressTo(new CompressSpec(Quality: 60)));
        Check("text-only pdf says it can't be made smaller", nothing.State == JobState.Failed && nothing.Error!.Contains("can't be made smaller"), $"{nothing.State}: {nothing.Error}");

        // Which tools are offered for what.
        string Tools(params string[] names) => string.Join(" ", Formats.ActionsFor(names, queue.CanHandle).Actions.Where(a => a.IsTool).Select(a => a.Label));
        Check("videos get Trim and Compress", Tools("a.mp4") is var v && v.Contains("Trim") && v.Contains("Compress"), Tools("a.mp4"));
        Check("audio gets Trim", Tools("a.mp3") == "Trim", Tools("a.mp3"));
        Check("PDFs get Compress, Word files don't", Tools("a.pdf").Contains("Compress") && !Tools("a.docx").Contains("Compress"), $"pdf: {Tools("a.pdf")}; docx: {Tools("a.docx")}");
        Check("a mix of photos and videos gets neither", !Tools("a.jpg", "b.mp4").Contains("Compress") && !Tools("a.jpg", "b.mp4").Contains("Trim"), Tools("a.jpg", "b.mp4"));
    }

    /// <summary>
    /// "Fit with background": the canvas is the chosen size, and the background fills what the picture
    /// doesn't: a solid colour, a gradient, or the picture itself blurred (really blurred, covering the
    /// canvas without stretching, and opaque right to the edges).
    /// </summary>
    private static async Task ResizeBackgroundChecks(ConversionQueue queue, string dir)
    {
        // 400 × 100 of 2-pixel black and white stripes: as sharp as a picture gets.
        string stripes = Path.Combine(dir, "stripes.png");
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
            for (int i = 0; i < 200; i++)
                dc.DrawRectangle(i % 2 == 0 ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.Black, null, new System.Windows.Rect(i * 2, 0, 2, 100));
        var drawn = new System.Windows.Media.Imaging.RenderTargetBitmap(400, 100, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        drawn.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(drawn));
        using (var file = File.Create(stripes))
            encoder.Save(file);

        // One row of pixels (BGRA) from an output, or null if the job failed.
        async Task<(string Detail, byte[]? Row)> RowOf(ResizeBackground background, int y)
        {
            var job = (await Run(queue, new[] { stripes }, new ResizeTo(new ResizeSpec(ResizeKind.FitWithBackground, 400, 400, background)))).Jobs[0];
            if (job.State != JobState.Succeeded)
                return ($"{job.State}: {job.Error}", null);
            var image = new System.Windows.Media.Imaging.FormatConvertedBitmap(ImageConverter.LoadOriented(job.OutputPath!), System.Windows.Media.PixelFormats.Bgra32, null, 0);
            if ((image.PixelWidth, image.PixelHeight) != (400, 400))
                return ($"{image.PixelWidth}x{image.PixelHeight}", null);
            var row = new byte[400 * 4];
            image.CopyPixels(new System.Windows.Int32Rect(0, y, 400, 1), row, row.Length, 0);
            return ("400x400", row);
        }
        // How far apart the darkest and lightest pixels of a row are (green channel), and whether all are opaque.
        static (int Contrast, bool Opaque) Measure(byte[] row)
        {
            int min = 255, max = 0;
            bool opaque = true;
            for (int i = 0; i < row.Length; i += 4)
            {
                min = Math.Min(min, row[i + 1]);
                max = Math.Max(max, row[i + 1]);
                opaque &= row[i + 3] == 255;
            }
            return (max - min, opaque);
        }

        // The picture fits as 400 × 100 in the middle; row 20 is background, row 200 is the picture.
        var solid = await RowOf(ResizeBackground.Solid(System.Windows.Media.Color.FromRgb(0x8B, 0x5C, 0xF6)), 20);
        Check("fit with background: solid colour fills the canvas",
            solid.Row is { } s && s[0] == 0xF6 && s[1] == 0x5C && s[2] == 0x8B && s[1599 - 1] == 0x8B, solid.Detail);

        var gradient = await RowOf(ResizeBackground.Gradient(System.Windows.Media.Colors.Black, System.Windows.Media.Colors.White), 20);
        Check("fit with background: gradient runs from start to end",
            gradient.Row is { } g && g[1] < 20 && g[1597] > 235, gradient.Detail + (gradient.Row is { } gr ? $", {gr[1]} to {gr[1597]}" : ""));

        var picture = await RowOf(ResizeBackground.Blurred(100), 200);
        Check("fit with background: the picture itself stays sharp",
            picture.Row is { } p && Measure(p).Contrast > 240, picture.Detail);

        var light = await RowOf(ResizeBackground.Blurred(5), 20);
        var heavy = await RowOf(ResizeBackground.Blurred(100), 20);
        var heavyEdge = await RowOf(ResizeBackground.Blurred(100), 0);
        if (light.Row is { } l && heavy.Row is { } h && heavyEdge.Row is { } e)
        {
            var (lightContrast, _) = Measure(l);
            var (heavyContrast, heavyOpaque) = Measure(h);
            Check("fit with background: a strong blur smooths the stripes away", heavyContrast < 40, $"contrast {heavyContrast} of 255");
            Check("fit with background: more blur is blurrier", lightContrast > heavyContrast + 60, $"contrast {lightContrast} at 5, {heavyContrast} at 100");
            Check("fit with background: the blur is opaque to the edges", heavyOpaque && Measure(e).Opaque, "rows 0 and 20");
        }
        else
            Check("fit with background: blurred background", false, $"{light.Detail}; {heavy.Detail}; {heavyEdge.Detail}");
    }

    /// <summary>
    /// SVGs: drawn at a useful size with their colours and transparency, edited into PNGs, refused
    /// clearly when broken, and never fetching anything they link to (a web address served here).
    /// </summary>
    private static async Task SvgChecks(ConversionQueue queue, string dir)
    {
        async Task<ConversionJob> Do(string file, Operation operation) => (await Run(queue, new[] { file }, operation)).Jobs[0];
        string Name(ConversionJob job) => job.State == JobState.Succeeded ? Path.GetFileName(job.OutputPath)! : $"{job.State}: {job.Error}";
        System.Windows.Media.Color PixelAt(string png, int x, int y)
        {
            var image = new System.Windows.Media.Imaging.FormatConvertedBitmap(ImageConverter.LoadOriented(png), System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var pixel = new byte[4];
            image.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), pixel, 4, 0);
            return System.Windows.Media.Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        }

        // A 600 × 300 logo: orange on the left, blue on the right.
        string logo = Path.Combine(dir, "logo.svg");
        File.WriteAllText(logo, "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"600\" height=\"300\" viewBox=\"0 0 600 300\">" +
            "<rect width=\"300\" height=\"300\" fill=\"#ff8a1e\"/><rect x=\"300\" width=\"300\" height=\"300\" fill=\"#3b82f6\"/></svg>");
        var logoPng = await Do(logo, new ConvertTo("png"));
        bool logoOk = logoPng.State == JobState.Succeeded && ImageConverter.ReadSize(logoPng.OutputPath!) == (600, 300);
        Check("svg -> png at its own size, colours right",
            logoOk && PixelAt(logoPng.OutputPath!, 50, 150) is { R: > 240, B: < 60 } && PixelAt(logoPng.OutputPath!, 550, 150) is { B: > 230, R: < 80 },
            logoPng.State == JobState.Succeeded ? $"{ImageConverter.ReadSize(logoPng.OutputPath!)}" : Name(logoPng));

        // A 24 px icon: drawn at 1024 px, and the area around the shape stays see-through.
        string icon = Path.Combine(dir, "star.svg");
        File.WriteAllText(icon, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" width=\"24\" height=\"24\">" +
            "<circle cx=\"12\" cy=\"12\" r=\"8\" fill=\"#222\"/></svg>");
        var iconPng = await Do(icon, new ConvertTo("png"));
        bool iconOk = iconPng.State == JobState.Succeeded && ImageConverter.ReadSize(iconPng.OutputPath!) == (1024, 1024);
        Check("small svg is drawn at 1024 px, transparent around it",
            iconOk && PixelAt(iconPng.OutputPath!, 10, 10).A == 0 && PixelAt(iconPng.OutputPath!, 512, 512) is { A: 255, R: < 60 },
            iconPng.State == JobState.Succeeded ? $"{ImageConverter.ReadSize(iconPng.OutputPath!)}" : Name(iconPng));

        var resized = await Do(icon, new ResizeTo(new ResizeSpec(ResizeKind.Fit, 256, 256)));
        Check("resizing an svg gives a png (keeps transparency)", resized.State == JobState.Succeeded && resized.OutputPath!.EndsWith(".png"), Name(resized));

        string broken = Path.Combine(dir, "broken.svg");
        File.WriteAllText(broken, "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=");
        var brokenPng = await Do(broken, new ConvertTo("png"));
        Check("broken svg fails with a readable message", brokenPng.State == JobState.Failed && brokenPng.Error!.Contains("isn't a valid SVG"), $"{brokenPng.State}: {brokenPng.Error}");

        // An SVG linking to a picture, a style and a pattern on a web address that this test serves: none
        // of them may be fetched, and the SVG still converts.
        using var listener = new System.Net.HttpListener();
        int port = new Random().Next(40000, 60000);
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        int requests = 0;
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                try
                {
                    var context = await listener.GetContextAsync();
                    Interlocked.Increment(ref requests);
                    context.Response.StatusCode = 404;
                    context.Response.Close();
                }
                catch (Exception)
                {
                    return; // Stopped.
                }
            }
        });
        string tracker = Path.Combine(dir, "tracker.svg");
        string site = $"http://127.0.0.1:{port}";
        File.WriteAllText(tracker, $"<?xml-stylesheet type=\"text/css\" href=\"{site}/pi.css\"?>" +
            "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"200\" height=\"100\">" +
            $"<style>@import url({site}/a.css); .x {{ fill: url({site}/p.svg#g) }}</style>" +
            $"<rect width=\"200\" height=\"100\" fill=\"#3b82f6\"/><rect class=\"x\" width=\"20\" height=\"20\"/>" +
            $"<image width=\"100\" height=\"100\" xlink:href=\"{site}/tracker.png\"/><image width=\"100\" height=\"100\" href=\"{site}/other.png\"/></svg>");
        var trackerPng = await Do(tracker, new ConvertTo("png"));
        await Task.Delay(500);
        listener.Stop();
        Check("svg links to the web are never fetched", trackerPng.State == JobState.Succeeded && requests == 0,
            $"{Name(trackerPng)}, {requests} request(s) made");

        var svgButtons = Formats.ActionsFor(new[] { "logo.svg" }, queue.CanHandle).Actions.Select(a => a.Label).ToList();
        Check("svg offers PNG and PDF, never SVG", svgButtons.Contains("PNG") && svgButtons.Contains("PDF") && !svgButtons.Contains("SVG"), string.Join(" ", svgButtons));
    }

    /// <summary>Average difference per colour channel between two same-sized pictures, 0 to 255.</summary>
    private static double MeanDifference(System.Windows.Media.Imaging.BitmapSource a, System.Windows.Media.Imaging.BitmapSource b)
    {
        if (a.PixelWidth != b.PixelWidth || a.PixelHeight != b.PixelHeight)
            return 255;
        byte[] Pixels(System.Windows.Media.Imaging.BitmapSource s)
        {
            var bgr = new System.Windows.Media.Imaging.FormatConvertedBitmap(s, System.Windows.Media.PixelFormats.Bgr32, null, 0);
            var bytes = new byte[bgr.PixelWidth * bgr.PixelHeight * 4];
            bgr.CopyPixels(bytes, bgr.PixelWidth * 4, 0);
            return bytes;
        }
        byte[] pa = Pixels(a), pb = Pixels(b);
        long total = 0;
        for (int i = 0; i < pa.Length; i++)
        {
            if (i % 4 != 3)
                total += Math.Abs(pa[i] - pb[i]);
        }
        return total / (pa.Length * 0.75);
    }

    /// <summary>The user's button order, hidden buttons and saved presets, as the wheel sees them.</summary>
    private static void WheelButtonChecks()
    {
        static string[] Labels(WheelAction[] actions) => actions.Select(a => a.Label).ToArray();
        bool Anything(string _, Operation __) => true;

        var size = new Preset("p1", "Web 1600", Resize: new ResizeSpec(ResizeKind.Fit, 1600, 1600));
        var small = new Preset("p2", "Under 500 KB", Compress: new CompressSpec(MaxBytes: 500 * 1024));
        var settings = new Settings { Presets = { size, small } };

        var photo = Formats.ActionsFor(new[] { "a.jpg" }, Anything, settings).Actions;
        Check("presets appear for images", Labels(photo).Contains("Web 1600") && Labels(photo).Contains("Under 500 KB"), string.Join(" ", Labels(photo)));
        var clip = Formats.ActionsFor(new[] { "a.mp4" }, Anything, settings).Actions;
        Check("only resize presets appear for videos", Labels(clip).Contains("Web 1600") && !Labels(clip).Contains("Under 500 KB"), string.Join(" ", Labels(clip)));

        // Move GIF and the resize preset to the front, hide WEBP.
        settings.ButtonLayouts["Image"] = new ButtonLayout { Order = { "gif", "preset:p1" }, Hidden = { "webp" } };
        photo = Formats.ActionsFor(new[] { "a.jpg" }, Anything, settings).Actions;
        Check("user order comes first", Labels(photo).Take(2).SequenceEqual(new[] { "GIF", "Web 1600" }), string.Join(" ", Labels(photo)));
        Check("hidden buttons are left off", !Labels(photo).Contains("WEBP"), string.Join(" ", Labels(photo)));
        string first = Labels(Formats.ActionsFor(new[] { "a.mp4" }, Anything, settings).Actions)[0];
        Check("other kinds keep the built-in order", first == "WEBM", first);

        // Even moved to the very front, a dialog button never ends up right of More.
        settings.ButtonLayouts["Image"] = new ButtonLayout { Order = { "crop", "compress", "resize" } };
        photo = Formats.ActionsFor(new[] { "a.jpg" }, Anything, settings).Actions;
        var (ring, arc) = WheelView.Layout(photo);
        bool onLeft = ring.Select((target, slot) => (target, slot))
            .Where(x => x.target >= 0 && photo[x.target].OpensDialog).All(x => x.slot is 4 or 5);
        int firstDialogInArc = arc.ToList().FindIndex(i => photo[i].OpensDialog);
        bool arcLeft = firstDialogInArc < 0 || arc.Skip(firstDialogInArc).All(i => photo[i].OpensDialog) && firstDialogInArc >= arc.Length / 2;
        Check("dialog buttons stay left of More whatever the order", onLeft && arcLeft,
            $"ring: {string.Join(" ", ring.Select(i => i >= 0 ? photo[i].Label : "More"))}; arc: {string.Join(" ", arc.Select(i => photo[i].Label))}");

        var all = Formats.AllButtonsFor(FileKind.Image, new Settings());
        Check("settings list every image button", all.Count(a => a.Kind == WheelActionKind.Convert) == 10 && all.Any(a => a.Kind == WheelActionKind.Combine),
            string.Join(" ", all.Select(a => a.Label)));

        // Settings survive a save and load, presets and layouts included.
        string json = System.Text.Json.JsonSerializer.Serialize(settings);
        var back = System.Text.Json.JsonSerializer.Deserialize<Settings>(json)!;
        Check("presets and button order are saved", back.Presets.SequenceEqual(settings.Presets) && back.ButtonLayouts["Image"].Order.SequenceEqual(settings.ButtonLayouts["Image"].Order),
            $"{back.Presets.Count} presets");
    }

    /// <summary>Share of an image's pixels that are dark (darker than mid-grey).</summary>
    private static double InkFraction(string path)
    {
        var image = new System.Windows.Media.Imaging.FormatConvertedBitmap(
            System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(path), System.Windows.Media.Imaging.BitmapCreateOptions.None,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad),
            System.Windows.Media.PixelFormats.Gray8, null, 0);
        var pixels = new byte[image.PixelWidth * image.PixelHeight];
        image.CopyPixels(pixels, image.PixelWidth, 0);
        return pixels.Count(p => p < 128) / (double)pixels.Length;
    }

    private static int PdfPages(string path)
    {
        using var document = UglyToad.PdfPig.PdfDocument.Open(path);
        return document.NumberOfPages;
    }

    private static string PdfText(string path)
    {
        using var document = UglyToad.PdfPig.PdfDocument.Open(path);
        return string.Join(" ", document.GetPages().Select(p => p.Text));
    }

    /// <summary>
    /// Saving as AVIF (FFmpeg's libaom, so on every PC with this FFmpeg) and HEIC (Windows' HEIF
    /// encoder, only where the PC has the HEVC extension: skipped elsewhere, and the button hidden).
    /// </summary>
    private static async Task HeicAvifOutputChecks(ConversionQueue queue, FfmpegConverter ffmpeg, string dir, string photo)
    {
        async Task<ConversionJob> Do(string file, Operation operation) => (await Run(queue, new[] { file }, operation)).Jobs[0];
        string Describe(ConversionJob job) => job.State == JobState.Succeeded
            ? $"{Path.GetFileName(job.OutputPath)} {ImageConverter.ReadSize(job.OutputPath!).Width}×{ImageConverter.ReadSize(job.OutputPath!).Height}, {FileSizes.Format(new FileInfo(job.OutputPath!).Length)}"
            : $"{job.State}: {job.Error}";
        bool Good(ConversionJob job, string ext, (int, int) size) =>
            job.State == JobState.Succeeded && job.OutputPath!.EndsWith("." + ext) && IsReadable(ffmpeg.FfmpegPath!, job.OutputPath!) && ImageConverter.ReadSize(job.OutputPath!) == size;
        var photoSize = ImageConverter.ReadSize(photo);

        // A 120×80 picture, its left half see-through, to check transparency survives.
        string glass = Path.Combine(dir, "glass.png");
        {
            var pixels = new byte[120 * 80 * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                bool left = (i / 4) % 120 < 60;
                pixels[i] = 200; pixels[i + 1] = 80; pixels[i + 2] = 30; pixels[i + 3] = left ? (byte)0 : (byte)255;
            }
            var source = System.Windows.Media.Imaging.BitmapSource.Create(120, 80, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, 120 * 4);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
            using var stream = File.Create(glass);
            png.Save(stream);
        }
        // Whether the decoded picture is see-through on the left and solid on the right.
        bool KeepsAlpha(string path)
        {
            var image = new System.Windows.Media.Imaging.FormatConvertedBitmap(ImageConverter.LoadOriented(path), System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var row = new byte[image.PixelWidth * 4];
            image.CopyPixels(new System.Windows.Int32Rect(0, image.PixelHeight / 2, image.PixelWidth, 1), row, row.Length, 0);
            return row[10 * 4 + 3] < 30 && row[(image.PixelWidth - 10) * 4 + 3] > 225;
        }
        // Whether the (once see-through) left side came out white.
        bool IsWhiteOnLeft(string path)
        {
            var image = new System.Windows.Media.Imaging.FormatConvertedBitmap(ImageConverter.LoadOriented(path), System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var row = new byte[image.PixelWidth * 4];
            image.CopyPixels(new System.Windows.Int32Rect(0, image.PixelHeight / 2, image.PixelWidth, 1), row, row.Length, 0);
            return row[10 * 4] > 235 && row[10 * 4 + 1] > 235 && row[10 * 4 + 2] > 235;
        }

        var buttons = Formats.ActionsFor(new[] { "photo.png" }, queue.CanHandle).Actions.Select(a => a.Label).ToList();
        Check("a PNG is offered AVIF", buttons.Contains("AVIF"), string.Join(" ", buttons));

        if (!ffmpeg.CanEncodeAvif)
        {
            Check("this FFmpeg can write AVIF (libaom)", false, ffmpeg.FfmpegPath ?? "");
        }
        else
        {
            var avif = await Do(photo, new ConvertTo("avif"));
            Check("png -> avif", Good(avif, "avif", photoSize), Describe(avif));
            var avifAlpha = await Do(glass, new ConvertTo("avif"));
            Check("avif keeps transparency", avifAlpha.State == JobState.Succeeded && KeepsAlpha(avifAlpha.OutputPath!), Describe(avifAlpha));
            var avifResized = await Do(avif.OutputPath!, new ResizeTo(new ResizeSpec(ResizeKind.Fit, 300, 300)));
            Check("a resized avif stays avif", avifResized.State == JobState.Succeeded && avifResized.OutputPath!.EndsWith(".avif"), Describe(avifResized));
        }

        if (!queue.CanHandle(photo, new ConvertTo("heic")))
        {
            Console.WriteLine("skip HEIC saving: this PC doesn't have Microsoft's HEVC extension");
        }
        else
        {
            Check("a PNG is offered HEIC here", buttons.Contains("HEIC"), string.Join(" ", buttons));
            var heic = await Do(photo, new ConvertTo("heic"));
            Check("png -> heic", Good(heic, "heic", photoSize), Describe(heic));
            // On a real photo (the noisy test pattern above is a worst case for every codec).
            var real = await Do(Path.Combine(dir, "upright.heic"), new ConvertTo("png"));
            var realHeic = await Do(real.OutputPath!, new ConvertTo("heic"));
            var realJpg = await Do(real.OutputPath!, new ConvertTo("jpg"));
            Check("a heic of a real photo is smaller than a jpg of it",
                realHeic.State == JobState.Succeeded && realJpg.State == JobState.Succeeded && new FileInfo(realHeic.OutputPath!).Length < new FileInfo(realJpg.OutputPath!).Length,
                $"heic {Describe(realHeic)}; jpg {Describe(realJpg)}");
            var heicAlpha = await Do(glass, new ConvertTo("heic"));
            Check("heic puts see-through areas on white (like jpg)", heicAlpha.State == JobState.Succeeded && IsWhiteOnLeft(heicAlpha.OutputPath!), Describe(heicAlpha));
            var heicCropped = await Do(heic.OutputPath!, new CropTo(new PixelRect(0, 0, 100, 100)));
            Check("a cropped heic stays heic", heicCropped.State == JobState.Succeeded && heicCropped.OutputPath!.EndsWith(".heic"), Describe(heicCropped));

            // A photo this big is stored as a grid of tiles, as iPhones do; without Windows' codec,
            // FFmpeg has to join them back up.
            ImageConverter.SkipWindowsDecoder = true;
            try
            {
                var tiled = await Do(heic.OutputPath!, new ConvertTo("png"));
                Check("a tiled (iPhone-style) heic reads without Windows' codec", tiled.State == JobState.Succeeded && ImageConverter.ReadSize(tiled.OutputPath!) == photoSize, Describe(tiled));
            }
            finally
            {
                ImageConverter.SkipWindowsDecoder = false;
            }
        }

        // As on a PC without the HEVC extension: no HEIC button, and edits to a HEIC come out as JPG.
        ImageConverter.SkipHeicEncoder = true;
        try
        {
            var without = Formats.ActionsFor(new[] { "photo.png" }, queue.CanHandle).Actions.Select(a => a.Label).ToList();
            Check("without the HEVC extension, no HEIC button", !without.Contains("HEIC"), string.Join(" ", without));
            string upright = Path.Combine(dir, "upright.heic");
            var resized = await Do(upright, new ResizeTo(new ResizeSpec(ResizeKind.Fit, 300, 300)));
            Check("without it, a resized heic becomes jpg", resized.State == JobState.Succeeded && resized.OutputPath!.EndsWith(".jpg"), Describe(resized));
        }
        finally
        {
            ImageConverter.SkipHeicEncoder = false;
        }
    }

    /// <summary>Settings → "Save converted files in": into the chosen folder, or next to the original when it can't be used.</summary>
    private static async Task OutputFolderChecks(ConversionQueue queue, string dir, string image)
    {
        string chosen = Path.Combine(dir, "Converted files");
        async Task<ConversionJob> Do(Operation operation) => (await Run(queue, new[] { image }, operation)).Jobs[0];
        string Where(ConversionJob job) => job.State == JobState.Succeeded ? job.OutputPath! : $"{job.State}: {job.Error}";

        OutputPaths.SaveTo = chosen;
        try
        {
            var first = await Do(new ConvertTo("tiff"));
            Check("save to a chosen folder (made if it's missing)",
                first.State == JobState.Succeeded && Path.GetDirectoryName(first.OutputPath) == chosen && File.Exists(first.OutputPath), Where(first));
            var second = await Do(new ConvertTo("tiff"));
            Check("the chosen folder never overwrites: pic (1).tiff", Path.GetFileName(second.OutputPath) == "pic (1).tiff" && Path.GetDirectoryName(second.OutputPath) == chosen, Where(second));
            var resized = await Do(new ResizeTo(new ResizeSpec(ResizeKind.Fit, 50, 50)));
            Check("edits go to the chosen folder too", Path.GetDirectoryName(resized.OutputPath) == chosen, Where(resized));
            var pdf = await Do(new ConvertTo("pdf"));
            Check("so do PDFs", Path.GetDirectoryName(pdf.OutputPath) == chosen, Where(pdf));
            Check("the chosen folder holds only results (no leftovers from checking it)",
                Directory.GetFiles(chosen).All(f => !Path.GetFileName(f).StartsWith(".circularity-")), string.Join(", ", Directory.GetFiles(chosen).Select(Path.GetFileName)));

            // A "folder" inside a file can't exist, like a drive that's been unplugged.
            OutputPaths.SaveTo = Path.Combine(image, "nowhere");
            var fallback = await Do(new ConvertTo("tiff"));
            Check("a folder that can't be used falls back to next to the original",
                fallback.State == JobState.Succeeded && Path.GetDirectoryName(fallback.OutputPath) == dir, Where(fallback));
        }
        finally
        {
            OutputPaths.SaveTo = null;
        }
    }

    /// <summary>
    /// A watched folder end to end: a picture copied in is converted, and the result, written into the same
    /// folder, isn't picked up and converted again.
    /// </summary>
    private static async Task WatchedFolderChecks(ConversionQueue queue, string dir, string image)
    {
        string watched = Path.Combine(dir, "watched");
        Directory.CreateDirectory(watched);
        var arrivals = new System.Collections.Concurrent.ConcurrentQueue<IReadOnlyList<string>>();
        var converted = new TaskCompletionSource<ConversionBatch>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = new FolderWatcher(OutputPaths.IsProduced, batchDelay: TimeSpan.FromMilliseconds(500));
        watcher.FilesArrived += async (_, files) =>
        {
            arrivals.Enqueue(files);
            converted.TrySetResult(await Run(queue, files, new ConvertTo("jpg")));
        };
        watcher.Update(new[] { new WatchedFolder("smoke", watched, "jpg") });

        string copied = Path.Combine(watched, "dropped.png");
        File.Copy(image, copied);
        ConversionBatch? batch = null;
        try
        {
            batch = await converted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
        }
        var job = batch?.Jobs.SingleOrDefault();
        Check("watched folder: a new picture is converted",
            job is { State: JobState.Succeeded } && Path.GetDirectoryName(job.OutputPath) == watched && job.OutputPath!.EndsWith(".jpg"),
            job == null ? "nothing arrived" : $"{job.State}: {job.OutputPath ?? job.Error}");

        await Task.Delay(3000);
        Check("watched folder: its own result isn't converted again",
            arrivals.Count == 1 && arrivals.Single().SequenceEqual(new[] { copied }),
            string.Join("; ", arrivals.Select(a => string.Join(", ", a.Select(Path.GetFileName)))));
    }

    private static async Task<ConversionBatch> Run(ConversionQueue queue, IReadOnlyList<string> files, Operation operation)
    {
        var finished = new TaskCompletionSource<ConversionBatch>(TaskCreationOptions.RunContinuationsAsynchronously);
        ConversionBatch? mine = null;
        void OnFinished(ConversionBatch batch)
        {
            // The batch can finish inside Enqueue (unsupported files), before `mine` is assigned.
            if (mine == null || batch == mine)
                finished.TrySetResult(batch);
        }

        queue.BatchFinished += OnFinished;
        try
        {
            mine = queue.Enqueue(files, operation);
            if (mine.Jobs.All(j => j.IsFinished))
                return mine;
            return await finished.Task.WaitAsync(TimeSpan.FromMinutes(2));
        }
        finally
        {
            queue.BatchFinished -= OnFinished;
        }
    }

    private static void Check(string name, bool passed, string detail)
    {
        Results.Add((name, passed, detail));
        Console.WriteLine(passed ? $"ok   {name}" : $"FAIL {name}  ({detail})");
    }

    /// <summary>True if FFmpeg can decode the whole file without errors.</summary>
    private static bool IsReadable(string ffmpegPath, string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length == 0)
            return false;
        return RunProcess(ffmpegPath, "-v", "error", "-i", path, "-f", "null", "-").ExitCode == 0;
    }

    private static void Ffmpeg(string ffmpegPath, params string[] args)
    {
        var result = RunProcess(ffmpegPath, new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(args).ToArray());
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Couldn't generate sample file: {result.Error}");
    }

    private static (int ExitCode, string Error) RunProcess(string exe, params string[] args)
    {
        var startInfo = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string arg in args)
            startInfo.ArgumentList.Add(arg);
        using var process = Process.Start(startInfo)!;
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, error);
    }
}
