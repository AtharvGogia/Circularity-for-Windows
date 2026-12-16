using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Circularity;
using Circularity.Engine;
using Xunit;

namespace Circularity.UnitTests;

public sealed class LibreOfficeTests : IDisposable
{
    private static readonly byte[] ZipMagic = { 0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00 };
    private static readonly byte[] OleMagic = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };
    private static readonly byte[] RtfBytes = "{\\rtf1\\ansi hello}"u8.ToArray();

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"CircularityLoTests-{Guid.NewGuid():N}");

    public LibreOfficeTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string WriteBytes(string name, byte[] bytes)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private string WriteZip(string name, params (string Entry, string Content)[] entries)
    {
        string path = Path.Combine(_dir, name);
        using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (entryName, content) in entries)
        {
            var entry = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
        return path;
    }

    // --- Locator ---

    [Fact]
    public void Locator_ChosenPathWinsOverCandidates_AndPrefersSofficeCom()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"D:\Portable\LibreOffice\program\soffice.exe",
            @"D:\Portable\LibreOffice\program\soffice.com",
            @"C:\Program Files\LibreOffice\program\soffice.exe",
        };

        var found = LibreOffice.FindIn(
            @"D:\Portable\LibreOffice\program\soffice.exe",
            new[] { @"C:\Program Files\LibreOffice\program\soffice.exe" },
            existing.Contains,
            _ => "26.8.3.1");

        Assert.NotNull(found);
        Assert.Equal(@"D:\Portable\LibreOffice\program\soffice.exe", found.ExePath);
        Assert.Equal(@"D:\Portable\LibreOffice\program\soffice.com", found.RunnerPath);
        Assert.Equal("26.8.3.1", found.Version);
    }

    [Fact]
    public void Locator_FallsBackToSofficeExe_WhenSofficeComIsMissing()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Program Files\LibreOffice\program\soffice.exe",
        };

        var found = LibreOffice.FindIn(
            null,
            new[] { @"C:\Program Files\LibreOffice\program\soffice.exe" },
            existing.Contains,
            _ => "26.8.0.0");

        Assert.NotNull(found);
        Assert.Equal(@"C:\Program Files\LibreOffice\program\soffice.exe", found.ExePath);
        Assert.Equal(@"C:\Program Files\LibreOffice\program\soffice.exe", found.RunnerPath);
    }

    [Fact]
    public void Locator_FallsBackToCandidates_WhenChosenPathIsMissing()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Program Files\LibreOffice\program\soffice.exe",
        };

        var found = LibreOffice.FindIn(
            @"D:\Gone\soffice.exe",
            new[] { @"C:\Program Files\LibreOffice\program\soffice.exe" },
            existing.Contains,
            _ => null);

        Assert.NotNull(found);
        Assert.Equal(@"C:\Program Files\LibreOffice\program\soffice.exe", found.ExePath);
    }

    [Theory]
    [InlineData(@"\\server\share\LibreOffice\soffice.exe")]
    [InlineData(@"soffice.exe")]
    [InlineData(@"..\LibreOffice\soffice.exe")]
    [InlineData(@"C:\Windows\System32\notepad.exe")]
    [InlineData("")]
    [InlineData("   ")]
    public void Locator_RejectsRelativeUncAndOtherExecutables(string candidate)
    {
        Assert.False(LibreOffice.IsValidChosenPath(candidate, _ => true));

        var found = LibreOffice.FindIn(candidate, new[] { candidate }, _ => true, _ => "1.0");
        Assert.Null(found);
    }

    [Fact]
    public void Locator_ReturnsNullWhenNoSofficeExists()
    {
        var found = LibreOffice.FindIn(
            @"C:\Program Files\LibreOffice\program\soffice.exe",
            new[] { @"C:\Program Files\LibreOffice\program\soffice.exe" },
            _ => false,
            _ => "26.8");

        Assert.Null(found);
    }

    // --- CanHandle ---

    private static LibreOfficeConverter FakeConverter(bool enabled = true, bool found = true) => new(
        enabled: enabled,
        profileFolder: Path.GetTempPath(),
        find: _ => found ? new LibreOfficeInstallation(@"C:\LO\soffice.exe", @"C:\LO\soffice.com", "26.8") : null);

    [Theory]
    [InlineData("a.docx", "pdf", true)]
    [InlineData("a.docx", "txt", true)]
    [InlineData("a.docx", "odt", true)]
    [InlineData("a.docx", "rtf", true)]
    [InlineData("a.docx", "epub", true)]
    [InlineData("a.docx", "docx", false)]
    [InlineData("a.docx", "xlsx", false)]
    [InlineData("a.doc", "docx", true)]
    [InlineData("a.doc", "epub", true)]
    [InlineData("a.rtf", "docx", true)]
    [InlineData("a.rtf", "rtf", false)]
    [InlineData("a.odt", "docx", true)]
    [InlineData("a.odt", "odt", false)]
    [InlineData("a.xlsx", "pdf", true)]
    [InlineData("a.xlsx", "ods", true)]
    [InlineData("a.xlsx", "csv", true)]
    [InlineData("a.xlsx", "xlsx", false)]
    [InlineData("a.xlsx", "docx", false)]
    [InlineData("a.xls", "xlsx", true)]
    [InlineData("a.ods", "csv", true)]
    [InlineData("a.csv", "pdf", true)]
    [InlineData("a.csv", "xlsx", true)]
    [InlineData("a.csv", "ods", true)]
    [InlineData("a.csv", "csv", false)]
    [InlineData("a.pptx", "pdf", true)]
    [InlineData("a.pptx", "odp", true)]
    [InlineData("a.pptx", "pptx", false)]
    [InlineData("a.ppt", "pptx", true)]
    [InlineData("a.odp", "pptx", true)]
    [InlineData("a.vsd", "pdf", true)]
    [InlineData("a.vsd", "docx", false)]
    [InlineData("a.vsdx", "pdf", true)]
    [InlineData("a.pages", "pdf", true)]
    [InlineData("a.numbers", "pdf", true)]
    [InlineData("a.pdf", "docx", false)]
    [InlineData("a.txt", "pdf", false)]
    [InlineData("a.jpg", "pdf", false)]
    public void CanHandle_MatchesConversionTable(string file, string target, bool expected)
    {
        var converter = FakeConverter();
        Assert.Equal(expected, converter.CanHandle(file, new ConvertTo(target)));
    }

    [Fact]
    public void CanHandle_RespectsEnabledAndFoundAndOperationKind()
    {
        var converter = FakeConverter(enabled: true, found: true);
        Assert.True(converter.CanHandle("a.docx", new ConvertTo("pdf")));
        Assert.False(converter.CanHandle("a.docx", new CompressTo(new CompressSpec(Quality: 60))));

        converter.Configure(enabled: false, chosenPath: null);
        Assert.False(converter.CanHandle("a.docx", new ConvertTo("pdf")));

        converter.Configure(enabled: true, chosenPath: null);
        Assert.True(converter.CanHandle("a.docx", new ConvertTo("pdf")));

        var missing = FakeConverter(enabled: true, found: false);
        Assert.False(missing.CanHandle("a.docx", new ConvertTo("pdf")));
    }

    [Fact]
    public void CanHandle_PeeksAtKeyAndPubHeaders_ToExcludeSshKeys()
    {
        var converter = FakeConverter();

        string realKeynote = WriteBytes("slides.key", ZipMagic);
        string sshPrivateKey = WriteBytes("id_ed25519.key", "-----BEGIN OPENSSH PRIVATE KEY-----\n"u8.ToArray());
        string realPublisher = WriteBytes("flyer.pub", OleMagic);
        string sshPublicKey = WriteBytes("id_ed25519.pub", "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAA\n"u8.ToArray());

        Assert.True(converter.CanHandle(realKeynote, new ConvertTo("pdf")));
        Assert.False(converter.CanHandle(sshPrivateKey, new ConvertTo("pdf")));
        Assert.False(converter.CanHandle(Path.Combine(_dir, "missing.key"), new ConvertTo("pdf")));

        Assert.True(converter.CanHandle(realPublisher, new ConvertTo("pdf")));
        Assert.False(converter.CanHandle(sshPublicKey, new ConvertTo("pdf")));
        Assert.False(converter.CanHandle(Path.Combine(_dir, "missing.pub"), new ConvertTo("pdf")));
    }

    // --- Header validation ---

    [Theory]
    [InlineData("docx")]
    [InlineData("xlsx")]
    [InlineData("pptx")]
    [InlineData("vsdx")]
    [InlineData("pages")]
    [InlineData("numbers")]
    [InlineData("key")]
    public void ValidateInputHeader_AcceptsZipForZipFormats_AndRejectsGarbage(string ext)
    {
        string valid = WriteBytes($"good.{ext}", ZipMagic);
        LibreOfficeConverter.ValidateInputHeader(valid, ext);

        string garbage = WriteBytes($"bad.{ext}", "not a real office file"u8.ToArray());
        var ex = Assert.Throws<InvalidOperationException>(() => LibreOfficeConverter.ValidateInputHeader(garbage, ext));
        Assert.Contains("damaged", ex.Message);
        Assert.Contains($".{ext}", ex.Message);
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("xlsx")]
    [InlineData("pptx")]
    [InlineData("vsdx")]
    public void ValidateInputHeader_DetectsPasswordProtectedOoxml(string ext)
    {
        string encrypted = WriteBytes($"locked.{ext}", OleMagic);
        var ex = Assert.Throws<InvalidOperationException>(() => LibreOfficeConverter.ValidateInputHeader(encrypted, ext));
        Assert.Contains("is password-protected", ex.Message);
    }

    [Theory]
    [InlineData("odt")]
    [InlineData("ods")]
    [InlineData("odp")]
    public void ValidateInputHeader_DetectsEncryptedOdf_AndAcceptsUnencryptedOdf(string ext)
    {
        string plain = WriteZip($"plain.{ext}",
            ("mimetype", "application/vnd.oasis.opendocument.text"),
            ("META-INF/manifest.xml", "<manifest:manifest><manifest:file-entry manifest:full-path=\"content.xml\"/></manifest:manifest>"));
        LibreOfficeConverter.ValidateInputHeader(plain, ext);

        string encrypted = WriteZip($"locked.{ext}",
            ("mimetype", "application/vnd.oasis.opendocument.text"),
            ("META-INF/manifest.xml", "<manifest:manifest><manifest:file-entry><manifest:encryption-data manifest:checksum-type=\"SHA256\"/></manifest:file-entry></manifest:manifest>"));
        var ex = Assert.Throws<InvalidOperationException>(() => LibreOfficeConverter.ValidateInputHeader(encrypted, ext));
        Assert.Contains("is password-protected", ex.Message);

        string corruptZip = WriteBytes($"broken.{ext}", ZipMagic);
        var corruptEx = Assert.Throws<InvalidOperationException>(() => LibreOfficeConverter.ValidateInputHeader(corruptZip, ext));
        Assert.Contains("damaged", corruptEx.Message);
    }

    [Theory]
    [InlineData("doc")]
    [InlineData("xls")]
    [InlineData("ppt")]
    public void ValidateInputHeader_LegacyOfficeAllowsOleZipAndRtf_ButRejectsHtmlAndText(string ext)
    {
        LibreOfficeConverter.ValidateInputHeader(WriteBytes($"ole.{ext}", OleMagic), ext);
        LibreOfficeConverter.ValidateInputHeader(WriteBytes($"zip.{ext}", ZipMagic), ext);
        LibreOfficeConverter.ValidateInputHeader(WriteBytes($"rtf.{ext}", RtfBytes), ext);

        string html = WriteBytes($"html.{ext}", "<html><body>fake</body></html>"u8.ToArray());
        var ex = Assert.Throws<InvalidOperationException>(() => LibreOfficeConverter.ValidateInputHeader(html, ext));
        Assert.Contains("damaged", ex.Message);
    }

    [Theory]
    [InlineData("vsd")]
    [InlineData("pub")]
    public void ValidateInputHeader_VsdAndPubRequireOle(string ext)
    {
        LibreOfficeConverter.ValidateInputHeader(WriteBytes($"good.{ext}", OleMagic), ext);

        string notOle = WriteBytes($"bad.{ext}", ZipMagic);
        Assert.Throws<InvalidOperationException>(() => LibreOfficeConverter.ValidateInputHeader(notOle, ext));
    }

    [Fact]
    public void ValidateInputHeader_RtfRequiresRtfMagic()
    {
        LibreOfficeConverter.ValidateInputHeader(WriteBytes("good.rtf", RtfBytes), "rtf");
        Assert.Throws<InvalidOperationException>(() =>
            LibreOfficeConverter.ValidateInputHeader(WriteBytes("bad.rtf", "plain text"u8.ToArray()), "rtf"));
    }

    // --- CSV detection ---

    [Fact]
    public void DetectCsvImportFilter_DetectsSeparatorAndUtf8OrWindows1252()
    {
        Assert.Equal("CSV:44,34,76",
            LibreOfficeConverter.DetectCsvImportFilter("Name,Score\nAda,10\nLinus,9\n"u8));

        // UTF-8 with BOM + semicolon + accents + comma inside quotes.
        byte[] bomSemicolon = new byte[] { 0xEF, 0xBB, 0xBF }
            .Concat(Encoding.UTF8.GetBytes("Name;City;Note\r\nRené;São Paulo;\"a, b\"\r\nAda;London;plain\r\n"))
            .ToArray();
        Assert.Equal("CSV:59,34,76", LibreOfficeConverter.DetectCsvImportFilter(bomSemicolon));

        // European decimal commas in body, semicolons on every line including header.
        Assert.Equal("CSV:59,34,76",
            LibreOfficeConverter.DetectCsvImportFilter("Item;Price;Tax\nApple;1,50;0,15\nPear;2,00;0,20\n"u8));

        // Tab-separated.
        Assert.Equal("CSV:9,34,76",
            LibreOfficeConverter.DetectCsvImportFilter("A\tB\tC\n1\t2\t3\n"u8));

        // Windows-1252 (0xE9 = 'é' is invalid UTF-8) -> charset 1.
        byte[] ansi = Encoding.Latin1.GetBytes("Name;City\nRen\u00E9;M\u00FCnchen\n");
        Assert.Equal("CSV:59,34,1", LibreOfficeConverter.DetectCsvImportFilter(ansi));

        // Truncated UTF-8 multi-byte character at buffer end must still be recognized as UTF-8.
        byte[] utf8Bytes = Encoding.UTF8.GetBytes("Name,City\nRené,São");
        byte[] slicedMidChar = utf8Bytes[..^1]; // Cut off the last byte of 'o' -> wait: 'ã' is 2 bytes, slice inside 'ã'
        int tildeA = Array.IndexOf(utf8Bytes, (byte)0xC3, utf8Bytes.Length - 4);
        Assert.True(tildeA > 0);
        Assert.Equal("CSV:44,34,76",
            LibreOfficeConverter.DetectCsvImportFilter(utf8Bytes.AsSpan(0, tildeA + 1), truncated: true));

        // Single-column CSV defaults to comma.
        Assert.Equal("CSV:44,34,76",
            LibreOfficeConverter.DetectCsvImportFilter("Header\nRow1\nRow2\n"u8));
    }

    // --- Profile security settings ---

    [Fact]
    public void EnsureProfileSecurity_WritesMergesAndRecoversFromCorruptXcu()
    {
        string profile = Path.Combine(_dir, "profile");
        string xcuPath = Path.Combine(profile, "user", "registrymodifications.xcu");
        XNamespace oor = "http://openoffice.org/2001/registry";

        // 1. Fresh creation.
        LibreOfficeConverter.EnsureProfileSecurity(profile);
        Assert.True(File.Exists(xcuPath));
        AssertSecuritySettingsPresent(xcuPath, oor);

        // 2. Existing file with LibreOffice's own entries and weakened security settings.
        File.WriteAllText(xcuPath, """
            <?xml version="1.0" encoding="UTF-8"?>
            <oor:items xmlns:oor="http://openoffice.org/2001/registry" xmlns:xs="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
              <item oor:path="/org.openoffice.Setup/Office"><prop oor:name="ooSetupInstCompleted" oor:op="fuse"><value>true</value></prop></item>
              <item oor:path="/org.openoffice.Office.Common/Security/Scripting"><prop oor:name="MacroSecurityLevel" oor:op="fuse"><value>0</value></prop></item>
              <item oor:path="/org.openoffice.Office.Writer/Content/Update"><prop oor:name="Link" oor:op="fuse"><value>0</value></prop></item>
            </oor:items>
            """);

        LibreOfficeConverter.EnsureProfileSecurity(profile);
        AssertSecuritySettingsPresent(xcuPath, oor);
        var merged = XDocument.Load(xcuPath);
        // Unrelated LibreOffice setting is preserved.
        Assert.Contains(merged.Root!.Elements("item"),
            item => (string?)item.Attribute(oor + "path") == "/org.openoffice.Setup/Office");

        // 3. Corrupted XML is recreated cleanly.
        File.WriteAllText(xcuPath, "<oor:items><broken");
        LibreOfficeConverter.EnsureProfileSecurity(profile);
        AssertSecuritySettingsPresent(xcuPath, oor);
    }

    private static void AssertSecuritySettingsPresent(string xcuPath, XNamespace oor)
    {
        var doc = XDocument.Load(xcuPath);
        Assert.Equal(oor + "items", doc.Root?.Name);

        var expected = new (string Path, string Name, string Value)[]
        {
            ("/org.openoffice.Office.Common/Security/Scripting", "MacroSecurityLevel", "3"),
            ("/org.openoffice.Office.Common/Security/Scripting", "DisableMacrosExecution", "true"),
            ("/org.openoffice.Office.Common/Security/Scripting", "DisableActiveContent", "true"),
            ("/org.openoffice.Office.Common/Security/Scripting", "BlockUntrustedRefererLinks", "true"),
            ("/org.openoffice.Office.Writer/Content/Update", "Link", "2"),
            ("/org.openoffice.Office.Calc/Content/Update", "Link", "2"),
        };

        foreach (var (path, name, value) in expected)
        {
            var props = doc.Root!.Elements("item")
                .Where(i => (string?)i.Attribute(oor + "path") == path)
                .SelectMany(i => i.Elements("prop"))
                .Where(p => (string?)p.Attribute(oor + "name") == name)
                .ToList();
            var single = Assert.Single(props);
            Assert.Equal(value, single.Element("value")?.Value);
        }
    }

    // --- Formats integration & empty-wheel reasons ---

    [Theory]
    [InlineData("diagram.vsd")]
    [InlineData("diagram.vsdx")]
    [InlineData("flyer.pub")]
    [InlineData("essay.pages")]
    [InlineData("budget.numbers")]
    [InlineData("deck.key")]
    public void Formats_RecognizesExtraExtensionsAsDocuments(string file)
    {
        Assert.Equal(FileKind.Document, Formats.KindOf(file));
    }

    [Fact]
    public void Formats_KeepsExistingTargetOrderFirst_AndUsesDocumentGlyph()
    {
        bool OnlyConverts(string _, Operation op) => op is ConvertTo;

        var (_, docxActions) = Formats.ActionsFor(new[] { "report.docx" }, OnlyConverts);
        Assert.Equal(new[] { "pdf", "txt", "odt", "rtf", "epub" }, docxActions.Select(a => a.Target).ToArray());
        Assert.Equal(Glyphs.Pdf, docxActions[0].Glyph);
        Assert.All(docxActions.Skip(1), a => Assert.Equal(Glyphs.Document, a.Glyph));

        var (_, xlsxActions) = Formats.ActionsFor(new[] { "sheet.xlsx" }, OnlyConverts);
        Assert.Equal(new[] { "pdf", "csv", "ods" }, xlsxActions.Select(a => a.Target).ToArray());
        Assert.All(xlsxActions.Skip(1), a => Assert.Equal(Glyphs.Document, a.Glyph));

        var (_, csvActions) = Formats.ActionsFor(new[] { "data.csv" }, OnlyConverts);
        Assert.Equal(new[] { "pdf", "xlsx", "ods" }, csvActions.Select(a => a.Target).ToArray());
    }

    [Fact]
    public void Formats_EmptyWheelReasons_DistinguishOfficeLibreOfficeAndSshKeys()
    {
        // Neither Office nor LibreOffice installed.
        Assert.Equal("Needs Office or LibreOffice",
            Formats.ActionsFor(new[] { "report.docx" }, (_, _) => false).Label);
        Assert.Equal("Needs Office or LibreOffice",
            Formats.ActionsFor(new[] { "sheet.xlsx" }, (_, _) => false).Label);
        Assert.Equal("Needs LibreOffice",
            Formats.ActionsFor(new[] { "diagram.vsd" }, (_, _) => false).Label);
        Assert.Equal("Needs LibreOffice",
            Formats.ActionsFor(new[] { "deck.key" }, (_, _) => false).Label);
        Assert.Equal("No format in common",
            Formats.ActionsFor(new[] { "a.pdf", "b.xlsx" }, (_, _) => false).Label);

        // LibreOffice IS connected, but the dropped .pub / .key is an SSH key (not Publisher/Keynote):
        // must say "Can't convert these", NOT "Needs LibreOffice".
        var converter = FakeConverter(enabled: true, found: true);
        string sshPub = WriteBytes("id_rsa.pub", "ssh-rsa AAAAB3NzaC1yc2E\n"u8.ToArray());
        string sshKey = WriteBytes("server.key", "-----BEGIN PRIVATE KEY-----\n"u8.ToArray());

        var pubResult = Formats.ActionsFor(new[] { sshPub }, converter.CanHandle);
        Assert.Empty(pubResult.Actions);
        Assert.Equal("Can't convert these", pubResult.Label);

        var keyResult = Formats.ActionsFor(new[] { sshKey }, converter.CanHandle);
        Assert.Empty(keyResult.Actions);
        Assert.Equal("Can't convert these", keyResult.Label);
    }

    [Fact]
    public void Settings_LibreOfficeDefaultsAndRoundTrip()
    {
        var fresh = new Settings();
        Assert.True(fresh.UseLibreOffice);
        Assert.Null(fresh.LibreOfficePath);

        var loaded = Settings.FromJson("""{"Version": 2, "UseLibreOffice": false, "LibreOfficePath": "  C:\\LO\\soffice.exe  "}""");
        Assert.False(loaded.UseLibreOffice);
        Assert.Equal(@"C:\LO\soffice.exe", loaded.LibreOfficePath);

        var blankPath = Settings.FromJson("""{"Version": 2, "LibreOfficePath": "   "}""");
        Assert.Null(blankPath.LibreOfficePath);

        var copy = loaded.Clone();
        loaded.UseLibreOffice = true;
        loaded.LibreOfficePath = null;
        Assert.False(copy.UseLibreOffice);
        Assert.Equal(@"C:\LO\soffice.exe", copy.LibreOfficePath);
    }

    [Fact]
    public void ChildProcessJob_CreatesAndDisposesCleanly()
    {
        using var job = ChildProcessJob.TryCreate();
        Assert.NotNull(job);
    }
}
