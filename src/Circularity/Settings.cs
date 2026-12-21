using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows.Media;
using Circularity.Engine;

namespace Circularity;

/// <summary>User preferences, stored as JSON in %APPDATA%\Circularity\settings.json (or Data\settings.json in portable mode).</summary>
internal sealed class Settings
{
    /// <summary>Current settings schema version. Increment when adding fields that need migration.</summary>
    public const int CurrentVersion = 2;

    public const int MinWheelSize = 200;
    public const int MaxWheelSize = 360;
    /// <summary>Circularity's own colour: violet since 0.5.1, orange before.</summary>
    public const string DefaultAccent = "#8B5CF6";

    /// <summary>The default up to 0.5.0, which settings from then still hold when it was never changed.</summary>
    private const string OldDefaultAccent = "#FF8A1E";

    /// <summary>Settings schema version. Missing = 1 (pre-versioning).</summary>
    public int Version { get; set; } = CurrentVersion;

    /// <summary>Wheel diameter in device-independent pixels.</summary>
    public int WheelSize { get; set; } = 260;

    [JsonConverter(typeof(WheelStyleConverter))]
    public WheelStyle WheelStyle { get; set; } = WheelStyle.Classic;

    /// <summary>Accent colour as #RRGGBB, used for the highlighted button and tool buttons.</summary>
    public string AccentColor { get; set; } = DefaultAccent;

    /// <summary>Set once the user picks a colour, so a deliberate choice is never replaced by a new default.</summary>
    public bool AccentChosen { get; set; }

    /// <summary>Opacity of the wheel's background, 0.4 to 1. The buttons stay readable at any value.</summary>
    public double Opacity { get; set; } = 0.82;

    /// <summary>Light or dark wheel and windows, or follow Windows.</summary>
    public AppTheme Theme { get; set; } = AppTheme.System;

    public bool RightClickTrigger { get; set; } = true;
    public bool ShiftTrigger { get; set; } = true;

    /// <summary>How the checked apps affect the right-click and Shift drag gestures.</summary>
    public GestureAppMode GestureAppMode { get; set; } = GestureAppMode.OnlyListed;

    /// <summary>Older settings have no app rules, so they start with the same apps as a fresh install.</summary>
    public List<GestureApp> GestureApps { get; set; } = GestureApp.Defaults.ToList();

    /// <summary>Ctrl+Alt+C opens the wheel for the files selected in Explorer or on the desktop.</summary>
    public bool HotkeyEnabled { get; set; } = true;

    /// <summary>Show a notification when conversions finish. Failures are always shown.</summary>
    public bool NotifyOnFinish { get; set; } = true;

    /// <summary>Show "Circularity is running" when it starts.</summary>
    public bool NotifyOnStart { get; set; } = true;

    /// <summary>Where converted files are saved: a folder, or null for next to each original.</summary>
    public string? OutputFolder { get; set; }

    /// <summary>Copy the converted file path(s) to the clipboard when conversions finish.</summary>
    public bool CopyToClipboardOnFinish { get; set; } = false;

    /// <summary>Use LibreOffice for documents when it's installed (Microsoft Office stays first for what it does).</summary>
    public bool UseLibreOffice { get; set; } = true;

    /// <summary>A copy of soffice.exe chosen by the user (e.g. a portable copy), or null to find it automatically.</summary>
    public string? LibreOfficePath { get; set; }

    /// <summary>Recognise text in pictures and scanned PDFs when Tesseract is installed.</summary>
    public bool UseTextRecognition { get; set; } = true;

    /// <summary>A copy of tesseract.exe chosen by the user (e.g. a portable copy), or null to find it automatically.</summary>
    public string? TesseractPath { get; set; }

    /// <summary>
    /// Tesseract language codes chosen in Settings (e.g. "eng", "deu"). Empty means pick a sensible
    /// default from Windows' language (or English) once Tesseract is found.
    /// </summary>
    public List<string> TextRecognitionLanguages { get; set; } = new();

    /// <summary>
    /// Automatically check for updates in the background. On for new installs since 0.5.5; files from before
    /// keep what they say (false then, as that was the default).
    /// </summary>
    public bool AutoCheckForUpdates { get; set; } = true;

    /// <summary>How often to check for updates, in hours: 0 (only at start) or 1 to 720 (30 days).</summary>
    public int AutoCheckIntervalHours { get; set; } = 24;

