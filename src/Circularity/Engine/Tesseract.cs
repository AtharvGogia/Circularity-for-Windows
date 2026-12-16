using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace Circularity.Engine;

/// <summary>A usable Tesseract OCR installation on this PC.</summary>
/// <param name="ExePath">Full local path to <c>tesseract.exe</c>.</param>
/// <param name="Version">Version read from <c>tesseract --version</c> or file properties, if available.</param>
internal sealed record TesseractInstallation(string ExePath, string? Version);

/// <summary>Languages reported by <c>tesseract --list-langs</c> (excluding <c>osd</c> and <c>script/...</c>).</summary>
/// <param name="Codes">Usable language codes, sorted alphabetically.</param>
/// <param name="HasOsd">Whether <c>osd</c> (orientation and script detection) is installed, needed for <c>--psm 1</c>.</param>
internal sealed record TesseractLanguages(IReadOnlyList<string> Codes, bool HasOsd)
{
    public static readonly TesseractLanguages Empty = new(Array.Empty<string>(), HasOsd: false);
}

/// <summary>
/// Locates an optional, user-installed Tesseract OCR copy (user-chosen path first, then registry,
/// then Program Files and per-user Programs). Also queries installed languages and maps Tesseract's
/// codes to readable names. Everything is cached so opening the wheel stays cheap while newly
/// installed copies or language packs are noticed without restarting.
/// </summary>
internal static class Tesseract
{
    public const string DownloadPage = "https://github.com/tesseract-ocr/tesseract/releases/latest";

    private const string ExeFileName = "tesseract.exe";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly object CacheLock = new();
    private static string? _cachedChosenPath;
    private static TesseractInstallation? _cachedResult;
    private static long _cacheExpiresAt;

    private static readonly object VersionCacheLock = new();
    private static string? _cachedVersionExe;
    private static long _cachedVersionTicks;
    private static string? _cachedVersion;

    private static readonly object LanguagesCacheLock = new();
    private static string? _cachedLangExe;
    private static string? _cachedTessdataDir;
    private static long _cachedTessdataTicks;
    private static TesseractLanguages? _cachedLanguages;
    private static long _languagesRetryAt;

    /// <summary>How soon to ask again after Tesseract didn't answer, say because the PC was busy.</summary>
    private static readonly TimeSpan LanguagesRetry = TimeSpan.FromMinutes(1);

