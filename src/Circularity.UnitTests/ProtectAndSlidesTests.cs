using System;
using System.IO;
using System.Linq;
using Circularity;
using Circularity.Engine;
using Xunit;

namespace Circularity.UnitTests;

public class ProtectAndSlidesTests
{
    private static Func<string, Operation, bool> FakeDocumentQueue(
        bool isLockedPdf = false,
        bool canConvertToPdf = true,
        bool hasQpdf = true,
        bool hasSlides = true) => (file, op) =>
    {
        string ext = Formats.NormalizedExtension(file);
        return op switch
        {
            UnlockPdf => hasQpdf && ext == "pdf" && isLockedPdf,
            ProtectPdf => hasQpdf && ((ext == "pdf" && !isLockedPdf) || (ext != "pdf" && Formats.KindOf(file) == FileKind.Document && canConvertToPdf)),
            ConvertTo { Target: "png" or "jpg" } when ext is "pptx" or "ppt" or "odp" or "key" => hasSlides && canConvertToPdf,
            ConvertTo { Target: "png" or "jpg" or "txt" } or CompressTo => ext == "pdf",
            CombineIntoPdf combine => combine.Files.All(f => Formats.NormalizedExtension(f) == "pdf" || Formats.KindOf(f) == FileKind.Image),
            ConvertTo { Target: "pdf" } => canConvertToPdf && ext != "pdf",
            ConvertTo => canConvertToPdf,
            _ => false,
        };
    };

    [Fact]
    public void UnlockedPdf_OffersConvertCompressAndProtect_NotUnlock()
    {
        var (_, actions) = Formats.ActionsFor(new[] { "report.pdf" }, FakeDocumentQueue(isLockedPdf: false));
        var ids = actions.Select(a => a.Id).ToArray();

        Assert.Contains("png", ids);
        Assert.Contains("jpg", ids);
        Assert.Contains("txt", ids);
        Assert.Contains("compress", ids);
        Assert.Contains("protect", ids);
        Assert.DoesNotContain("unlock", ids);
    }

    [Fact]
    public void LockedPdf_OffersOnlyUnlock()
    {
        var (_, single) = Formats.ActionsFor(new[] { "secret.pdf" }, FakeDocumentQueue(isLockedPdf: true));
        Assert.Equal(new[] { "unlock" }, single.Select(a => a.Id).ToArray());

        var (_, multiple) = Formats.ActionsFor(new[] { "secret1.pdf", "secret2.pdf" }, FakeDocumentQueue(isLockedPdf: true));
        Assert.Equal(new[] { "unlock" }, multiple.Select(a => a.Id).ToArray());
    }

    [Fact]
    public void ConvertibleDocuments_OfferProtect_NotUnlockOrCompress()
    {
        foreach (string file in new[] { "doc.docx", "sheet.xlsx", "notes.md", "page.html", "readme.txt", "deck.pptx" })
        {
            var (_, actions) = Formats.ActionsFor(new[] { file }, FakeDocumentQueue(canConvertToPdf: true));
            var ids = actions.Select(a => a.Id).ToArray();
            Assert.Contains("protect", ids);
            Assert.DoesNotContain("unlock", ids);
            Assert.DoesNotContain("compress", ids);
        }
    }

    [Fact]
    public void DocumentWithoutPdfConverter_DoesNotOfferProtect()
    {
        var (_, actions) = Formats.ActionsFor(new[] { "doc.docx" }, FakeDocumentQueue(canConvertToPdf: false));
        Assert.DoesNotContain("protect", actions.Select(a => a.Id));
    }

    [Fact]
    public void Presentations_OfferPngAndJpgSlides()
    {
        foreach (string file in new[] { "deck.pptx", "deck.ppt", "deck.odp", "deck.key" })
        {
            var (_, actions) = Formats.ActionsFor(new[] { file }, FakeDocumentQueue());
            var ids = actions.Select(a => a.Id).ToArray();
            Assert.Contains("pdf", ids);
            Assert.Contains("png", ids);
            Assert.Contains("jpg", ids);
        }
    }

    [Fact]
    public void ProtectAndUnlock_AreDialogTools_AndAppearInDocumentSettingsButtons()
    {
        var all = Formats.AllButtonsFor(FileKind.Document, new Settings());
        var protect = Assert.Single(all, a => a.Kind == WheelActionKind.Protect);
        var unlock = Assert.Single(all, a => a.Kind == WheelActionKind.Unlock);

        Assert.True(protect.OpensDialog);
        Assert.True(unlock.OpensDialog);
        Assert.Equal("protect", protect.Id);
        Assert.Equal("unlock", unlock.Id);
        Assert.Equal("\uE72E", protect.Glyph);
        Assert.Equal("\uE785", unlock.Glyph);
    }

    [Fact]
    public void DocumentFormats_StayWithinSixteenWheelButtons()
    {
        int maxWheel = WheelView.MaxRingButtons - 1 + WheelView.MaxArcButtons;
        foreach (string file in new[] { "a.pdf", "a.docx", "a.doc", "a.pptx", "a.ppt", "a.odp", "a.key", "a.xlsx", "a.md" })
        {
            var (_, actions) = Formats.ActionsFor(new[] { file, file }, FakeDocumentQueue());
            Assert.True(actions.Length <= maxWheel, $"{file} had {actions.Length} actions (max {maxWheel}).");
        }
    }

