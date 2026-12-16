using System;
using System.Diagnostics;
using System.IO;
using Xunit;
using Circularity;

namespace Circularity.UnitTests;

public sealed class AppPathsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"CircularityAppPathsTest-{Guid.NewGuid():N}");
    private readonly string _roaming;
    private readonly string _local;
    private readonly System.Collections.Generic.List<string> _junctions = new();

    public AppPathsTests()
    {
        Directory.CreateDirectory(_root);
        _roaming = Path.Combine(_root, "Roaming");
        _local = Path.Combine(_root, "Local");
    }

    public void Dispose()
    {
        foreach (string junction in _junctions)
        {
            try
            {
                if (Path.Exists(junction))
                    Directory.Delete(junction, recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string NewDir(string name)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void Resolve_WithoutMarker_UsesNormalAppDataPaths()
    {
        string appDir = NewDir("installed");

        var paths = AppPaths.Resolve(appDir, _roaming, _local);

        Assert.False(paths.IsPortable);
        Assert.Null(paths.PortableDataFolder);
        Assert.Null(paths.FallbackReason);
        Assert.Equal(Path.Combine(_roaming, "Circularity", "settings.json"), paths.SettingsFilePath);
        Assert.Equal(Path.Combine(_local, "Circularity", "log.txt"), paths.LogFilePath);
        Assert.Equal(Path.Combine(_local, "Circularity", "crashes"), paths.CrashesFolder);
        Assert.Equal(Path.Combine(_local, "Circularity", "WebView2"), paths.WebView2Folder);
        Assert.Equal(Path.Combine(_local, "Circularity", "LibreOffice"), paths.LibreOfficeFolder);
    }

    [Fact]
    public void Resolve_WithMarkerInWritableFolder_UsesDataFolderBesideExe()
    {
        string appDir = NewDir("portable");
        File.WriteAllText(Path.Combine(appDir, AppPaths.MarkerFileName), "portable");

        var paths = AppPaths.Resolve(appDir, _roaming, _local);

        string expectedData = Path.Combine(appDir, "Data");
        Assert.True(paths.IsPortable);
        Assert.Equal(expectedData, paths.PortableDataFolder);
        Assert.Null(paths.FallbackReason);
        Assert.Equal(Path.Combine(expectedData, "settings.json"), paths.SettingsFilePath);
        Assert.Equal(Path.Combine(expectedData, "log.txt"), paths.LogFilePath);
        Assert.Equal(Path.Combine(expectedData, "crashes"), paths.CrashesFolder);
        Assert.Equal(Path.Combine(expectedData, "WebView2"), paths.WebView2Folder);
        Assert.Equal(Path.Combine(expectedData, "LibreOffice"), paths.LibreOfficeFolder);
        // The writability probe file must not be left behind.
        Assert.Equal(new[] { AppPaths.MarkerFileName }, Array.ConvertAll(Directory.GetFiles(appDir), Path.GetFileName));
    }

    [Fact]
    public void Resolve_WithDataAsJunction_WorksLikeScoopPersist()
    {
        string appDir = NewDir("scoop-app");
        string persistDir = NewDir("scoop-persist");
        File.WriteAllText(Path.Combine(appDir, AppPaths.MarkerFileName), "portable");

        string junction = Path.Combine(appDir, "Data");
        CreateJunction(junction, persistDir);

        var paths = AppPaths.Resolve(appDir, _roaming, _local);

        Assert.True(paths.IsPortable);
        Assert.Equal(junction, paths.PortableDataFolder);
        Assert.Equal(Path.Combine(junction, "settings.json"), paths.SettingsFilePath);

        // Saving through the resolved path lands inside the junction's target folder.
        new Settings { WheelSize = 310 }.Save(paths.SettingsFilePath);
        Assert.True(File.Exists(Path.Combine(persistDir, "settings.json")));
        Assert.Equal(310, Settings.Load(paths.SettingsFilePath).WheelSize);
        Assert.Empty(Directory.GetFiles(persistDir, "*.tmp"));
    }

    [Fact]
    public void Resolve_WithBrokenDataJunction_FallsBackToNormalPaths()
    {
        string appDir = NewDir("broken-junction-app");
        string targetDir = NewDir("deleted-target");
        File.WriteAllText(Path.Combine(appDir, AppPaths.MarkerFileName), "portable");

        string junction = Path.Combine(appDir, "Data");
        CreateJunction(junction, targetDir);
        Directory.Delete(targetDir);

        var paths = AppPaths.Resolve(appDir, _roaming, _local);

        Assert.False(paths.IsPortable);
        Assert.NotNull(paths.FallbackReason);
        Assert.Equal(Path.Combine(_roaming, "Circularity", "settings.json"), paths.SettingsFilePath);
    }

    [Fact]
    public void Resolve_WhenDataIsAFile_FallsBackToNormalPaths()
    {
        string appDir = NewDir("blocked-by-file");
        File.WriteAllText(Path.Combine(appDir, AppPaths.MarkerFileName), "portable");
        File.WriteAllText(Path.Combine(appDir, "Data"), "not a directory");

        var paths = AppPaths.Resolve(appDir, _roaming, _local);

        Assert.False(paths.IsPortable);
        Assert.NotNull(paths.FallbackReason);
        Assert.Contains("Data", paths.FallbackReason);
        Assert.Equal(Path.Combine(_roaming, "Circularity", "settings.json"), paths.SettingsFilePath);
    }

    [Fact]
    public void Resolve_WhenFolderNotWritable_FallsBackAndRecordsReason()
    {
        string appDir = NewDir("readonly-app");
        File.WriteAllText(Path.Combine(appDir, AppPaths.MarkerFileName), "portable");

        var paths = AppPaths.Resolve(
            appDir,
            _roaming,
            _local,
            probeWrite: _ => throw new UnauthorizedAccessException("Access denied"));

        Assert.False(paths.IsPortable);
        Assert.NotNull(paths.FallbackReason);
        Assert.Contains("Access denied", paths.FallbackReason);
        Assert.Equal(Path.Combine(_roaming, "Circularity", "settings.json"), paths.SettingsFilePath);
        Assert.Equal(Path.Combine(_local, "Circularity", "log.txt"), paths.LogFilePath);
    }

    [Fact]
    public void Resolve_WhenProbeThrowsIOException_FallsBackAndRecordsReason()
    {
        string appDir = NewDir("write-protected-usb");
        File.WriteAllText(Path.Combine(appDir, AppPaths.MarkerFileName), "portable");

        var paths = AppPaths.Resolve(
            appDir,
            _roaming,
            _local,
            probeWrite: _ => throw new IOException("The media is write protected."));

        Assert.False(paths.IsPortable);
        Assert.NotNull(paths.FallbackReason);
        Assert.Contains("write protected", paths.FallbackReason);
    }

    [Theory]
    [InlineData("https://github.com/AtharvGogia/Circularity-for-Windows/releases/tag/v0.6.2", true)]
    [InlineData("https://GITHUB.COM/AtharvGogia/Circularity-for-Windows/releases", true)]
    [InlineData("https://github.com/atharvgogia/circularity-for-windows/releases/tag/v0.6.3", true)]
    [InlineData("https://github.com/someone-else/other-repo/releases/tag/v1.0.0", false)]
    [InlineData("https://github.com/AtharvGogia/Circularity-for-Windows-evil/releases", false)]
    [InlineData("https://user@github.com/AtharvGogia/Circularity-for-Windows/releases", false)]
    [InlineData("https://user:pass@github.com/AtharvGogia/Circularity-for-Windows/releases", false)]
    [InlineData("https://github.com:8443/AtharvGogia/Circularity-for-Windows/releases", false)]
    [InlineData("http://github.com/AtharvGogia/Circularity-for-Windows/releases", false)]
    [InlineData("https://github.com.evil.example/AtharvGogia/Circularity-for-Windows/releases", false)]
    [InlineData("https://example.com/release", false)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void UpdateChecker_IsSafeGitHubUrl_AllowsOnlyOurRepoOverHttps(string? url, bool expected)
    {
        Assert.Equal(expected, UpdateChecker.IsSafeGitHubUrl(url));
        string safe = UpdateChecker.SafeReleasePageUrl(url);
        Assert.Equal(expected ? new Uri(url!).AbsoluteUri : UpdateChecker.ReleasesPage, safe);
    }

    private void CreateJunction(string linkPath, string targetPath)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        _junctions.Add(linkPath);
    }
}
