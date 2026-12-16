using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Circularity;

/// <summary>The newest published release.</summary>
/// <param name="InstallerUrl">The CircularitySetup-x.y.z.exe attached to the release, if any.</param>
internal sealed record UpdateInfo(Version Version, string Tag, string PageUrl, string? InstallerUrl, string Notes)
{
    public bool IsNewer => Version > UpdateChecker.CurrentVersion;
}

/// <summary>
/// Checks GitHub Releases for a newer Circularity and downloads its installer. Only runs when the user
/// asks. Releases are expected to be tagged like "v0.3.0" with CircularitySetup-0.3.0.exe attached.
/// </summary>
internal sealed partial class UpdateChecker
{
    public const string Repository = "AtharvGogia/Circularity-for-Windows";
    public const string ReleasesPage = $"https://github.com/{Repository}/releases";
    /// <summary>Counts downloads on their way to GitHub; see server/downloads.</summary>
    public const string DownloadGateway = "https://dl.circularity.atharvgogia.in";

    private readonly HttpClient _http;
    private readonly string _latestReleaseUrl;

    /// <param name="http">Injectable for tests; defaults to a client that identifies itself to GitHub.</param>
    public UpdateChecker(HttpClient? http = null, string? latestReleaseUrl = null)
    {
        _http = http ?? SharedClient.Value;
        _latestReleaseUrl = latestReleaseUrl ?? $"https://api.github.com/repos/{Repository}/releases/latest";
    }

    /// <summary>This build's version: major.minor.patch, plus a fourth number for a small follow-up release (0.3.3.1).</summary>
    public static Version CurrentVersion
    {
        get
        {
            var v = typeof(UpdateChecker).Assembly.GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
        }
    }

    /// <summary>The latest release, or null if none has been published (or the repository isn't public).</summary>
    public async Task<UpdateInfo?> GetLatestAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync(_latestReleaseUrl, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        ThrowIfRateLimited(response);
        response.EnsureSuccessStatusCode();

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var release = json.RootElement;
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!TryParseVersion(tag, out var version))
            throw new InvalidOperationException($"The latest release's tag \"{tag}\" isn't a version like v1.2.3.");

        string? installer = null;
        if (release.TryGetProperty("assets", out var assets))
        {
            installer = assets.EnumerateArray()
                .Where(a => InstallerName().IsMatch(a.GetProperty("name").GetString() ?? ""))
                .Select(a => a.GetProperty("browser_download_url").GetString())
                .FirstOrDefault();
        }

