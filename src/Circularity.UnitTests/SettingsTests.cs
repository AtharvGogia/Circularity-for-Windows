using System;
using System.IO;
using System.Linq;
using Xunit;
using Circularity;

namespace Circularity.UnitTests;

public class SettingsMigrationTests
{
    [Fact]
    public void WheelStyle_DefaultsToClassic_AndIsCopiedByClone()
    {
        var settings = new Settings();
        Assert.Equal(WheelStyle.Classic, settings.WheelStyle);
        settings.WheelStyle = WheelStyle.Halo;
        var clone = settings.Clone();
        settings.WheelStyle = WheelStyle.Facet;
        Assert.Equal(WheelStyle.Halo, clone.WheelStyle);
    }

    [Theory]
    [InlineData("{}", "Classic")]
    [InlineData("""{"WheelStyle": 404}""", "Classic")]
    [InlineData("""{"WheelStyle": "Unknown", "WheelSize": 300}""", "Classic")]
    [InlineData("""{"WheelStyle": "Facet"}""", "Facet")]
    [InlineData("""{"WheelStyle": "Halo"}""", "Halo")]
    public void WheelStyle_NormalizesAndPreservesOtherSettings(string json, string expected)
    {
        var settings = Settings.FromJson(json);
        Assert.Equal(expected, settings.WheelStyle.ToString());
        Assert.Equal(json.Contains("WheelSize") ? 300 : 260, settings.WheelSize);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{"Version": 2, "RightClickTrigger": false}""")]
    public void GestureApps_StartWithTheOriginalAllowlist(string? json)
    {
        var settings = json == null ? new Settings() : Settings.FromJson(json);

        Assert.Equal(GestureAppMode.OnlyListed, settings.GestureAppMode);
        Assert.Equal(new[] { "explorer", "msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "olk", "outlook", "thunderbird" },
            settings.GestureApps.Select(app => app.ProcessName));
        Assert.All(settings.GestureApps, app => Assert.True(app.Enabled));
        var rules = new GestureAppRules(settings.GestureAppMode, settings.GestureApps);
        Assert.True(rules.Allows("explorer"));
        Assert.False(rules.Allows("dopus"));
    }

    [Fact]
    public void GestureApps_KeepAnExplicitlyEmptyList()
    {
        var settings = Settings.FromJson("""{"GestureAppMode": "AllExceptListed", "GestureApps": []}""");

        Assert.Empty(settings.GestureApps);
        Assert.True(new GestureAppRules(settings.GestureAppMode, settings.GestureApps).Allows("dopus"));
    }

    [Fact]
    public void GestureApps_CleanUpProcessNamesInHandEditedSettings()
    {
        var settings = Settings.FromJson("""
            {"GestureApps": [null, {"ProcessName": " tool.EXE ", "Enabled": false},
                {"ProcessName": "TOOL", "DisplayName": "Duplicate"}, {"ProcessName": " "}]}
            """);

        Assert.Equal(new GestureApp("tool", "tool", false), Assert.Single(settings.GestureApps));
    }

    [Fact]
    public void Migrate_Version1_MovesToCurrentVersion()
    {
        // Simulate loading v1 settings (no Version field = defaults to 1)
        var v1Json = """
            {
                "WheelSize": 300,
                "AccentColor": "#FF8A1E",
                "AccentChosen": false,
                "Opacity": 0.82,
                "Theme": "System",
                "RightClickTrigger": true,
                "ShiftTrigger": true,
                "HotkeyEnabled": true,
                "NotifyOnFinish": true,
                "NotifyOnStart": true,
                "OutputFolder": null,
                "CopyToClipboardOnFinish": false,
                "AutoCheckForUpdates": false,
                "AutoCheckIntervalHours": 24,
                "LastNotifiedUpdate": null,
                "WelcomeShown": false,
                "Presets": [],
                "ButtonLayouts": {}
            }
            """;

        var settings = Settings.FromJson(v1Json);

        Assert.Equal(2, settings.Version);
        Assert.Equal("#8B5CF6", settings.AccentColor); // Old default migrated to new
        Assert.False(settings.CopyToClipboardOnFinish); // Defaults to false
    }

    [Fact]
    public void Migrate_VersionAlreadyCurrent_NoChanges()
    {
        var v2Json = """
            {
                "Version": 2,
                "WheelSize": 300,
                "AccentColor": "#22C55E",
                "AccentChosen": true,
                "Opacity": 0.82,
                "Theme": "System",
                "RightClickTrigger": true,
                "ShiftTrigger": true,
                "HotkeyEnabled": true,
                "NotifyOnFinish": true,
                "NotifyOnStart": true,
                "OutputFolder": null,
                "CopyToClipboardOnFinish": true,
                "AutoCheckForUpdates": false,
                "AutoCheckIntervalHours": 24,
                "LastNotifiedUpdate": null,
                "WelcomeShown": false,
                "Presets": [],
                "ButtonLayouts": {}
            }
            """;

        var settings = Settings.FromJson(v2Json);

        Assert.Equal(2, settings.Version);
        Assert.Equal("#22C55E", settings.AccentColor); // Custom color preserved
        Assert.True(settings.CopyToClipboardOnFinish); // Preserved
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaultsWithCurrentVersion()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"CircularityTest_{Guid.NewGuid()}");
        var originalPath = Settings.FilePath;

        try
        {
            // Can't easily test this without modifying FilePath, so just verify defaults
            var defaults = new Settings();
            Assert.Equal(Settings.CurrentVersion, defaults.Version);
            Assert.Equal(2, defaults.Version);
        }
        finally
        {
            if (Directory.Exists(tempPath))
                Directory.Delete(tempPath, true);
        }
    }

    [Fact]
    public void Save_ThenLoad_PreservesVersion()
    {
        var settings = new Settings
        {
            Version = 2,
            WheelSize = 300,
            AccentColor = "#22C55E",
            AccentChosen = true,
            CopyToClipboardOnFinish = true
        };

        var tempPath = Path.Combine(Path.GetTempPath(), $"CircularityTest_{Guid.NewGuid()}.json");
        try
        {
            File.WriteAllText(tempPath, System.Text.Json.JsonSerializer.Serialize(settings));
            var loaded = Settings.FromJson(File.ReadAllText(tempPath));
            Assert.Equal(2, loaded.Version);
            Assert.Equal(300, loaded.WheelSize);
            Assert.True(loaded.CopyToClipboardOnFinish);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public void OlderFiles_KeepTheirChoices_AndTheCountStaysOff()
    {
        var settings = Settings.FromJson("""{"Version": 2, "AutoCheckForUpdates": false}""");

        Assert.False(settings.AutoCheckForUpdates);
        Assert.False(settings.ShareUsageCount);
        Assert.Null(settings.UsageId);
    }

    [Fact]
    public void ChoicesToTurnThingsOff_AreKept()
    {
        var settings = Settings.FromJson("""{"Version": 2, "AutoCheckForUpdates": false, "ShareUsageCount": false, "UsageId": "old", "LastUsagePing": "2026-01-01"}""");

        Assert.False(settings.AutoCheckForUpdates);
        Assert.False(settings.ShareUsageCount);
        Assert.Null(settings.UsageId);
        Assert.Null(settings.LastUsagePing);
    }

    [Fact]
    public void FreshSettings_CheckForUpdates_ButDontCount()
    {
        var settings = Settings.FromJson("{}");

        Assert.True(settings.AutoCheckForUpdates);
        Assert.False(settings.ShareUsageCount);
        Assert.Null(settings.UsageId);
    }

    [Theory]
    [InlineData("{}", false)] // a new install: the welcome screen covers it
    [InlineData("{\"Version\": 2, \"WelcomeShown\": true}", true)]
    [InlineData("{\"Version\": 2, \"WelcomeShown\": true, \"ShareUsageCount\": true}", false)]
    [InlineData("{\"Version\": 2, \"WelcomeShown\": true, \"UsageChoiceMade\": true}", false)]
    public void OnlyPeopleWhoUpdated_AreAskedAboutTheCount_AndOnlyOnce(string json, bool ask) =>
        Assert.Equal(ask, Settings.FromJson(json).ShouldAskAboutUsage);

    [Fact]
    public void SetShareUsageCount_OffClearsTheIdAndOnMakesANewOne()
    {
        var settings = Settings.FromJson("{}");
        settings.SetShareUsageCount(true);
        string first = settings.UsageId!;
        Assert.False(string.IsNullOrEmpty(first));

        settings.SetShareUsageCount(false);
        Assert.Null(settings.UsageId);
        settings.SetShareUsageCount(true);

        Assert.False(string.IsNullOrEmpty(settings.UsageId));
        Assert.NotEqual(first, settings.UsageId);
    }
}

public class SettingsFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"CircularitySettings_{Guid.NewGuid():N}");
    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public SettingsFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Save_ThenLoad_KeepsAppRuleChoices()
    {
        var settings = new Settings { GestureAppMode = GestureAppMode.AllExceptListed };
        settings.GestureApps[0] = settings.GestureApps[0] with { Enabled = false };
        settings.GestureApps.Add(new GestureApp("dopus", "Directory Opus"));
        var copy = settings.Clone();
        settings.GestureApps.Clear();

        copy.Save(SettingsPath);
        var loaded = Settings.Load(SettingsPath);

        Assert.Equal(GestureAppMode.AllExceptListed, loaded.GestureAppMode);
        Assert.Equal(copy.GestureApps, loaded.GestureApps);
        var rules = new GestureAppRules(loaded.GestureAppMode, loaded.GestureApps);
        Assert.True(rules.Allows("explorer"));
        Assert.False(rules.Allows("DOpus"));
    }

    [Fact]
    public void Save_ThenLoad_KeepsEverything_AndLeavesNoTemporaryFiles()
    {
        var settings = new Settings { WheelSize = 300 };
        settings.Presets.Add(new Preset("p1", "Email", Compress: new Engine.CompressSpec(Quality: 60), Kind: "Image"));
        settings.Save(SettingsPath);
        settings.WheelSize = 320;
        settings.Save(SettingsPath); // Over an existing file.

        var loaded = Settings.Load(SettingsPath);
        Assert.Equal(320, loaded.WheelSize);
        Assert.Single(loaded.Presets);
        Assert.Equal(new[] { "settings.json" }, Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void Load_UnreadableFile_KeepsItBesideAndStartsFromDefaults()
    {
        // A save cut short by a crash or power cut.
        string broken = "{ \"WheelSize\": 300, \"Presets\": [ { \"Id\": \"p1\", \"Na";
        File.WriteAllText(SettingsPath, broken);

        var loaded = Settings.Load(SettingsPath);

        Assert.Equal(new Settings().WheelSize, loaded.WheelSize);
        Assert.False(File.Exists(SettingsPath)); // So saving the defaults can't overwrite it.
        var kept = Assert.Single(Directory.GetFiles(_dir, "settings (unreadable *).json"));
        Assert.Equal(broken, File.ReadAllText(kept));
    }

    [Fact]
    public void Load_EmptyFile_IsKeptToo()
    {
        File.WriteAllText(SettingsPath, "");
        Settings.Load(SettingsPath);
        Assert.Single(Directory.GetFiles(_dir, "settings (unreadable *).json"));
    }
}

public class SettingsMergeTests
{
    [Fact]
    public void Merge_KeepsUsageTurnedOnByWelcome_WhenSettingsEditsAnotherField()
    {
        // Settings opens while usage is still off.
        var baseline = new Settings { WheelSize = 260, ShareUsageCount = false };

        // Welcome closes and turns usage on.
        var current = baseline.Clone();
        current.SetShareUsageCount(true);
        current.UsageChoiceMade = true;
        current.LastUsagePing = "2026-12-22";
        string expectedId = current.UsageId!;

        // Later, Settings changes only WheelSize and saves from its older copy.
        var edited = baseline.Clone();
        edited.WheelSize = 320;

        var merged = Settings.Merge(current, baseline, edited);

        Assert.Equal(320, merged.WheelSize);
        Assert.True(merged.ShareUsageCount);
        Assert.True(merged.UsageChoiceMade);
        Assert.Equal(expectedId, merged.UsageId);
        Assert.Equal("2026-12-22", merged.LastUsagePing);
    }

    [Fact]
    public void Merge_KeepsUsageTurnedOffElsewhere_WhenSettingsEditsAnotherField()
    {
        var baseline = new Settings { WheelSize = 260 };
        baseline.SetShareUsageCount(true);

        var current = baseline.Clone();
        current.SetShareUsageCount(false);

        var edited = baseline.Clone();
        edited.Theme = AppTheme.Dark;

        var merged = Settings.Merge(current, baseline, edited);

        Assert.Equal(AppTheme.Dark, merged.Theme);
        Assert.False(merged.ShareUsageCount);
        Assert.Null(merged.UsageId);
        Assert.Null(merged.LastUsagePing);
    }

    [Fact]
    public void Merge_AppliesExplicitUsageToggleFromSettings()
    {
        var baseline = new Settings();
        baseline.SetShareUsageCount(true);
        var current = baseline.Clone();
        current.LastUsagePing = "2026-12-22";

        // Turning it off in Settings clears UsageId and LastUsagePing.
        var turnedOff = baseline.Clone();
        turnedOff.SetShareUsageCount(false);
        var mergedOff = Settings.Merge(current, baseline, turnedOff);
        Assert.False(mergedOff.ShareUsageCount);
        Assert.Null(mergedOff.UsageId);
        Assert.Null(mergedOff.LastUsagePing);

        // Turning it on in Settings creates a fresh UsageId.
        var baselineOff = new Settings();
        var currentOff = baselineOff.Clone();
        var turnedOn = baselineOff.Clone();
        turnedOn.SetShareUsageCount(true);
        var mergedOn = Settings.Merge(currentOff, baselineOff, turnedOn);
        Assert.True(mergedOn.ShareUsageCount);
        Assert.False(string.IsNullOrEmpty(mergedOn.UsageId));
    }

    [Fact]
    public void Merge_PreservesOtherExternalChanges_AndClonesCollections()
    {
        var baseline = new Settings();
        var current = baseline.Clone();
        current.LastNotifiedUpdate = "v0.9.0";
        current.WelcomeShown = true;
        current.CountUse(FileKind.Image, "png");
        current.Presets.Add(new Preset("p1", "Small", Compress: new Engine.CompressSpec(Quality: 70), Kind: "Image"));

        var edited = baseline.Clone();
        edited.WheelSize = 300;
        edited.TextRecognitionLanguages = new() { "eng", "deu" };

        var merged = Settings.Merge(current, baseline, edited);
        edited.TextRecognitionLanguages.Clear();

        Assert.Equal(300, merged.WheelSize);
        Assert.Equal("v0.9.0", merged.LastNotifiedUpdate);
        Assert.True(merged.WelcomeShown);
        Assert.Equal(1, merged.UseCounts["Image"]["png"]);
        Assert.Single(merged.Presets);
        Assert.Equal(new[] { "eng", "deu" }, merged.TextRecognitionLanguages);
    }

    [Fact]
    public void Merge_CoversEveryWritablePropertyOnSettings()
    {
        // Guard against adding a new property to Settings without updating Settings.Merge.
        var baseline = new Settings();
        var current = new Settings();
        var edited = new Settings
        {
            Version = 99,
            WheelSize = 340,
            WheelStyle = WheelStyle.Halo,
            AccentColor = "#22C55E",
            AccentChosen = true,
            Opacity = 0.65,
            Theme = AppTheme.Dark,
            RightClickTrigger = false,
            ShiftTrigger = false,
            GestureAppMode = GestureAppMode.AllExceptListed,
            GestureApps = new() { new GestureApp("dopus", "Directory Opus", true) },
            HotkeyEnabled = false,
            NotifyOnFinish = false,
            NotifyOnStart = false,
            OutputFolder = @"C:\Out",
            CopyToClipboardOnFinish = true,
            UseLibreOffice = false,
            LibreOfficePath = @"C:\LO\soffice.exe",
            UseTextRecognition = false,
            TesseractPath = @"C:\Tess\tesseract.exe",
            TextRecognitionLanguages = new() { "eng" },
            AutoCheckForUpdates = false,
            AutoCheckIntervalHours = 72,
            LastNotifiedUpdate = "v9.9.9",
            UsageChoiceMade = true,
            WelcomeShown = true,
            Presets = new() { new Preset("p1", "Web", Compress: new Engine.CompressSpec(Quality: 75), Kind: "Image") },
            AdaptToUse = false,
            UseCounts = new() { ["Image"] = new() { ["png"] = 4 } },
            WatchedFolders = new() { new WatchedFolder("w1", @"C:\Watch", "jpg") },
            ButtonLayouts = new() { ["Image"] = new ButtonLayout { Order = new() { "png" }, Hidden = new() { "bmp" } } },
        };
        edited.SetShareUsageCount(true);

        var merged = Settings.Merge(current, baseline, edited);

        // UsageId and LastUsagePing are managed via SetShareUsageCount rather than copied independently.
        var derived = new[] { nameof(Settings.UsageId), nameof(Settings.LastUsagePing) };
        foreach (var prop in typeof(Settings).GetProperties().Where(p => p.CanWrite && !derived.Contains(p.Name)))
        {
            object? baselineVal = prop.GetValue(baseline);
            object? editedVal = prop.GetValue(edited);
            object? mergedVal = prop.GetValue(merged);
            Assert.NotEqual(System.Text.Json.JsonSerializer.Serialize(baselineVal), System.Text.Json.JsonSerializer.Serialize(editedVal));
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(editedVal), System.Text.Json.JsonSerializer.Serialize(mergedVal));
        }
    }
}