    // Tesseract-specific language codes that don't match a single CultureInfo three-letter ISO code.
    private static readonly Dictionary<string, string> SpecialLanguageNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chi_sim"] = "Chinese (Simplified)",
        ["chi_sim_vert"] = "Chinese (Simplified, vertical)",
        ["chi_tra"] = "Chinese (Traditional)",
        ["chi_tra_vert"] = "Chinese (Traditional, vertical)",
        ["jpn_vert"] = "Japanese (vertical)",
        ["kor_vert"] = "Korean (vertical)",
        ["srp_latn"] = "Serbian (Latin)",
        ["uzb_cyrl"] = "Uzbek (Cyrillic)",
        ["aze_cyrl"] = "Azerbaijani (Cyrillic)",
        ["deu_latf"] = "German (Fraktur)",
        ["frk"] = "German (Fraktur)",
        ["ita_old"] = "Italian (Old)",
        ["spa_old"] = "Spanish (Old)",
        ["frm"] = "French (Middle)",
        ["enm"] = "English (Middle)",
        ["grc"] = "Greek (Ancient)",
        ["lat"] = "Latin",
        ["san"] = "Sanskrit",
        ["epo"] = "Esperanto",
        ["kur_ara"] = "Kurdish (Arabic)",
        ["kmr"] = "Kurdish (Northern)",
        ["bod"] = "Tibetan",
        ["dzo"] = "Dzongkha",
        ["fil"] = "Filipino",
        ["tgl"] = "Tagalog",
        ["equ"] = "Math / equations",
        ["snum"] = "Serial numbers",
    };

    private static readonly Lazy<Dictionary<string, string>> IsoToEnglishName = new(BuildIsoLanguageMap);

    /// <summary>
    /// Finds a usable Tesseract installation: <paramref name="chosenPath"/> first, then 64-bit and
    /// 32-bit registry entries under HKLM and HKCU, then Program Files and
    /// <c>%LOCALAPPDATA%\Programs\Tesseract-OCR</c>. Only full local paths are accepted.
    /// </summary>
    public static TesseractInstallation? Find(string? chosenPath = null, bool bypassCache = false)
    {
        string normalizedChosen = chosenPath?.Trim() ?? "";
        long now = Environment.TickCount64;

        if (!bypassCache)
        {
            lock (CacheLock)
            {
                if (now < _cacheExpiresAt && string.Equals(_cachedChosenPath, normalizedChosen, StringComparison.OrdinalIgnoreCase))
                    return _cachedResult;
            }
        }

        var result = FindIn(normalizedChosen.Length > 0 ? normalizedChosen : null, SystemCandidates(), File.Exists, ReadVersionCached);

        lock (CacheLock)
        {
            _cachedChosenPath = normalizedChosen;
            _cachedResult = result;
            _cacheExpiresAt = Environment.TickCount64 + (long)CacheDuration.TotalMilliseconds;
        }
        return result;
    }

    /// <summary>Clears the lookup and language caches so the next call checks disk and registry again.</summary>
    public static void InvalidateCache()
    {
        lock (CacheLock)
            _cacheExpiresAt = 0;
        lock (LanguagesCacheLock)
            _cachedLanguages = null;
        lock (VersionCacheLock)
            _cachedVersionExe = null;
    }

    /// <summary>
    /// Checks <paramref name="chosenPath"/> then <paramref name="candidates"/> using injectable file checks
    /// for unit tests. Only full local paths pointing to <c>tesseract.exe</c> are accepted.
    /// </summary>
    internal static TesseractInstallation? FindIn(
        string? chosenPath,
        IEnumerable<string?> candidates,
        Func<string, bool> fileExists,
        Func<string, string?>? readVersion = null)
    {
        if (TryBuildInstallation(chosenPath, fileExists, readVersion) is { } chosen)
            return chosen;

        foreach (string? candidate in candidates)
        {
            if (TryBuildInstallation(candidate, fileExists, readVersion) is { } found)
                return found;
        }
        return null;
    }

    /// <summary>Whether <paramref name="path"/> is a full local path to an existing <c>tesseract.exe</c>.</summary>
    internal static bool IsValidChosenPath(string? path, Func<string, bool>? fileExists = null) =>
        LibreOffice.NormalizeCandidate(path, ExeFileName) is { } exe && (fileExists ?? File.Exists)(exe);

    /// <summary>
    /// Queries installed languages via <c>tesseract --list-langs</c>, cached by executable path and
    /// the <c>tessdata</c> folder's last write time so adding a language pack is picked up automatically.
    /// </summary>
    public static TesseractLanguages ListLanguages(string exePath, bool bypassCache = false)
    {
        string? normalized = LibreOffice.NormalizeCandidate(exePath, ExeFileName);
        if (normalized == null || !File.Exists(normalized))
            return TesseractLanguages.Empty;

        string tessdataDir = TessdataDirectory(normalized);
        long tessdataTicks = SafeDirectoryWriteTicks(tessdataDir);

        if (!bypassCache)
        {
            lock (LanguagesCacheLock)
            {
                if (_cachedLanguages != null
                    && string.Equals(_cachedLangExe, normalized, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(_cachedTessdataDir, tessdataDir, StringComparison.OrdinalIgnoreCase)
                    && _cachedTessdataTicks == tessdataTicks
                    && Environment.TickCount64 < _languagesRetryAt)
                {
                    return _cachedLanguages;
                }
            }
        }

        string? output = RunProbe(normalized, "--list-langs");
        var parsed = output != null ? ParseListLangs(output) : TesseractLanguages.Empty;

        lock (LanguagesCacheLock)
        {
            _cachedLangExe = normalized;
            _cachedTessdataDir = tessdataDir;
            _cachedTessdataTicks = tessdataTicks;
            _cachedLanguages = parsed;
            _languagesRetryAt = parsed.Codes.Count > 0 ? long.MaxValue : Environment.TickCount64 + (long)LanguagesRetry.TotalMilliseconds;
        }
        return parsed;
    }

    /// <summary>
    /// Parses the output of <c>tesseract --list-langs</c>: skips the header line, notes whether
    /// <c>osd</c> is installed (for <c>--psm 1</c>), and filters out <c>osd</c> and <c>script/...</c> entries.
    /// </summary>
    internal static TesseractLanguages ParseListLangs(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return TesseractLanguages.Empty;

        var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
            return TesseractLanguages.Empty;

        bool hasOsd = false;
        var codes = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // First line is always the header ("List of available languages in ...").
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.Length == 0 || line.Contains(':') || line.IndexOfAny(new[] { ' ', '\t' }) >= 0)
                continue;
            if (string.Equals(line, "osd", StringComparison.OrdinalIgnoreCase))
            {
                hasOsd = true;
                continue;
            }
            if (line.StartsWith("script/", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("script\\", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (seen.Add(line))
                codes.Add(line);
        }

        codes.Sort(StringComparer.OrdinalIgnoreCase);
        return new TesseractLanguages(codes, hasOsd);
    }

    /// <summary>
    /// Picks the active language codes from the user's saved selection and what Tesseract actually
    /// has installed. Saved codes that were uninstalled are ignored; if none remain (or nothing was
    /// saved yet), falls back to Windows' display/input language if installed, else <c>eng</c>, else
    /// the first installed language.
    /// </summary>
    internal static IReadOnlyList<string> ResolveLanguages(
        IReadOnlyList<string>? saved,
        IReadOnlyList<string> installed,
        IEnumerable<CultureInfo>? preferredCultures = null)
    {
        if (installed.Count == 0)
            return Array.Empty<string>();

        var installedByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string code in installed)
            installedByKey.TryAdd(code, code);

        if (saved != null && saved.Count > 0)
        {
            var matched = new List<string>();
            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string code in saved)
            {
                if (installedByKey.TryGetValue(code.Trim(), out string? actual) && added.Add(actual))
                    matched.Add(actual);
            }
            if (matched.Count > 0)
                return matched;
        }

        foreach (var culture in preferredCultures ?? DefaultPreferredCultures())
        {
            string? candidate = CultureToTesseractCode(culture);
            if (candidate != null && installedByKey.TryGetValue(candidate, out string? actual))
                return new[] { actual };
        }

        if (installedByKey.TryGetValue("eng", out string? eng))
            return new[] { eng };

        return new[] { installed[0] };
    }

    /// <summary>Joins language codes into Tesseract's <c>-l</c> argument (e.g. <c>"eng+deu"</c>).</summary>
    internal static string JoinLanguages(IReadOnlyList<string> codes) => string.Join('+', codes);

    /// <summary>
    /// Friendly display name for a Tesseract language code (e.g. <c>eng</c> → <c>English</c>,
    /// <c>chi_sim</c> → <c>Chinese (Simplified)</c>), falling back to the raw code if unknown.
    /// </summary>
    internal static string LanguageDisplayName(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return "";
        string trimmed = code.Trim();
        if (SpecialLanguageNames.TryGetValue(trimmed, out string? special))
            return special;
        if (IsoToEnglishName.Value.TryGetValue(trimmed, out string? iso))
            return iso;
        return trimmed;
    }

    /// <summary>Parses a clean version number from <c>tesseract --version</c>'s first line (e.g. <c>"tesseract v5.5.3.20260724"</c> → <c>"5.5.3"</c>).</summary>
    internal static string? ParseVersionOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;
        string first = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? "";
        if (first.Length == 0)
            return null;

        var parts = first.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string raw = parts.Length >= 2 && string.Equals(parts[0], "tesseract", StringComparison.OrdinalIgnoreCase)
            ? parts[1]
            : parts[0];
        return CleanVersion(raw);
    }

    internal static string? CleanVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        string v = raw.Trim();
        if (v.StartsWith('v') || v.StartsWith('V'))
            v = v[1..];
        if (v.Length == 0 || !char.IsAsciiDigit(v[0]))
            return null;

        // UB-Mannheim Windows builds append an 8-digit build date (e.g. 5.5.3.20260724); drop that
        // date stamp so Settings shows a clean "Tesseract 5.5.3".
        string[] segments = v.Split('.');
        if (segments.Length == 4 && segments[3].Length == 8 && segments[3].All(char.IsAsciiDigit))
            return string.Join('.', segments[0], segments[1], segments[2]);
        return v;
    }

    private static TesseractInstallation? TryBuildInstallation(
        string? rawPath,
        Func<string, bool> fileExists,
        Func<string, string?>? readVersion)
    {
        if (LibreOffice.NormalizeCandidate(rawPath, ExeFileName) is not { } exePath || !fileExists(exePath))
            return null;
        string? version = (readVersion ?? ReadVersionCached)(exePath);
        return new TesseractInstallation(exePath, version);
    }

    private static IEnumerable<string?> SystemCandidates()
    {
        // Registry: 64-bit view first, then 32-bit view, under HKLM and HKCU.
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                if (LibreOffice.ReadRegistryPath(hive, view, @"SOFTWARE\Tesseract-OCR", "InstallDir", ExeFileName, isDirectory: true) is { } installDir)
                    yield return installDir;
                if (LibreOffice.ReadRegistryPath(hive, view, @"SOFTWARE\Tesseract-OCR", "Path", ExeFileName, isDirectory: true) is { } regPath)
                    yield return regPath;
                if (LibreOffice.ReadRegistryPath(hive, view, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\tesseract.exe", null, ExeFileName, isDirectory: false) is { } appPath)
                    yield return appPath;
            }
        }

        // Standard Program Files and per-user Programs locations as a fallback.
        string pf64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(pf64))
            yield return Path.Combine(pf64, "Tesseract-OCR", ExeFileName);

        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(pf86) && !string.Equals(pf86, pf64, StringComparison.OrdinalIgnoreCase))
            yield return Path.Combine(pf86, "Tesseract-OCR", ExeFileName);

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
            yield return Path.Combine(localAppData, "Programs", "Tesseract-OCR", ExeFileName);
    }

    private static string? ReadVersionCached(string exePath)
    {
        long ticks = SafeFileWriteTicks(exePath);
        lock (VersionCacheLock)
        {
            if (string.Equals(_cachedVersionExe, exePath, StringComparison.OrdinalIgnoreCase) && _cachedVersionTicks == ticks)
                return _cachedVersion;
        }

        // Tesseract's Windows exe usually lacks Win32 FileVersionInfo; check it first (free), then fall back to --version.
        string? version = CleanVersion(LibreOffice.ReadVersion(exePath))
            ?? ParseVersionOutput(RunProbe(exePath, "--version"));

        lock (VersionCacheLock)
        {
            _cachedVersionExe = exePath;
            _cachedVersionTicks = ticks;
            _cachedVersion = version;
        }
        return version;
    }

    private static string? RunProbe(string exePath, string argument)
    {
        try
        {
            var startInfo = new ProcessStartInfo(exePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8NoBom,
                StandardErrorEncoding = Utf8NoBom,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.SystemDirectory,
            };
            startInfo.ArgumentList.Add(argument);

            using var job = ChildProcessJob.TryCreate();
            using var process = Process.Start(startInfo);
            if (process == null)
                return null;
            job?.TryAssign(process);

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit((int)ProbeTimeout.TotalMilliseconds))
            {
                KillProcessTree(process);
                return null;
            }

            string stdout = stdoutTask.Wait(TimeSpan.FromSeconds(2)) ? stdoutTask.Result : "";
            string stderr = stderrTask.Wait(TimeSpan.FromSeconds(2)) ? stderrTask.Result : "";
            // Some Tesseract builds print --list-langs or --version to stderr; prefer stdout when present.
            return !string.IsNullOrWhiteSpace(stdout) ? stdout : stderr;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string TessdataDirectory(string exePath)
    {
        string? envPrefix = Environment.GetEnvironmentVariable("TESSDATA_PREFIX");
        if (!string.IsNullOrWhiteSpace(envPrefix))
        {
            string trimmed = envPrefix.Trim().Trim('"');
            if (Directory.Exists(trimmed))
                return trimmed;
        }
        return Path.Combine(Path.GetDirectoryName(exePath) ?? "", "tessdata");
    }

    private static long SafeFileWriteTicks(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path).Ticks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static long SafeDirectoryWriteTicks(string path)
    {
        try
        {
            return Directory.Exists(path) ? Directory.GetLastWriteTimeUtc(path).Ticks : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static IEnumerable<CultureInfo> DefaultPreferredCultures()
    {
        yield return CultureInfo.CurrentUICulture;
        if (!CultureInfo.CurrentCulture.Equals(CultureInfo.CurrentUICulture))
            yield return CultureInfo.CurrentCulture;
    }

    internal static string? CultureToTesseractCode(CultureInfo? culture)
    {
        if (culture == null || string.IsNullOrEmpty(culture.Name))
            return null;

        string name = culture.Name;
        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            if (name.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("-TW", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("-HK", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("-MO", StringComparison.OrdinalIgnoreCase))
            {
                return "chi_tra";
            }
            return "chi_sim";
        }
        if (name.StartsWith("sr-Latn", StringComparison.OrdinalIgnoreCase))
            return "srp_latn";

        string iso = culture.ThreeLetterISOLanguageName;
        return string.IsNullOrWhiteSpace(iso) ? null : iso.ToLowerInvariant();
    }

    private static Dictionary<string, string> BuildIsoLanguageMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            string iso = culture.ThreeLetterISOLanguageName;
            if (string.IsNullOrEmpty(iso) || iso.Length != 3 || string.IsNullOrEmpty(culture.EnglishName))
                continue;
            // Prefer the plain language name without a script qualifier when a bare neutral culture exists.
            if (!map.ContainsKey(iso) || !culture.Name.Contains('-'))
                map[iso] = culture.EnglishName;
        }
        return map;
    }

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
}
