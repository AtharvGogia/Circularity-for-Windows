using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Circularity;
using Circularity.Engine;
using Xunit;

namespace Circularity.UnitTests;

public sealed class OcrTests
{
    // --- Locator ---

    [Fact]
    public void Locator_ChosenPathWinsOverCandidates()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"D:\Portable\Tesseract\tesseract.exe",
            @"C:\Program Files\Tesseract-OCR\tesseract.exe",
        };

        var found = Tesseract.FindIn(
            @"D:\Portable\Tesseract\tesseract.exe",
            new[] { @"C:\Program Files\Tesseract-OCR\tesseract.exe" },
            existing.Contains,
            _ => "5.5.3");

        Assert.NotNull(found);
        Assert.Equal(@"D:\Portable\Tesseract\tesseract.exe", found.ExePath);
        Assert.Equal("5.5.3", found.Version);
    }

    [Fact]
    public void Locator_FallsBackToCandidates_WhenChosenPathIsMissing()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Program Files\Tesseract-OCR\tesseract.exe",
        };

        var found = Tesseract.FindIn(
            @"D:\Gone\tesseract.exe",
            new[] { @"C:\Program Files\Tesseract-OCR\tesseract.exe" },
            existing.Contains,
            _ => "5.5.3");

        Assert.NotNull(found);
        Assert.Equal(@"C:\Program Files\Tesseract-OCR\tesseract.exe", found.ExePath);
    }

    [Theory]
    [InlineData(@"\\server\share\Tesseract-OCR\tesseract.exe")]
    [InlineData(@"tesseract.exe")]
    [InlineData(@"..\Tesseract-OCR\tesseract.exe")]
    [InlineData(@"C:\Windows\System32\notepad.exe")]
    [InlineData("")]
    [InlineData("   ")]
    public void Locator_RejectsRelativeUncAndOtherExecutables(string candidate)
    {
        Assert.False(Tesseract.IsValidChosenPath(candidate, _ => true));
        Assert.Null(Tesseract.FindIn(candidate, new[] { candidate }, _ => true, _ => "5.5.3"));
    }

    [Fact]
    public void Locator_ReturnsNullWhenNoTesseractExists()
    {
        var found = Tesseract.FindIn(
            @"C:\Program Files\Tesseract-OCR\tesseract.exe",
            new[] { @"C:\Program Files\Tesseract-OCR\tesseract.exe" },
            _ => false,
            _ => "5.5.3");

        Assert.Null(found);
    }

    [Theory]
    [InlineData("tesseract v5.5.3.20260724\n leptonica-1.87.0\n", "5.5.3")]
    [InlineData("tesseract 5.4.0\n", "5.4.0")]
    [InlineData("tesseract v5.3.1.1", "5.3.1.1")]
    [InlineData("", null)]
    [InlineData("not a version", null)]
    public void ParseVersionOutput_CleansBuildDatesAndPrefix(string output, string? expected)
    {
        Assert.Equal(expected, Tesseract.ParseVersionOutput(output));
    }

    // --- --list-langs parsing ---

    [Fact]
    public void ParseListLangs_SkipsHeaderOsdAndScripts_AndDetectsOsd()
    {
        string raw = """
            List of available languages in "C:\Program Files\Tesseract-OCR/tessdata/" (7):
            fra
            eng
            osd
            deu
            script/Latin
            script\Arabic
            chi_sim
            """;

        var parsed = Tesseract.ParseListLangs(raw);

        Assert.True(parsed.HasOsd);
        Assert.Equal(new[] { "chi_sim", "deu", "eng", "fra" }, parsed.Codes);
    }

    [Fact]
    public void ParseListLangs_WithoutOsd_ReportsHasOsdFalse()
    {
        string raw = "List of available languages in \"C:/tessdata\" (2):\neng\nhin\n";

        var parsed = Tesseract.ParseListLangs(raw);

        Assert.False(parsed.HasOsd);
        Assert.Equal(new[] { "eng", "hin" }, parsed.Codes);
    }

    [Fact]
    public void ParseListLangs_EmptyOrHeaderOnly_ReturnsEmpty()
    {
        Assert.Empty(Tesseract.ParseListLangs("").Codes);
        Assert.Empty(Tesseract.ParseListLangs("List of available languages (0):").Codes);
    }

    // --- Language choice, fallback and display names ---

    [Fact]
    public void ResolveLanguages_KeepsInstalledSaved_AndIgnoresRemovedOnes()
    {
        var installed = new[] { "deu", "eng", "fra" };
        var saved = new[] { "eng", "jpn", "deu", "eng" };

        var resolved = Tesseract.ResolveLanguages(saved, installed);

        Assert.Equal(new[] { "eng", "deu" }, resolved);
        Assert.Equal("eng+deu", Tesseract.JoinLanguages(resolved));
    }

    [Fact]
    public void ResolveLanguages_UsesPreferredCultureThenEngThenFirstInstalled()
    {
        // Preferred culture installed (German).
        Assert.Equal(
            new[] { "deu" },
            Tesseract.ResolveLanguages(null, new[] { "deu", "eng", "fra" }, new[] { new CultureInfo("de-DE") }));

        // Preferred culture maps Chinese Simplified and Traditional.
        Assert.Equal(
            new[] { "chi_sim" },
            Tesseract.ResolveLanguages(null, new[] { "chi_sim", "chi_tra", "eng" }, new[] { new CultureInfo("zh-CN") }));
        Assert.Equal(
            new[] { "chi_tra" },
            Tesseract.ResolveLanguages(null, new[] { "chi_sim", "chi_tra", "eng" }, new[] { new CultureInfo("zh-TW") }));

        // Preferred culture not installed -> falls back to eng.
        Assert.Equal(
            new[] { "eng" },
            Tesseract.ResolveLanguages(null, new[] { "deu", "eng" }, new[] { new CultureInfo("ja-JP") }));

        // Neither preferred nor eng installed -> falls back to first installed.
        Assert.Equal(
            new[] { "deu" },
            Tesseract.ResolveLanguages(new[] { "gone" }, new[] { "deu", "fra" }, new[] { new CultureInfo("ja-JP") }));

        // Nothing installed -> empty.
        Assert.Empty(Tesseract.ResolveLanguages(new[] { "eng" }, Array.Empty<string>()));
    }

    [Theory]
    [InlineData("eng", "English")]
    [InlineData("deu", "German")]
    [InlineData("chi_sim", "Chinese (Simplified)")]
    [InlineData("chi_tra", "Chinese (Traditional)")]
    [InlineData("hin", "Hindi")]
    [InlineData("xyz_custom", "xyz_custom")]
    public void LanguageDisplayName_MapsKnownCodesAndFallsBackToCode(string code, string expected)
    {
        Assert.Equal(expected, Tesseract.LanguageDisplayName(code));
    }

    // --- Argument building & DPI scaling ---

    [Fact]
    public void BuildArguments_SelectsPsm1WithOsd_Psm3WithoutOsd_AndPdfFlags()
    {
        Assert.Equal(
            new[] { "page.png", "out", "-l", "eng+deu", "--psm", "1", "--dpi", "300", "txt" },
            OcrConverter.BuildArguments("page.png", "out", "eng+deu", hasOsd: true, dpi: 300, searchablePdf: false));

        Assert.Equal(
            new[] { "page.png", "out", "-l", "eng", "--psm", "3", "--dpi", "300", "txt" },
            OcrConverter.BuildArguments("page.png", "out", "eng", hasOsd: false, dpi: 300, searchablePdf: false));

        Assert.Equal(
            new[] { "r0.png", "t0", "-l", "eng", "--psm", "1", "--dpi", "250", "-c", "textonly_pdf=1", "pdf" },
            OcrConverter.BuildArguments("r0.png", "t0", "eng", hasOsd: true, dpi: 250, searchablePdf: true));
    }

    [Fact]
    public void ComputeDpiRenderSize_Keeps300DpiForNormalPages_AndCapsHugePages()
    {
        // Standard US Letter (612 × 792 pt): 2550 × 3300 at 300 dpi (under 5000).
        var letter = PdfiumDocument.ComputeDpiRenderSize(612, 792, 300, 5000);
        Assert.Equal((2550, 3300, 300), letter);

        // Large poster (1440 × 2160 pt): would be 9000 px at 300 dpi -> lowered to 166 dpi, <= 5000 px.
        var poster = PdfiumDocument.ComputeDpiRenderSize(1440, 2160, 300, 5000);
        Assert.True(Math.Max(poster.Width, poster.Height) <= 5000);
        Assert.True(poster.EffectiveDpi < 300);
        // Physical size implied by pixels / effectiveDpi stays faithful to the page points.
        Assert.InRange(poster.Height * 72.0 / poster.EffectiveDpi, 2155, 2165);
    }

    // --- Text clean-up and readable-text check ---

    [Fact]
    public void CleanUpText_NormalisesCrlfFormFeedsAndTrailingBlanks()
    {
        Assert.Equal("Hello\r\nWorld", OcrConverter.CleanUpText("Hello   \nWorld\t\n\f"));
        Assert.Equal("Page one\r\n\r\nPage two", OcrConverter.CleanUpText("Page one\n\fPage two\n\f"));
        Assert.Equal("Line 1\r\n\r\nLine 2", OcrConverter.CleanUpText("\r\n\r\nLine 1  \r\n\n\f\n\nLine 2\t\r\n\r\n"));
        Assert.Equal("", OcrConverter.CleanUpText("\f  \t \r\n "));
        Assert.Equal("", OcrConverter.CleanUpText(""));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   \r\n\t ", false)]
    [InlineData("... --- !!", false)]
    [InlineData("ab", false)]
    [InlineData("abc", true)]
    [InlineData("123", true)]
    [InlineData("Hello world", true)]
    [InlineData("日本語", true)]
    public void HasReadableText_RequiresAtLeastThreeLettersOrDigits(string text, bool expected)
    {
        Assert.Equal(expected, OcrConverter.HasReadableText(text));
    }

    // --- CanHandle & Formats with / without Tesseract ---

    private static OcrConverter FakeOcr(bool enabled = true, bool found = true, bool hasLangs = true, bool hasQpdf = true, bool lockedPdf = false) => new(
        enabled: enabled,
        find: _ => found ? new TesseractInstallation(@"C:\Tesseract\tesseract.exe", "5.5.3") : null,
        listLanguages: _ => hasLangs ? new TesseractLanguages(new[] { "eng" }, HasOsd: true) : TesseractLanguages.Empty,
        isQpdfAvailable: () => hasQpdf,
        needsPassword: _ => lockedPdf);

    [Fact]
    public void CanHandle_RespectsEnabledFoundLanguagesQpdfAndLockedPdfs()
    {
        var ocr = FakeOcr();
        Assert.True(ocr.CanHandle("photo.png", new ConvertTo("txt")));
        Assert.True(ocr.CanHandle("photo.heic", new ConvertTo("txt")));
        Assert.True(ocr.CanHandle("icon.svg", new ConvertTo("txt")));
        Assert.False(ocr.CanHandle("report.pdf", new ConvertTo("txt"))); // PdfConverter owns pdf -> txt
        Assert.True(ocr.CanHandle("scan.pdf", new MakeSearchable()));
        Assert.False(ocr.CanHandle("doc.docx", new MakeSearchable()));
        Assert.False(ocr.CanHandle("photo.png", new MakeSearchable()));

        Assert.False(FakeOcr(enabled: false).CanHandle("photo.png", new ConvertTo("txt")));
        Assert.False(FakeOcr(found: false).CanHandle("photo.png", new ConvertTo("txt")));
        Assert.False(FakeOcr(hasLangs: false).CanHandle("photo.png", new ConvertTo("txt")));
        Assert.False(FakeOcr(hasQpdf: false).CanHandle("scan.pdf", new MakeSearchable()));
        Assert.False(FakeOcr(lockedPdf: true).CanHandle("locked.pdf", new MakeSearchable()));

        // Live Configure toggles availability without restarting.
        ocr.Configure(enabled: false, chosenPath: null, languages: null);
        Assert.False(ocr.CanHandle("photo.png", new ConvertTo("txt")));
        Assert.False(ocr.CanHandle("scan.pdf", new MakeSearchable()));
        ocr.Configure(enabled: true, chosenPath: null, languages: new[] { "eng" });
        Assert.True(ocr.CanHandle("photo.png", new ConvertTo("txt")));
        Assert.True(ocr.CanHandle("scan.pdf", new MakeSearchable()));
    }

    [Fact]
    public void Formats_WithAndWithoutTesseract_AndWatchedFolders()
    {
        var ocrOn = FakeOcr(enabled: true, found: true);
        var ocrOff = FakeOcr(enabled: false, found: false);

        bool QueueCanHandle(OcrConverter ocr, string file, Operation op) =>
            ocr.CanHandle(file, op)
            || (Formats.KindOf(file) == FileKind.Image && op is ConvertTo { Target: not "txt" } or ResizeTo or CropTo or CompressTo)
            || (Formats.NormalizedExtension(file) == "pdf" && op is ConvertTo { Target: "png" or "jpg" or "txt" } or CompressTo or ArrangePages or ProtectPdf);

        // Without Tesseract: nothing new shows on the wheel.
        var (_, imgWithout) = Formats.ActionsFor(new[] { "photo.jpg" }, (f, op) => QueueCanHandle(ocrOff, f, op));
        Assert.DoesNotContain("txt", imgWithout.Select(a => a.Id));
        var (_, pdfWithout) = Formats.ActionsFor(new[] { "scan.pdf" }, (f, op) => QueueCanHandle(ocrOff, f, op));
        Assert.DoesNotContain("searchable", pdfWithout.Select(a => a.Id));

        // With Tesseract: image gets TXT after the first five common formats (doesn't push them off the ring).
        var (_, imgWith) = Formats.ActionsFor(new[] { "photo.png" }, (f, op) => QueueCanHandle(ocrOn, f, op));
        var imgTargets = imgWith.Where(a => a.Kind == WheelActionKind.Convert).Select(a => a.Target).ToArray();
        Assert.Equal(new[] { "jpg", "webp", "pdf", "gif" }, imgTargets.Take(4).ToArray());
        var txtButton = Assert.Single(imgWith, a => a.Id == "txt");
        Assert.Equal("TXT", txtButton.Label);
        Assert.True(Array.IndexOf(imgTargets, "txt") >= 5);

        // With Tesseract: PDF gets Searchable (non-dialog, runs straight away); docx does not.
        var (_, pdfWith) = Formats.ActionsFor(new[] { "scan.pdf" }, (f, op) => QueueCanHandle(ocrOn, f, op));
        var searchable = Assert.Single(pdfWith, a => a.Kind == WheelActionKind.Searchable);
        Assert.Equal("Searchable", searchable.Label);
        Assert.Equal("searchable", searchable.Id);
        Assert.False(searchable.OpensDialog);
        Assert.Equal(Glyphs.Searchable, searchable.Glyph);

        var (_, docxPermissive) = Formats.ActionsFor(new[] { "report.docx" }, (_, _) => true);
        Assert.DoesNotContain("searchable", docxPermissive.Select(a => a.Id));

        // Watched folders allow image -> txt, keep AllTargets deduplicated, and exclude MakeSearchable.
        Assert.True(Formats.Suits("photo.png", new ConvertTo("txt"), preset: null));
        Assert.False(Formats.Suits("scan.pdf", new MakeSearchable(), preset: null));
        Assert.Equal(1, Formats.AllTargets.Count(t => t == "txt"));
        Assert.Equal(Formats.AllTargets.Count, Formats.AllTargets.Distinct().Count());
    }

    // --- Settings persistence ---

    [Fact]
    public void Settings_TextRecognitionDefaultsAndRoundTrip()
    {
        var fresh = new Settings();
        Assert.True(fresh.UseTextRecognition);
        Assert.Null(fresh.TesseractPath);
        Assert.Empty(fresh.TextRecognitionLanguages);

        var loaded = Settings.FromJson("""
            {
              "Version": 2,
              "UseTextRecognition": false,
              "TesseractPath": "  C:\\Tesseract\\tesseract.exe  ",
              "TextRecognitionLanguages": [" eng ", "deu", "ENG", "", "  "]
            }
            """);
        Assert.False(loaded.UseTextRecognition);
        Assert.Equal(@"C:\Tesseract\tesseract.exe", loaded.TesseractPath);
        Assert.Equal(new[] { "eng", "deu" }, loaded.TextRecognitionLanguages);

        var blankPath = Settings.FromJson("""{"Version": 2, "TesseractPath": "   "}""");
        Assert.Null(blankPath.TesseractPath);

        var copy = loaded.Clone();
        loaded.UseTextRecognition = true;
        loaded.TesseractPath = null;
        loaded.TextRecognitionLanguages.Clear();
        Assert.False(copy.UseTextRecognition);
        Assert.Equal(@"C:\Tesseract\tesseract.exe", copy.TesseractPath);
        Assert.Equal(new[] { "eng", "deu" }, copy.TextRecognitionLanguages);
    }
}