        string page = release.TryGetProperty("html_url", out var url) ? url.GetString() ?? ReleasesPage : ReleasesPage;
        string notes = release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
        return new UpdateInfo(version, tag, page, installer, notes.Trim());
    }

    /// <summary>
    /// GitHub allows 60 anonymous requests an hour from one internet address, which a shared network or
    /// VPN can use up. It answers 403 or 429 then, and usually says when the limit ends.
    /// </summary>
    private static void ThrowIfRateLimited(HttpResponseMessage response)
    {
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))
            return;
        string? Header(string name) => response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
        var wait = response.Headers.RetryAfter;
        bool limited = response.StatusCode == HttpStatusCode.TooManyRequests || wait != null || Header("X-RateLimit-Remaining") == "0";
        if (!limited)
            return;

        var now = DateTimeOffset.UtcNow;
        var ends = wait?.Date ?? (wait?.Delta is { } delta ? now + delta : null);
        if (ends == null && long.TryParse(Header("X-RateLimit-Reset"), out long seconds)
            && seconds > now.ToUnixTimeSeconds() && seconds < now.AddDays(1).ToUnixTimeSeconds())
        {
            ends = DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        string when = ends is { } time ? $"after {time.ToLocalTime():t}" : "later";
        throw new InvalidOperationException(
            $"GitHub limits how many requests one network can make, and yours has reached that limit. Try again {when}.");
    }

    /// <summary>What to tell the user when checking for or downloading an update fails.</summary>
    internal static string ExplainError(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: { } status } => $"GitHub answered with an error ({(int)status}). Try again in a little while.",
        HttpRequestException => "Check your internet connection and try again.",
        _ => ex.Message,
    };

    /// <summary>
    /// Downloads the release's installer to a temporary folder and checks it really is a Circularity
    /// installer before returning its path.
    /// </summary>
    public async Task<string> DownloadInstallerAsync(UpdateInfo update, IProgress<double>? progress, CancellationToken cancellationToken = default)
    {
        if (update.InstallerUrl is not { } url)
            throw new InvalidOperationException("This release has no installer attached.");
        // Only ever download from GitHub itself (it redirects to its own download servers).
        if (!IsSafeGitHubUrl(url))
        {
            string host = Uri.TryCreate(url, UriKind.Absolute, out var bad) ? bad.Host : url;
            throw new InvalidOperationException($"Refusing to download an update from {host}.");
        }
        var uri = new Uri(url);

        string folder = Path.Combine(Path.GetTempPath(), "Circularity-update");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, Path.GetFileName(uri.LocalPath));

        // Through Circularity's download gateway first, so the download is counted (anonymously: see
        // server/downloads), then straight from GitHub if the gateway has any trouble at all. Either
        // way the file comes from GitHub, and it's checked below before anything runs it.
        if (GatewayUrl(update.Tag, uri) is not { } gateway
            || !await TryDownloadAsync(gateway, path, progress, viaGateway: true, cancellationToken))
        {
            await TryDownloadAsync(uri, path, progress, viaGateway: false, cancellationToken);
        }

        if (!LooksLikeOurInstaller(path))
        {
            File.Delete(path);
            throw new InvalidOperationException("The downloaded file isn't a Circularity installer, so it was deleted.");
        }
        return path;
    }

    /// <summary>
    /// Downloads <paramref name="source"/> to <paramref name="path"/>. A gateway download returns false
    /// on any failure (so the caller can go to GitHub directly), and also unless it ended up on
    /// GitHub's own download servers; a direct download throws as before.
    /// </summary>
    private async Task<bool> TryDownloadAsync(Uri source, string path, IProgress<double>? progress, bool viaGateway, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            ThrowIfRateLimited(response);
            response.EnsureSuccessStatusCode();
            if (viaGateway && !IsGitHubDownloadHost(response.RequestMessage?.RequestUri))
                return false;
            long? total = response.Content.Headers.ContentLength;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var target = File.Create(path);
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                received += read;
                if (total > 0)
                    progress?.Report((double)received / total.Value);
            }
            return true;
        }
        catch (Exception) when (viaGateway && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>
    /// The gateway link for a release file on GitHub, like
    /// https://dl.circularity.atharvgogia.in/update/0.8.0/CircularitySetup-0.8.0.exe, or null if the
    /// tag or file name isn't one the gateway would accept (the download then goes to GitHub directly).
    /// </summary>
    internal static Uri? GatewayUrl(string tag, Uri githubUri)
    {
        string version = tag.StartsWith('v') ? tag[1..] : tag;
        string file = Path.GetFileName(githubUri.LocalPath);
        if (!GatewayVersion().IsMatch(version) || !GatewayFile().IsMatch(file))
            return null;
        return new Uri($"{DownloadGateway}/update/{version}/{file}");
    }

    /// <summary>GitHub and the servers it hands release downloads to.</summary>
    internal static bool IsGitHubDownloadHost(Uri? uri) =>
        uri is { Scheme: "https" }
        && (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>A Windows program whose version information says it's Circularity's setup, by Atharv Gogia.</summary>
    public static bool LooksLikeOurInstaller(string path)
    {
        using (var file = File.OpenRead(path))
        {
            if (file.ReadByte() != 'M' || file.ReadByte() != 'Z')
                return false;
        }
        // Inno Setup pads these fields with spaces.
        var info = FileVersionInfo.GetVersionInfo(path);
        return info.CompanyName?.Trim() == "Atharv Gogia" && info.FileDescription?.Trim() == "Circularity Setup";
    }

    /// <summary>
    /// Runs the installer as a quiet upgrade (a progress window, no questions); it closes this copy of
    /// Circularity and starts the new one when done.
    /// </summary>
    public static void StartInstaller(string installerPath) =>
        Process.Start(new ProcessStartInfo(installerPath, "/SILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH=1") { UseShellExecute = true });

    /// <summary>Whether <paramref name="url"/> is an https://github.com/ link for this repository, safe to open or download from.</summary>
    public static bool IsSafeGitHubUrl(string? url) => TryParseSafeGitHubUri(url, out _);

    /// <summary>Returns <paramref name="pageUrl"/> if it's a safe GitHub URL for this repository, otherwise <see cref="ReleasesPage"/>.</summary>
    public static string SafeReleasePageUrl(string? pageUrl) =>
        TryParseSafeGitHubUri(pageUrl, out var uri) ? uri.AbsoluteUri : ReleasesPage;

    private static bool TryParseSafeGitHubUri(string? url, out Uri uri)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out uri!)
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && uri.IsDefaultPort
            && string.IsNullOrEmpty(uri.UserInfo)
            && uri.AbsolutePath.StartsWith($"/{Repository}/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        uri = null!;
        return false;
    }

    public static bool TryParseVersion(string tag, out Version version)
    {
        var match = VersionTag().Match(tag);
        // Always four numbers, so "v0.3.3" and "v0.3.3.0" compare as equal and "v0.3.3.1" as newer.
        int Part(int group) => match.Groups[group].Success ? int.Parse(match.Groups[group].Value) : 0;
        version = match.Success ? new Version(Part(1), Part(2), Part(3), Part(4)) : new Version(0, 0, 0, 0);
        return match.Success;
    }

    // One for the app's lifetime: a new HttpClient per check would leave its connections open until
    // the garbage collector got round to them.
    private static readonly Lazy<HttpClient> SharedClient = new(CreateClient);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Circularity/{CurrentVersion}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    [GeneratedRegex(@"^v?(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?$")]
    private static partial Regex VersionTag();

    [GeneratedRegex(@"^CircularitySetup-[\d.]+\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex InstallerName();

    [GeneratedRegex(@"^\d{1,4}(\.\d{1,4}){2,3}$")]
    private static partial Regex GatewayVersion();

    [GeneratedRegex(@"^[A-Za-z0-9.-]{1,64}$")]
    private static partial Regex GatewayFile();
}