    /// <summary>The newest release the background check has already mentioned, so it's mentioned only once.</summary>
    public string? LastNotifiedUpdate { get; set; }

    /// <summary>Send the anonymous daily count (see <see cref="UsagePing"/>). The welcome screen offers it already ticked; it stays off, and nothing is sent, until that (or <see cref="UsageWindow"/>) is closed.</summary>
    public bool ShareUsageCount { get; set; } = false;

    /// <summary>Set once the user has been shown the count and could say no: on the welcome screen, in <see cref="UsageWindow"/>, or by turning it on in an older version.</summary>
    public bool UsageChoiceMade { get; set; }

    /// <summary>The random ID sent with the count. Made when the count is on, and dropped when it's turned off.</summary>
    public string? UsageId { get; set; }

    /// <summary>The UTC date (yyyy-MM-dd) the count was last sent, so it's sent once a day.</summary>
    public string? LastUsagePing { get; set; }

    public static int ClampUpdateInterval(int hours) => hours <= 0 ? 0 : Math.Min(hours, 720);

    /// <summary>Set once the first-run welcome has been shown.</summary>
    public bool WelcomeShown { get; set; }

    /// <summary>Saved resize and compress settings, offered on the wheel as one-click buttons.</summary>
    public List<Preset> Presets { get; set; } = new();

    /// <summary>
    /// "Adapt to how you use it": unless the user has set their own order for a kind of file, the buttons
    /// they use most move to the front, onto the ring.
    /// </summary>
    public bool AdaptToUse { get; set; } = true;

    /// <summary>How often each button has been used, per kind of file ("Image" → "png" → 12). Counted while <see cref="AdaptToUse"/> is on.</summary>
    public Dictionary<string, Dictionary<string, int>> UseCounts { get; set; } = new();

    /// <summary>Counts one use of a button for a kind of file.</summary>
    public void CountUse(FileKind kind, string buttonId)
    {
        if (!UseCounts.TryGetValue(kind.ToString(), out var counts))
            UseCounts[kind.ToString()] = counts = new Dictionary<string, int>();
        counts[buttonId] = counts.TryGetValue(buttonId, out int n) ? n + 1 : 1;
    }

    /// <summary>Folders where every new file is converted (or has a preset applied) as soon as it arrives.</summary>
    public List<WatchedFolder> WatchedFolders { get; set; } = new();

    /// <summary>
    /// The user's button order, and buttons left off the wheel, per kind of file ("Image", "Video"...).
    /// Kinds that aren't listed use the built-in order.
    /// </summary>
    public Dictionary<string, ButtonLayout> ButtonLayouts { get; set; } = new();

