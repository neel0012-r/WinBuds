using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

namespace WinBuds.Core.Updates;

public sealed record UpdateReleaseInfo(
    string TagName,
    string Version,
    string HtmlUrl,
    string AssetName,
    string DownloadUrl,
    long AssetSize,
    bool IsUpdateAvailable);

public static class UpdateChecker
{
    public const string RuntimeId = "net10.0-wasdk2.3.1";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WinBuds", "1.0.0"));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    public static bool IsNewerVersion(string candidateTag, string currentVersion)
    {
        Version? cand = ParseSemVer(candidateTag);
        Version? curr = ParseSemVer(currentVersion);
        return cand is not null && curr is not null && cand > curr;
    }

    public static Version? ParseSemVer(string raw)
    {
        string cleaned = raw.Trim().TrimStart('v', 'V');
        int dash = cleaned.IndexOf('-');
        if (dash >= 0) cleaned = cleaned[..dash];
        return Version.TryParse(cleaned, out Version? v) ? v : null;
    }

    public static UpdateReleaseInfo? ParseRelease(string json, string currentVersion, bool runtimeMatches)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (!root.TryGetProperty("tag_name", out JsonElement tagEl)) return null;
        string tag = tagEl.GetString() ?? string.Empty;
        string version = tag.TrimStart('v', 'V');
        string htmlUrl = root.TryGetProperty("html_url", out JsonElement htmlEl) ? htmlEl.GetString() ?? string.Empty : string.Empty;

        string? deltaUrl = null;
        long deltaSize = 0;
        string? fullUrl = null;
        long fullSize = 0;

        if (root.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement a in assets.EnumerateArray())
            {
                string name = a.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
                string url = a.TryGetProperty("browser_download_url", out JsonElement uEl) ? uEl.GetString() ?? string.Empty : string.Empty;
                long size = a.TryGetProperty("size", out JsonElement sEl) ? sEl.GetInt64() : 0;

                if (name.Equals("WinBuds-app.zip", StringComparison.OrdinalIgnoreCase))
                {
                    deltaUrl = url;
                    deltaSize = size;
                }
                else if (name.Equals("WinBuds-win-x64.zip", StringComparison.OrdinalIgnoreCase))
                {
                    fullUrl = url;
                    fullSize = size;
                }
            }
        }

        string chosenName = runtimeMatches && deltaUrl is not null ? "WinBuds-app.zip" : "WinBuds-win-x64.zip";
        string chosenUrl = runtimeMatches && deltaUrl is not null ? deltaUrl : (fullUrl ?? string.Empty);
        long chosenSize = runtimeMatches && deltaUrl is not null ? deltaSize : fullSize;

        return new UpdateReleaseInfo(
            tag,
            version,
            htmlUrl,
            chosenName,
            chosenUrl,
            chosenSize,
            IsNewerVersion(tag, currentVersion));
    }

    public static async Task<UpdateReleaseInfo?> CheckLatestAsync(string repoSlug, string currentVersion, CancellationToken ct)
    {
        string runtimeFile = Path.Combine(AppContext.BaseDirectory, ".runtime-id");
        bool runtimeMatches = File.Exists(runtimeFile) &&
                              File.ReadAllText(runtimeFile).Trim().Equals(RuntimeId, StringComparison.Ordinal);

        string url = $"https://api.github.com/repos/{repoSlug}/releases/latest";
        using HttpResponseMessage resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;

        string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseRelease(json, currentVersion, runtimeMatches);
    }

    public static bool LaunchInstallerUpdate(string appDir, string repoSlug)
    {
        string setupExe = Path.Combine(appDir, "WinBudsSetup.exe");
        if (!File.Exists(setupExe)) return false;

        string tempSetup = Path.Combine(Path.GetTempPath(), $"WinBudsSetup-{Guid.NewGuid():N}.exe");
        File.Copy(setupExe, tempSetup, overwrite: true);

        Process.Start(new ProcessStartInfo
        {
            FileName = tempSetup,
            Arguments = $"--update --repo \"{repoSlug}\"",
            UseShellExecute = true
        });
        return true;
    }
}
