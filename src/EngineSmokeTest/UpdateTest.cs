using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Circularity;

namespace EngineSmokeTest;

/// <summary>
/// Checks the updater against fake GitHub responses (newer / same version / no releases), its download
/// safety checks, and finally asks the real GitHub API once, reporting whatever it says.
/// </summary>
internal static class UpdateTest
{
    private const string Api = "https://api.github.com/repos/test/test/releases/latest";

    public static async Task<int> Run(string? realInstaller)
    {
        int failures = 0;
        void Check(string name, bool ok, string detail = "")
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name,-48} {detail}");
            if (!ok)
                failures++;
        }

        var current = UpdateChecker.CurrentVersion;
        var newer = new Version(current.Major, current.Minor + 1, 0);
        string installerUrl = $"https://github.com/{UpdateChecker.Repository}/releases/download/v{newer}/CircularitySetup-{newer}.exe";

        // A newer release with an installer attached.
        var latest = await Checker(_ => Json(Release($"v{newer}", installerUrl))).GetLatestAsync();
        Check("newer release is offered", latest is { IsNewer: true } && latest.InstallerUrl == installerUrl, $"{latest?.Version}");

        // The winget copy (-winget.exe) is ignored even when it appears first in the asset list.
        string wingetUrl = $"https://github.com/{UpdateChecker.Repository}/releases/download/v{newer}/CircularitySetup-{newer}-winget.exe";
        string wingetFirstJson = $$"""
            {
              "tag_name": "v{{newer}}",
              "html_url": "https://github.com/{{UpdateChecker.Repository}}/releases/tag/v{{newer}}",
              "body": "What's new",
              "assets": [
                { "name": "CircularitySetup-{{newer}}-winget.exe", "browser_download_url": "{{wingetUrl}}" },
                { "name": "CircularitySetup-{{newer}}.exe", "browser_download_url": "{{installerUrl}}" }
              ]
            }
            """;
        var withWinget = await Checker(_ => Json(wingetFirstJson)).GetLatestAsync();
        Check("winget installer asset is skipped when listed first", withWinget?.InstallerUrl == installerUrl, withWinget?.InstallerUrl ?? "null");

        string onlyWingetJson = $$"""
            {
              "tag_name": "v{{newer}}",
              "html_url": "https://github.com/{{UpdateChecker.Repository}}/releases/tag/v{{newer}}",
              "body": "What's new",
              "assets": [
                { "name": "CircularitySetup-{{newer}}-winget.exe", "browser_download_url": "{{wingetUrl}}" }
              ]
            }
            """;
        var onlyWinget = await Checker(_ => Json(onlyWingetJson)).GetLatestAsync();
        Check("release with only winget asset has no installer", onlyWinget?.InstallerUrl == null, onlyWinget?.InstallerUrl ?? "null");

        // The same version.
        latest = await Checker(_ => Json(Release($"v{current}", installerUrl))).GetLatestAsync();
        Check("same version isn't offered", latest is { IsNewer: false }, $"{latest?.Version}");

        // Nothing published yet (or the repository is private).
        latest = await Checker(_ => new HttpResponseMessage(HttpStatusCode.NotFound)).GetLatestAsync();
        Check("no releases is reported as none", latest == null);

        // GitHub's hourly limit says so, with the time it ends, rather than blaming the connection.
        async Task<string> CheckError(HttpStatusCode status, params (string Name, string Value)[] headers)
        {
            try
            {
                await Checker(_ =>
                {
                    var response = new HttpResponseMessage(status);
                    foreach (var (name, value) in headers)
                        response.Headers.TryAddWithoutValidation(name, value);
                    return response;
                }).GetLatestAsync();
                return "";
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
            {
                return UpdateChecker.ExplainError(ex);
            }
        }
        var resets = DateTimeOffset.UtcNow.AddMinutes(25);
        string limited = await CheckError(HttpStatusCode.Forbidden,
            ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset", resets.ToUnixTimeSeconds().ToString()));
        Check("the rate limit is named, with when it ends",
            limited.Contains("limit") && limited.Contains(resets.ToLocalTime().ToString("t")), limited);
        string retry = await CheckError(HttpStatusCode.TooManyRequests, ("Retry-After", "60"));
        Check("a 429 with Retry-After is a rate limit too", retry.Contains("limit") && retry.Contains("after"), retry);
        string bare = await CheckError(HttpStatusCode.TooManyRequests, ("X-RateLimit-Reset", "nonsense"));
        Check("a rate limit without a usable time still reads well", bare.Contains("limit") && bare.Contains("later"), bare);
        string forbidden = await CheckError(HttpStatusCode.Forbidden, ("X-RateLimit-Remaining", "12"));
        Check("another 403 isn't called a rate limit", forbidden.Contains("403") && !forbidden.Contains("limit"), forbidden);
        string down = await CheckError(HttpStatusCode.ServiceUnavailable);
        Check("a GitHub outage isn't called a connection problem", down.Contains("503") && !down.Contains("internet"), down);
        Check("no answer at all is a connection problem",
            UpdateChecker.ExplainError(new HttpRequestException("No such host is known.")).Contains("internet connection"));

        // Downloads only from github.com.
        var elsewhere = new UpdateInfo(newer, "v", "", "https://example.com/CircularitySetup.exe", "");
        bool refused = await Throws(() => Checker(_ => Bytes(new byte[] { 0x4D, 0x5A })).DownloadInstallerAsync(elsewhere, null));
        Check("downloads from other sites are refused", refused);

        // A file that isn't our installer is rejected and deleted.
        var update = new UpdateInfo(newer, $"v{newer}", "", installerUrl, "");
        var fake = Encoding.ASCII.GetBytes("MZ this is not an installer");
        string fakePath = Path.Combine(Path.GetTempPath(), "Circularity-update", $"CircularitySetup-{newer}.exe");
        bool rejected = await Throws(() => Checker(_ => Bytes(fake)).DownloadInstallerAsync(update, null));
        Check("a fake installer is rejected and deleted", rejected && !File.Exists(fakePath));

        // Downloads go through the download gateway first and fall back to GitHub.
        var gateway = UpdateChecker.GatewayUrl($"v{newer}", new Uri(installerUrl));
        Check("gateway link is built from the release file",
            gateway?.AbsoluteUri == $"{UpdateChecker.DownloadGateway}/update/{newer}/CircularitySetup-{newer}.exe", $"{gateway}");
        Check("odd tags skip the gateway", UpdateChecker.GatewayUrl("nightly", new Uri(installerUrl)) == null);

        async Task<string> Hosts(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            var seen = new System.Collections.Generic.List<string>();
            await Throws(() => Checker(r => { seen.Add(r.RequestUri!.Host); return respond(r); }).DownloadInstallerAsync(update, null));
            return string.Join(" > ", seen);
        }
        string viaGateway = await Hosts(r => r.RequestUri!.Host == "dl.circularity.atharvgogia.in"
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fake),
                // What a followed redirect looks like: the response's request is the final one.
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://release-assets.githubusercontent.com/file"),
            }
            : Bytes(fake));
        Check("a working gateway is used on its own", viaGateway == "dl.circularity.atharvgogia.in", viaGateway);
        string downGateway = await Hosts(r => r.RequestUri!.Host == "dl.circularity.atharvgogia.in"
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : Bytes(fake));
        Check("a failing gateway falls back to GitHub", downGateway == "dl.circularity.atharvgogia.in > github.com", downGateway);
        string strayGateway = await Hosts(r => r.RequestUri!.Host == "dl.circularity.atharvgogia.in"
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fake),
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://example.com/file"),
            }
            : Bytes(fake));
        Check("a gateway landing off GitHub falls back", strayGateway == "dl.circularity.atharvgogia.in > github.com", strayGateway);

        // The real installer passes the check.
        if (realInstaller != null && File.Exists(realInstaller))
        {
            double lastProgress = 0;
            string path = await Checker(_ => Bytes(File.ReadAllBytes(realInstaller)))
                .DownloadInstallerAsync(update, new SyncProgress(p => lastProgress = p));
            Check("a real Circularity installer is accepted", File.Exists(path) && UpdateChecker.LooksLikeOurInstaller(path),
                $"progress reached {lastProgress:P0}");
            File.Delete(path);
        }
        else
        {
            Console.WriteLine("skip  real installer check (build the installer first)");
        }

        // The real thing, for information only.
        try
        {
            var live = await new UpdateChecker().GetLatestAsync();
            Console.WriteLine(live == null
                ? $"info  GitHub ({UpdateChecker.Repository}): no public releases yet"
                : $"info  GitHub ({UpdateChecker.Repository}): latest is {live.Version}, installer {(live.InstallerUrl != null ? "attached" : "missing")}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"info  GitHub check failed: {ex.Message}");
        }

        return failures == 0 ? 0 : 1;
    }

    private static UpdateChecker Checker(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new HttpClient(new FakeHandler(respond)), Api);

    private static string Release(string tag, string installerUrl) => $$"""
        {
          "tag_name": "{{tag}}",
          "html_url": "https://github.com/{UpdateChecker.Repository}/releases/tag/{{tag}}",
          "body": "What's new",
          "assets": [
            { "name": "notes.txt", "browser_download_url": "https://github.com/test/test/notes.txt" },
            { "name": "{{Path.GetFileName(installerUrl)}}", "browser_download_url": "{{installerUrl}}" }
          ]
        }
        """;

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Bytes(byte[] body) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private static async Task<bool> Throws(Func<Task> action)
    {
        try
        {
            await action();
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
