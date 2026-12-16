using System;
using System.IO;
using System.Security;

namespace Circularity;

/// <summary>Resolved data locations for either portable mode or normal per-user folders.</summary>
internal sealed record ResolvedAppPaths(
    bool IsPortable,
    string SettingsFilePath,
    string LogFilePath,
    string CrashesFolder,
    string WebView2Folder,
    string LibreOfficeFolder,
    string? PortableDataFolder,
    string? FallbackReason);

/// <summary>
/// Decides where Circularity stores its settings, log, crash reports, WebView2 profile and LibreOffice profile.
/// Portable mode activates when <see cref="MarkerFileName"/> sits next to the exe and the data
/// location is writable; otherwise the normal per-user AppData folders are used.
/// </summary>
internal static class AppPaths
{
    public const string MarkerFileName = "portable.txt";
    public const string PortableDataFolderName = "Data";

    public static ResolvedAppPaths Current { get; } = Resolve(AppContext.BaseDirectory);

    public static bool IsPortable => Current.IsPortable;
    public static string SettingsFilePath => Current.SettingsFilePath;
    public static string LogFilePath => Current.LogFilePath;
    public static string CrashesFolder => Current.CrashesFolder;
    public static string WebView2Folder => Current.WebView2Folder;
    public static string LibreOfficeFolder => Current.LibreOfficeFolder;
    public static string? PortableDataFolder => Current.PortableDataFolder;
    public static string? FallbackReason => Current.FallbackReason;

    /// <summary>
    /// Computes the data paths for <paramref name="baseDirectory"/>. Parameters beyond the base
    /// directory are injectable for tests.
    /// </summary>
    internal static ResolvedAppPaths Resolve(
        string baseDirectory,
        string? roamingAppData = null,
        string? localAppData = null,
        Action<string>? probeWrite = null)
    {
        string roaming = roamingAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string local = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        ResolvedAppPaths Normal(string? fallbackReason = null) => new(
            IsPortable: false,
            SettingsFilePath: Path.Combine(roaming, "Circularity", "settings.json"),
            LogFilePath: Path.Combine(local, "Circularity", "log.txt"),
            CrashesFolder: Path.Combine(local, "Circularity", "crashes"),
            WebView2Folder: Path.Combine(local, "Circularity", "WebView2"),
            LibreOfficeFolder: Path.Combine(local, "Circularity", "LibreOffice"),
            PortableDataFolder: null,
            FallbackReason: fallbackReason);

        if (string.IsNullOrWhiteSpace(baseDirectory))
            return Normal();

        string markerPath = Path.Combine(baseDirectory, MarkerFileName);
        if (!File.Exists(markerPath))
            return Normal();

        string dataDir = Path.Combine(baseDirectory, PortableDataFolderName);
        if (File.Exists(dataDir))
            return Normal($"A file already exists at {dataDir}, so the {PortableDataFolderName} folder can't be created.");

        // If Data already exists (including as a Scoop persist junction into scoop\persist),
        // probe inside Data itself so the junction target is verified and a read-only app folder
        // with a writable Data junction still works. Also probe dataDir if Path.Exists(dataDir)
        // is true (e.g. a broken junction), which fails cleanly below.
        string probeDir = Directory.Exists(dataDir) || Path.Exists(dataDir) ? dataDir : baseDirectory;
        try
        {
            (probeWrite ?? ProbeDirectoryWritable)(probeDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return Normal($"{probeDir} isn't writable ({ex.Message}).");
        }

        return new ResolvedAppPaths(
            IsPortable: true,
            SettingsFilePath: Path.Combine(dataDir, "settings.json"),
            LogFilePath: Path.Combine(dataDir, "log.txt"),
            CrashesFolder: Path.Combine(dataDir, "crashes"),
            WebView2Folder: Path.Combine(dataDir, "WebView2"),
            LibreOfficeFolder: Path.Combine(dataDir, "LibreOffice"),
            PortableDataFolder: dataDir,
            FallbackReason: null);
    }

    private static void ProbeDirectoryWritable(string directory)
    {
        string probeFile = Path.Combine(directory, $".circularity-write-test-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(probeFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.WriteByte(0);
        }
        finally
        {
            if (File.Exists(probeFile))
                File.Delete(probeFile);
        }
    }
}