    [Fact]
    public void ProtectAndUnlock_NeverSuitWatchedFolders()
    {
        Assert.False(Formats.Suits("report.pdf", new ProtectPdf("pw"), null));
        Assert.False(Formats.Suits("report.pdf", new UnlockPdf("pw"), null));
        Assert.False(Formats.Suits("report.docx", new ProtectPdf("pw"), null));
    }

    [Fact]
    public void PasswordOperations_NeverExposePasswordInToStringOrDescribe()
    {
        const string secret = "SuperSecret-99!\"café秘密";
        var protect = new ProtectPdf(secret);
        var unlock = new UnlockPdf(secret);

        Assert.Equal("protected", protect.NameSuffix);
        Assert.Equal("unlocked", unlock.NameSuffix);
        Assert.Equal("Protect", protect.Describe());
        Assert.Equal("Unlock", unlock.Describe());
        Assert.DoesNotContain(secret, protect.ToString());
        Assert.DoesNotContain(secret, unlock.ToString());
        Assert.DoesNotContain(secret, protect.Describe());
        Assert.DoesNotContain(secret, unlock.Describe());
    }

    [Theory]
    [InlineData("line1\nline2")]
    [InlineData("line1\rline2")]
    [InlineData("line1\r\nline2")]
    [InlineData("\n")]
    public void Qpdf_ValidateArguments_RejectsLineBreaksWithoutLeakingValue(string badArg)
    {
        var ex = Assert.Throws<ArgumentException>(() => Qpdf.ValidateArguments(new[] { "--password=" + badArg }));
        Assert.DoesNotContain(badArg, ex.Message);
    }

    [Fact]
    public void Qpdf_ValidateArguments_AcceptsQuotesAccentsAndUnicode()
    {
        Qpdf.ValidateArguments(new[]
        {
            "--encrypt",
            "--user-password=p@ss \"quote\" 'apos' café 秘密",
            "--bits=256",
            "--",
            @"C:\temp\-weird's café.pdf",
            @"C:\temp\out.pdf",
        });
    }

    [Fact]
    public void Qpdf_Locate_FollowsPriorityOrder()
    {
        string root = Path.Combine(Path.GetTempPath(), "CircularityQpdfLocate-" + Guid.NewGuid().ToString("N"));
        try
        {
            string envDir = Path.Combine(root, "env");
            string appDir = Path.Combine(root, "repo", "src", "Circularity", "bin", "Debug", "net10");
            string bundledDir = Path.Combine(appDir, "qpdf");
            string devOutDir = Path.Combine(root, "repo", "build", "qpdf", "out");
            string pathDir = Path.Combine(root, "onpath");

            Directory.CreateDirectory(envDir);
            Directory.CreateDirectory(bundledDir);
            Directory.CreateDirectory(devOutDir);
            Directory.CreateDirectory(pathDir);

            string envExe = Path.Combine(envDir, "qpdf.exe");
            string bundledExe = Path.Combine(bundledDir, "qpdf.exe");
            string devExe = Path.Combine(devOutDir, "qpdf.exe");
            string pathExe = Path.Combine(pathDir, "qpdf.exe");

            File.WriteAllText(envExe, "");
            File.WriteAllText(bundledExe, "");
            File.WriteAllText(devExe, "");
            File.WriteAllText(pathExe, "");

            // 1. QPDF_PATH wins over everything.
            Assert.Equal(envExe, Qpdf.Locate(appDir, envExe, pathDir));

            // 2. <app>\qpdf\qpdf.exe wins over dev build and PATH.
            Assert.Equal(bundledExe, Qpdf.Locate(appDir, null, pathDir));

            // 3. Dev build build\qpdf\out\qpdf.exe found by walking up wins over PATH.
            File.Delete(bundledExe);
            Assert.Equal(devExe, Qpdf.Locate(appDir, null, pathDir));

            // 4. PATH wins when no bundled or dev copy exists.
            File.Delete(devExe);
            Assert.Equal(pathExe, Qpdf.Locate(appDir, null, pathDir));

            // 5. Nothing found returns null.
            File.Delete(pathExe);
            Assert.Null(Qpdf.Locate(appDir, null, pathDir));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SlidesConverter_RespectsKeynoteHeaderCheck()
    {
        string dir = Path.Combine(Path.GetTempPath(), "CircularitySlidesKey-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            string fakeKey = Path.Combine(dir, "id_rsa.key");
            string realKey = Path.Combine(dir, "deck.key");
            File.WriteAllText(fakeKey, "-----BEGIN OPENSSH PRIVATE KEY-----");
            File.WriteAllBytes(realKey, new byte[] { 0x50, 0x4B, 0x03, 0x04, 0, 0, 0, 0 });

            var fakeInstall = new LibreOfficeInstallation("C:\\soffice.exe", "C:\\soffice.com", "24.8");
            var lo = new LibreOfficeConverter(enabled: true, find: _ => fakeInstall);
            var slides = new SlidesConverter(new IConverter[] { lo });

            Assert.False(slides.CanHandle(fakeKey, new ConvertTo("png")));
            Assert.True(slides.CanHandle(realKey, new ConvertTo("png")));
            Assert.True(slides.CanHandle(realKey, new ConvertTo("jpg")));
            Assert.False(slides.CanHandle(realKey, new ConvertTo("webp")));
            Assert.False(slides.CanHandle("report.docx", new ConvertTo("png")));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
