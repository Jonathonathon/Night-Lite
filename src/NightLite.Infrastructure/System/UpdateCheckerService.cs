using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace NightLite.Infrastructure.System;

public sealed record UpdateCheckResult(
    bool Success,
    bool IsUpdateAvailable,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleasePageUrl,
    string? InstallerDownloadUrl,
    string Message);

/// <summary>
/// Read-only, zero-telemetry GitHub Releases update checker for Night Lite.
/// </summary>
public static class UpdateCheckerService
{
    public const string RepoOwner = "Jonathonathon";
    public const string RepoName = "Night-Lite";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"NightLite/{GetCurrentVersion()}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static string GetCurrentVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            int plusIdx = infoVersion.IndexOf('+');
            string cleaned = plusIdx >= 0 ? infoVersion[..plusIdx] : infoVersion;
            if (TryParseSemVer(cleaned, out var parsed))
                return FormatVersion(parsed);
        }

        var v = assembly.GetName().Version;
        if (v is not null)
        {
            return FormatVersion(new Version(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build)));
        }

        return "1.0.0";
    }

    public static bool TryParseSemVer(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
            s = s[1..];

        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0) s = s[..dashIdx];

        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0) s = s[..plusIdx];

        if (!Version.TryParse(s, out var parsed))
            return false;

        version = new Version(
            Math.Max(0, parsed.Major),
            Math.Max(0, parsed.Minor),
            Math.Max(0, parsed.Build));
        return true;
    }

    public static bool IsNewerVersion(string currentRaw, string latestRaw)
    {
        if (!TryParseSemVer(currentRaw, out var current) || !TryParseSemVer(latestRaw, out var latest))
            return false;
        return latest > current;
    }

    private static string FormatVersion(Version v) => $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        string current = GetCurrentVersion();

        try
        {
            using var response = await SharedHttpClient.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(
                    Success: true,
                    IsUpdateAvailable: false,
                    CurrentVersion: current,
                    LatestVersion: null,
                    ReleasePageUrl: ReleasesPageUrl,
                    InstallerDownloadUrl: null,
                    Message: $"No GitHub releases published yet (installed: v{current}).");
            }

            if (response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new UpdateCheckResult(
                    Success: false,
                    IsUpdateAvailable: false,
                    CurrentVersion: current,
                    LatestVersion: null,
                    ReleasePageUrl: ReleasesPageUrl,
                    InstallerDownloadUrl: null,
                    Message: "GitHub API rate limit reached — try again in a few minutes or open Releases.");
            }

            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;

            string? tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            string? htmlUrl = root.TryGetProperty("html_url", out var htmlEl) ? htmlEl.GetString() : ReleasesPageUrl;

            if (!TryParseSemVer(tagName, out var latestParsed))
            {
                return new UpdateCheckResult(
                    Success: false,
                    IsUpdateAvailable: false,
                    CurrentVersion: current,
                    LatestVersion: tagName,
                    ReleasePageUrl: htmlUrl ?? ReleasesPageUrl,
                    InstallerDownloadUrl: null,
                    Message: "Could not parse latest release version from GitHub.");
            }

            string latestFormatted = FormatVersion(latestParsed);
            string? installerUrl = null;

            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    string? name = asset.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                    string? downloadUrl = asset.TryGetProperty("browser_download_url", out var dlEl) ? dlEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(name) &&
                        !string.IsNullOrWhiteSpace(downloadUrl) &&
                        (name.Equals("NightLite-Setup.exe", StringComparison.OrdinalIgnoreCase) ||
                         (name.StartsWith("NightLite-Setup", StringComparison.OrdinalIgnoreCase) &&
                          name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))))
                    {
                        installerUrl = downloadUrl;
                        break;
                    }
                }
            }

            bool isNewer = IsNewerVersion(current, latestFormatted);
            return new UpdateCheckResult(
                Success: true,
                IsUpdateAvailable: isNewer,
                CurrentVersion: current,
                LatestVersion: latestFormatted,
                ReleasePageUrl: htmlUrl ?? ReleasesPageUrl,
                InstallerDownloadUrl: installerUrl ?? htmlUrl ?? ReleasesPageUrl,
                Message: isNewer
                    ? $"Update available: v{latestFormatted} (installed: v{current})"
                    : $"You're up to date (v{current}).");
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(false, false, current, null, ReleasesPageUrl, null, "Update check timed out.");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, false, current, null, ReleasesPageUrl, null, $"Could not reach GitHub ({ex.Message}).");
        }
    }
}
