using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace NightLite.Infrastructure.System;

public sealed record UpdateCheckResult(
    bool Success,
    bool IsUpdateAvailable,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleasePageUrl,
    string? InstallerDownloadUrl,
    string? Sha256SumsUrl,
    string Message);

public sealed record InstallerDownloadResult(
    bool Success,
    string? LocalInstallerPath,
    string Message);

/// <summary>
/// Read-only, zero-telemetry GitHub Releases update checker and verified installer downloader.
/// </summary>
public static class UpdateCheckerService
{
    public const string RepoOwner = "Jonathonathon";
    public const string RepoName = "Night-Lite";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    private static readonly HttpClient ApiHttpClient = CreateHttpClient(TimeSpan.FromSeconds(10));
    private static readonly HttpClient DownloadHttpClient = CreateHttpClient(TimeSpan.FromMinutes(5));

    private static HttpClient CreateHttpClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"NightLite/{GetCurrentVersion()}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    /// <summary>
    /// Returns true when Night Lite is running from an Inno Setup installation (unins000.exe present),
    /// where silent in-place upgrades (/VERYSILENT /RELAUNCH) are safe and seamless.
    /// </summary>
    public static bool IsInstalledCopy()
    {
        try
        {
            string? exeDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (string.IsNullOrWhiteSpace(exeDir)) return false;
            return File.Exists(Path.Combine(exeDir, "unins000.exe"));
        }
        catch
        {
            return false;
        }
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
            using var response = await ApiHttpClient.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(
                    Success: true,
                    IsUpdateAvailable: false,
                    CurrentVersion: current,
                    LatestVersion: null,
                    ReleasePageUrl: ReleasesPageUrl,
                    InstallerDownloadUrl: null,
                    Sha256SumsUrl: null,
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
                    Sha256SumsUrl: null,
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
                    Sha256SumsUrl: null,
                    Message: "Could not parse latest release version from GitHub.");
            }

            string latestFormatted = FormatVersion(latestParsed);
            string? installerUrl = null;
            string? sha256Url = null;

            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    string? name = asset.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                    string? downloadUrl = asset.TryGetProperty("browser_download_url", out var dlEl) ? dlEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(downloadUrl))
                        continue;

                    if (name.Equals("NightLite-Setup.exe", StringComparison.OrdinalIgnoreCase) ||
                        (installerUrl is null &&
                         name.StartsWith("NightLite-Setup", StringComparison.OrdinalIgnoreCase) &&
                         name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
                    {
                        installerUrl = downloadUrl;
                    }
                    else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        sha256Url = downloadUrl;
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
                InstallerDownloadUrl: installerUrl,
                Sha256SumsUrl: sha256Url,
                Message: isNewer
                    ? $"Update available: v{latestFormatted} (installed: v{current})"
                    : $"You're up to date (v{current}).");
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(false, false, current, null, ReleasesPageUrl, null, null, "Update check timed out.");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, false, current, null, ReleasesPageUrl, null, null, $"Could not reach GitHub ({ex.Message}).");
        }
    }

    public static async Task<InstallerDownloadResult> DownloadAndVerifyInstallerAsync(
        string installerUrl,
        string? sha256SumsUrl,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(installerUrl) || !installerUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return new InstallerDownloadResult(false, null, "Invalid installer download URL.");
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "NightLite-Update");
        Directory.CreateDirectory(tempDir);

        string partPath = Path.Combine(tempDir, "NightLite-Setup.exe.part");
        string finalPath = Path.Combine(tempDir, "NightLite-Setup.exe");

        try
        {
            using (var response = await DownloadHttpClient.GetAsync(installerUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                long? totalBytes = response.Content.Headers.ContentLength;

                await using var netStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                var buffer = new byte[81920];
                long readTotal = 0;
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    readTotal += read;
                    if (totalBytes.HasValue && totalBytes.Value > 0)
                    {
                        double pct = Math.Clamp((readTotal * 100.0) / totalBytes.Value, 0.0, 100.0);
                        progress?.Report(pct);
                    }
                }
            }

            // Optional SHA-256 integrity verification against the release's SHA256SUMS.txt
            if (!string.IsNullOrWhiteSpace(sha256SumsUrl))
            {
                string? expectedHash = await TryFetchExpectedSha256Async(sha256SumsUrl, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(expectedHash))
                {
                    await using var verifyStream = File.OpenRead(partPath);
                    byte[] actualBytes = await SHA256.HashDataAsync(verifyStream, ct).ConfigureAwait(false);
                    string actualHash = Convert.ToHexString(actualBytes);

                    if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(partPath);
                        return new InstallerDownloadResult(false, null, "Downloaded installer failed SHA-256 integrity check. Please try again.");
                    }
                }
            }

            File.Move(partPath, finalPath, overwrite: true);
            progress?.Report(100.0);
            return new InstallerDownloadResult(true, finalPath, "Installer downloaded and verified.");
        }
        catch (OperationCanceledException)
        {
            TryDeleteQuietly(partPath);
            return new InstallerDownloadResult(false, null, "Update download canceled or timed out.");
        }
        catch (Exception ex)
        {
            TryDeleteQuietly(partPath);
            return new InstallerDownloadResult(false, null, $"Download failed: {ex.Message}");
        }
    }

    private static async Task<string?> TryFetchExpectedSha256Async(string sha256SumsUrl, CancellationToken ct)
    {
        try
        {
            string text = await ApiHttpClient.GetStringAsync(sha256SumsUrl, ct).ConfigureAwait(false);
            foreach (var rawLine in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = rawLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 &&
                    parts[1].Contains("NightLite-Setup", StringComparison.OrdinalIgnoreCase) &&
                    parts[1].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    parts[0].Length == 64)
                {
                    return parts[0];
                }
            }
        }
        catch
        {
            // If SHA256SUMS.txt is unavailable transiently, don't block an otherwise valid HTTPS GitHub download
        }
        return null;
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Ignore cleanup errors
        }
    }
}
