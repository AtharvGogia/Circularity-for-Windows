using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Circularity.Engine;

/// <summary>A usable LibreOffice installation on this PC.</summary>
/// <param name="ExePath">Full local path to <c>soffice.exe</c>.</param>
/// <param name="RunnerPath"><c>soffice.com</c> beside <c>soffice.exe</c> when present (so headless runs wait properly and stream output), otherwise <c>soffice.exe</c>.</param>
/// <param name="Version">Version read from <c>soffice.exe</c>'s file properties, if available.</param>
internal sealed record LibreOfficeInstallation(string ExePath, string RunnerPath, string? Version);

/// <summary>
/// Locates an optional LibreOffice installation (user-chosen copy first, then registry, then Program Files).
/// Cached briefly so opening the wheel stays cheap while newly installed copies are noticed without restarting.
/// </summary>
internal static class LibreOffice
{
    public const string DownloadPage = "https://www.libreoffice.org/download/";

    private const string ExeFileName = "soffice.exe";
    private const string ComFileName = "soffice.com";

    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(5);
    private static readonly object CacheLock = new();
    private static string? _cachedChosenPath;
    private static LibreOfficeInstallation? _cachedResult;
    private static long _cacheExpiresAt;

    /// <summary>
    /// Finds a usable LibreOffice installation: <paramref name="chosenPath"/> first, then 64-bit and
    /// 32-bit registry entries, then Program Files. Only full local paths are accepted.
    /// </summary>
    public static LibreOfficeInstallation? Find(string? chosenPath = null, bool bypassCache = false)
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

        var result = FindIn(normalizedChosen.Length > 0 ? normalizedChosen : null, SystemCandidates(), File.Exists, ReadVersion);

        lock (CacheLock)
        {
            _cachedChosenPath = normalizedChosen;
            _cachedResult = result;
            _cacheExpiresAt = Environment.TickCount64 + (long)CacheDuration.TotalMilliseconds;
        }
        return result;
    }

    /// <summary>Clears the short lookup cache so the next <see cref="Find"/> checks disk and registry again.</summary>
    public static void InvalidateCache()
    {
        lock (CacheLock)
            _cacheExpiresAt = 0;
    }

    /// <summary>
    /// Checks <paramref name="chosenPath"/> then <paramref name="candidates"/> using injectable file checks
    /// for unit tests. Only full local paths pointing to <c>soffice.exe</c> are accepted.
    /// </summary>
    internal static LibreOfficeInstallation? FindIn(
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

    /// <summary>Whether <paramref name="path"/> is a full local path to an existing <c>soffice.exe</c>.</summary>
    internal static bool IsValidChosenPath(string? path, Func<string, bool>? fileExists = null) =>
        NormalizeCandidate(path) is { } exe && (fileExists ?? File.Exists)(exe);

    /// <summary>True only for drive-rooted local paths (rejects relative paths, UNC shares and device paths).</summary>
    internal static bool IsFullLocalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        string trimmed = path.Trim();
        return trimmed.Length >= 3
            && char.IsAsciiLetter(trimmed[0])
            && trimmed[1] == ':'
            && (trimmed[2] == '\\' || trimmed[2] == '/')
            && !trimmed.StartsWith(@"\\", StringComparison.Ordinal)
            && Path.IsPathFullyQualified(trimmed);
    }

    private static LibreOfficeInstallation? TryBuildInstallation(
        string? rawPath,
        Func<string, bool> fileExists,
        Func<string, string?>? readVersion)
    {
        if (NormalizeCandidate(rawPath) is not { } exePath || !fileExists(exePath))
            return null;
        string? dir = Path.GetDirectoryName(exePath);
        string runnerPath = exePath;
        if (!string.IsNullOrEmpty(dir))
        {
            string comPath = Path.Combine(dir, ComFileName);
            if (fileExists(comPath))
                runnerPath = comPath;
        }
        string? version = (readVersion ?? ReadVersion)(exePath);
        return new LibreOfficeInstallation(exePath, runnerPath, version);
    }

    private static string? NormalizeCandidate(string? rawPath) =>
        NormalizeCandidate(rawPath, ExeFileName);

    /// <summary>Validates that <paramref name="rawPath"/> is a full local path to <paramref name="expectedFileName"/>.</summary>
    internal static string? NormalizeCandidate(string? rawPath, string expectedFileName)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return null;
        string cleaned = rawPath.Trim().Trim('"').Trim();
        if (!IsFullLocalPath(cleaned))
            return null;
        if (!string.Equals(Path.GetFileName(cleaned), expectedFileName, StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            return Path.GetFullPath(cleaned);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static IEnumerable<string?> SystemCandidates()
    {
        // Registry: 64-bit view first, then 32-bit view, under HKLM and HKCU.
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                if (ReadRegistryPath(hive, view, @"SOFTWARE\LibreOffice\UNO\InstallPath", null, isDirectory: true) is { } uno)
                    yield return uno;
                if (ReadRegistryPath(hive, view, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\soffice.exe", null, isDirectory: false) is { } appPath)
                    yield return appPath;
            }
        }

        // Standard Program Files locations as a fallback.
        string pf64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(pf64))
            yield return Path.Combine(pf64, "LibreOffice", "program", ExeFileName);

        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(pf86) && !string.Equals(pf86, pf64, StringComparison.OrdinalIgnoreCase))
            yield return Path.Combine(pf86, "LibreOffice", "program", ExeFileName);
    }

    private static string? ReadRegistryPath(RegistryHive hive, RegistryView view, string subKey, string? valueName, bool isDirectory) =>
        ReadRegistryPath(hive, view, subKey, valueName, ExeFileName, isDirectory);

    /// <summary>Reads a local executable or install-folder path from the Windows registry, never accepting relative or UNC paths.</summary>
    internal static string? ReadRegistryPath(RegistryHive hive, RegistryView view, string subKey, string? valueName, string exeFileName, bool isDirectory)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(subKey);
            if (key?.GetValue(valueName) is not string raw || string.IsNullOrWhiteSpace(raw))
                return null;
            string cleaned = raw.Trim().Trim('"').Trim();
            if (!IsFullLocalPath(cleaned))
                return null;
            if (isDirectory && !string.Equals(Path.GetFileName(cleaned), exeFileName, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(cleaned, exeFileName);
            return cleaned;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    internal static string? ReadVersion(string exePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            string? version = !string.IsNullOrWhiteSpace(info.ProductVersion) ? info.ProductVersion
                : !string.IsNullOrWhiteSpace(info.FileVersion) ? info.FileVersion
                : null;
            return version?.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException)
        {
            return null;
        }
    }
}