    public static readonly string FilePath = AppPaths.SettingsFilePath;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed class WheelStyleConverter : JsonConverter<WheelStyle>
    {
        public override WheelStyle Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String &&
                Enum.TryParse<WheelStyle>(reader.GetString(), ignoreCase: true, out var style))
                return style;
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value))
                return (WheelStyle)value;
            reader.Skip();
            return WheelStyle.Classic;
        }

        public override void Write(Utf8JsonWriter writer, WheelStyle value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }

    public Color Accent
    {
        get
        {
            try
            {
                return (Color)ColorConverter.ConvertFromString(AccentColor);
            }
            catch (FormatException)
            {
                return (Color)ColorConverter.ConvertFromString(DefaultAccent);
            }
        }
    }

    /// <summary>A copy that shares nothing with this one, lists included.</summary>
    public Settings Clone()
    {
        var copy = (Settings)MemberwiseClone();
        copy.GestureApps = new List<GestureApp>(GestureApps);
        copy.Presets = new List<Preset>(Presets);
        copy.WatchedFolders = new List<WatchedFolder>(WatchedFolders);
        copy.TextRecognitionLanguages = new List<string>(TextRecognitionLanguages);
        copy.UseCounts = UseCounts.ToDictionary(pair => pair.Key, pair => new Dictionary<string, int>(pair.Value));
        copy.ButtonLayouts = ButtonLayouts.ToDictionary(pair => pair.Key, pair => pair.Value.Clone());
        return copy;
    }

    /// <summary>
    /// Applies only the fields that changed between <paramref name="baseline"/> and <paramref name="edited"/>
    /// onto a copy of <paramref name="current"/>, so changes made outside the editor (for example the usage
    /// checkbox in Welcome, a new preset, or background update/usage state) are never overwritten.
    /// </summary>
    internal static Settings Merge(Settings current, Settings baseline, Settings edited)
    {
        var result = current.Clone();

        if (edited.Version != baseline.Version)
            result.Version = edited.Version;
        if (edited.WheelSize != baseline.WheelSize)
            result.WheelSize = edited.WheelSize;
        if (edited.WheelStyle != baseline.WheelStyle)
            result.WheelStyle = edited.WheelStyle;
        if (!string.Equals(edited.AccentColor, baseline.AccentColor, StringComparison.Ordinal))
            result.AccentColor = edited.AccentColor;
        if (edited.AccentChosen != baseline.AccentChosen)
            result.AccentChosen = edited.AccentChosen;
        if (edited.Opacity != baseline.Opacity)
            result.Opacity = edited.Opacity;
        if (edited.Theme != baseline.Theme)
            result.Theme = edited.Theme;
        if (edited.RightClickTrigger != baseline.RightClickTrigger)
            result.RightClickTrigger = edited.RightClickTrigger;
        if (edited.ShiftTrigger != baseline.ShiftTrigger)
            result.ShiftTrigger = edited.ShiftTrigger;
        if (edited.GestureAppMode != baseline.GestureAppMode)
            result.GestureAppMode = edited.GestureAppMode;
        if (!edited.GestureApps.SequenceEqual(baseline.GestureApps))
            result.GestureApps = new List<GestureApp>(edited.GestureApps);
        if (edited.HotkeyEnabled != baseline.HotkeyEnabled)
            result.HotkeyEnabled = edited.HotkeyEnabled;
        if (edited.NotifyOnFinish != baseline.NotifyOnFinish)
            result.NotifyOnFinish = edited.NotifyOnFinish;
        if (edited.NotifyOnStart != baseline.NotifyOnStart)
            result.NotifyOnStart = edited.NotifyOnStart;
        if (!string.Equals(edited.OutputFolder, baseline.OutputFolder, StringComparison.Ordinal))
            result.OutputFolder = edited.OutputFolder;
        if (edited.CopyToClipboardOnFinish != baseline.CopyToClipboardOnFinish)
            result.CopyToClipboardOnFinish = edited.CopyToClipboardOnFinish;
        if (edited.UseLibreOffice != baseline.UseLibreOffice)
            result.UseLibreOffice = edited.UseLibreOffice;
        if (!string.Equals(edited.LibreOfficePath, baseline.LibreOfficePath, StringComparison.Ordinal))
            result.LibreOfficePath = edited.LibreOfficePath;
        if (edited.UseTextRecognition != baseline.UseTextRecognition)
            result.UseTextRecognition = edited.UseTextRecognition;
        if (!string.Equals(edited.TesseractPath, baseline.TesseractPath, StringComparison.Ordinal))
            result.TesseractPath = edited.TesseractPath;
        if (!edited.TextRecognitionLanguages.SequenceEqual(baseline.TextRecognitionLanguages, StringComparer.Ordinal))
            result.TextRecognitionLanguages = new List<string>(edited.TextRecognitionLanguages);
        if (edited.AutoCheckForUpdates != baseline.AutoCheckForUpdates)
            result.AutoCheckForUpdates = edited.AutoCheckForUpdates;
        if (edited.AutoCheckIntervalHours != baseline.AutoCheckIntervalHours)
            result.AutoCheckIntervalHours = edited.AutoCheckIntervalHours;
        if (!string.Equals(edited.LastNotifiedUpdate, baseline.LastNotifiedUpdate, StringComparison.Ordinal))
            result.LastNotifiedUpdate = edited.LastNotifiedUpdate;
        if (edited.ShareUsageCount != baseline.ShareUsageCount)
            result.SetShareUsageCount(edited.ShareUsageCount);
        if (edited.UsageChoiceMade != baseline.UsageChoiceMade)
            result.UsageChoiceMade = edited.UsageChoiceMade;
        if (edited.WelcomeShown != baseline.WelcomeShown)
            result.WelcomeShown = edited.WelcomeShown;
        if (!edited.Presets.SequenceEqual(baseline.Presets))
            result.Presets = new List<Preset>(edited.Presets);
        if (edited.AdaptToUse != baseline.AdaptToUse)
            result.AdaptToUse = edited.AdaptToUse;
        if (!UseCountsEqual(edited.UseCounts, baseline.UseCounts))
            result.UseCounts = edited.UseCounts.ToDictionary(pair => pair.Key, pair => new Dictionary<string, int>(pair.Value));
        if (!edited.WatchedFolders.SequenceEqual(baseline.WatchedFolders))
            result.WatchedFolders = new List<WatchedFolder>(edited.WatchedFolders);
        if (!ButtonLayoutsEqual(edited.ButtonLayouts, baseline.ButtonLayouts))
            result.ButtonLayouts = edited.ButtonLayouts.ToDictionary(pair => pair.Key, pair => pair.Value.Clone());

        return result;
    }

    private static bool UseCountsEqual(
        Dictionary<string, Dictionary<string, int>> a,
        Dictionary<string, Dictionary<string, int>> b)
    {
        if (a.Count != b.Count)
            return false;
        foreach (var (kind, countsA) in a)
        {
            if (!b.TryGetValue(kind, out var countsB) || countsA.Count != countsB.Count)
                return false;
            foreach (var (button, n) in countsA)
            {
                if (!countsB.TryGetValue(button, out int other) || n != other)
                    return false;
            }
        }
        return true;
    }

    private static bool ButtonLayoutsEqual(
        Dictionary<string, ButtonLayout> a,
        Dictionary<string, ButtonLayout> b)
    {
        if (a.Count != b.Count)
            return false;
        foreach (var (kind, layoutA) in a)
        {
            if (!b.TryGetValue(kind, out var layoutB))
                return false;
            if (!layoutA.Order.SequenceEqual(layoutB.Order, StringComparer.Ordinal) ||
                !layoutA.Hidden.SequenceEqual(layoutB.Hidden, StringComparer.Ordinal))
                return false;
        }
        return true;
    }

    public static Settings Load() => Load(FilePath);

    /// <summary>
    /// The settings in this file, or the defaults. A file that can't be read as settings (cut short by a
    /// crash, say) is kept beside it as "settings (unreadable ...).json" rather than being saved over,
    /// so presets, watched folders and button layouts can still be got back from it.
    /// </summary>
    internal static Settings Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return FromJson(File.ReadAllText(path));
        }
        catch (JsonException ex)
        {
            string kept = Path.Combine(Path.GetDirectoryName(path)!,
                $"{Path.GetFileNameWithoutExtension(path)} (unreadable {DateTime.Now:yyyy-MM-dd HH-mm-ss}).json");
            try
            {
                File.Move(path, kept);
                Log.Write($"Couldn't read settings ({ex.Message}); kept them as {Path.GetFileName(kept)} and started from the defaults.");
            }
            catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
            {
                Log.Write($"Couldn't read settings ({ex.Message}), or keep a copy ({moveEx.Message}); using the defaults.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Couldn't read settings, using defaults: {ex.Message}");
        }
        return new Settings().Normalized();
    }

    /// <summary>Settings as saved, brought up to date (also used by the tests).</summary>
    internal static Settings FromJson(string json)
    {
        var settings = JsonSerializer.Deserialize<Settings>(json, JsonOptions);
        if (settings == null)
            return new Settings().Normalized();
        // Files from before versioning have no "Version" at all: they're version 1, not the current one
        // the property starts out as.
        if (JsonNode.Parse(json)?["Version"] is null)
            settings.Version = 1;
        return settings.Migrate();
    }

    public void Save() => Save(FilePath);

    /// <summary>
    /// Writes the settings to a new file first and only then puts it in place of the old one, so a crash
    /// or power cut part-way through leaves the old settings, never half of the new ones.
    /// </summary>
    internal void Save(string path)
    {
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions);
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                file.Write(json);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Couldn't save settings: {ex.Message}");
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanupEx) when (cleanupEx is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Migrates settings from older versions to current.</summary>
    internal Settings Migrate()
    {
        // Version 1 -> 2: Added Version field, CopyToClipboardOnFinish default false (already default)
        if (Version < 2)
        {
            Version = 2;
            // CopyToClipboardOnFinish defaults to false, which is correct for v1->2
        }
        return Normalized();
    }

    /// <summary>Turns the usage count on or off. Turning it back on makes a new ID, unlinked to the old one.</summary>
    public void SetShareUsageCount(bool share)
    {
        ShareUsageCount = share;
        NormalizeUsage();
    }

    /// <summary>Whether to ask about the count: someone who had Circularity before it was on by default, and hasn't turned it on.</summary>
    public bool ShouldAskAboutUsage => WelcomeShown && !UsageChoiceMade && !ShareUsageCount;

    private void NormalizeUsage()
    {
        if (!ShareUsageCount)
        {
            UsageId = null;
            LastUsagePing = null;
        }
        else if (string.IsNullOrEmpty(UsageId))
        {
            UsageId = Guid.NewGuid().ToString();
        }
    }

    /// <summary>Clamps values from a hand-edited or older settings file into range.</summary>
    private Settings Normalized()
    {
        WheelSize = Math.Clamp(WheelSize, MinWheelSize, MaxWheelSize);
        if (!Enum.IsDefined(WheelStyle))
            WheelStyle = WheelStyle.Classic;
        Opacity = Math.Clamp(Opacity, 0.4, 1);
        AccentColor = string.IsNullOrWhiteSpace(AccentColor) ? DefaultAccent : AccentColor;
        // Still on the old default, and never picked: it was never really chosen, so it moves to the new one.
        if (!AccentChosen && string.Equals(AccentColor, OldDefaultAccent, StringComparison.OrdinalIgnoreCase))
            AccentColor = DefaultAccent;
        if (!Enum.IsDefined(GestureAppMode))
            GestureAppMode = GestureAppMode.OnlyListed;
        GestureApps = (GestureApps ?? GestureApp.Defaults.ToList())
            .OfType<GestureApp>()
            .Select(app => app with { ProcessName = GestureApp.NormalizeProcessName(app.ProcessName) })
            .Where(app => app.ProcessName.Length > 0)
            .DistinctBy(app => app.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(app => string.IsNullOrWhiteSpace(app.DisplayName) ? app with { DisplayName = app.ProcessName } : app)
            .ToList();
        Presets = (Presets ?? new()).Where(p => p is { Id.Length: > 0, Name.Length: > 0 } && (p.Resize != null) != (p.Compress != null)).ToList();
        ButtonLayouts ??= new();
        UseCounts ??= new();
        WatchedFolders = (WatchedFolders ?? new()).Where(w => w is { Id.Length: > 0, Path.Length: > 0, Action.Length: > 0 }).ToList();
        LibreOfficePath = string.IsNullOrWhiteSpace(LibreOfficePath) ? null : LibreOfficePath.Trim();
        TesseractPath = string.IsNullOrWhiteSpace(TesseractPath) ? null : TesseractPath.Trim();
        TextRecognitionLanguages = (TextRecognitionLanguages ?? new())
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        NormalizeUsage();
        return this;
    }
}

/// <summary>A saved resize or compress (exactly one of the two), shown on the wheel under its name.</summary>
/// <param name="Kind">For a compress, the kind of file it was saved from ("Image", "Video", "Document"), since
/// "80%" or "under 5 MB" mean different things for each. Older presets have none, and were for images.</param>
internal sealed record Preset(string Id, string Name, ResizeSpec? Resize = null, CompressSpec? Compress = null, string? Kind = null)
{
    public const int MaxNameLength = 14;

    public FileKind CompressesKind => Enum.TryParse<FileKind>(Kind, out var kind) ? kind : FileKind.Image;

    public Operation Operation => Resize != null ? new ResizeTo(Resize) : new CompressTo(Compress!);

    public static string NewId() => Guid.NewGuid().ToString("N")[..8];
}

/// <summary>
/// A folder Circularity watches: each new file in it gets <paramref name="Action"/>, which is a target
/// to convert to ("jpg") or a saved preset ("preset:1a2b3c4d"), like <see cref="WheelAction.Id"/>.
/// </summary>
internal sealed record WatchedFolder(string Id, string Path, string Action, bool IncludeSubfolders = false, bool Enabled = true)
{
    public const string PresetPrefix = "preset:";

    public static string NewId() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>What to do to each new file, or null when it's a preset that has since been deleted.</summary>
    public Operation? OperationFor(Settings settings)
    {
        if (!Action.StartsWith(PresetPrefix, StringComparison.Ordinal))
            return new ConvertTo(Action);
        string id = Action[PresetPrefix.Length..];
        return settings.Presets.FirstOrDefault(p => p.Id == id)?.Operation;
    }
}

/// <summary>For one kind of file: button IDs (see <see cref="WheelAction.Id"/>) in the user's order, and the hidden ones.</summary>
internal sealed class ButtonLayout
{
    public List<string> Order { get; set; } = new();
    public List<string> Hidden { get; set; } = new();

    public ButtonLayout Clone() => new() { Order = new List<string>(Order), Hidden = new List<string>(Hidden) };
}
