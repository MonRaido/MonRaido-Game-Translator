using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MonRaido.Core.Updates;

public sealed class UpdaterConfig
{
    public const string DefaultGitHubRepo = "MonRaido/MonRaido-Game-Translator";

    public string GitHubRepo { get; set; } = DefaultGitHubRepo;
    public bool CheckOnStartup { get; set; }
    public string ProfilesAssetPrefix { get; set; } = "mod-profiles";
}

public sealed record ReleaseInfo(
    string TagName,
    Version? ParsedVersion,
    string HtmlUrl,
    string Body,
    DateTimeOffset? PublishedAt,
    string? ProfilesZipName,
    string? ProfilesZipUrl,
    string? ProfilesSha256Url);

public sealed record UpdateCheckResult(
    bool IsConfigured,
    bool Succeeded,
    bool AppUpdateAvailable,
    bool ProfilesAssetAvailable,
    Version CurrentAppVersion,
    ReleaseInfo? LatestRelease,
    string Message);

public sealed record ProfilesUpdateResult(
    bool Succeeded,
    int FilesUpdated,
    bool Sha256Verified,
    string Message);

/// <summary>
/// Checks GitHub Releases for new MonRaido app versions and downloads/verifies
/// optional mod-profiles*.zip updates (with SHA-256 check and zip-slip protection).
/// </summary>
public static partial class GitHubUpdateService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    [GeneratedRegex(@"^[A-Za-z0-9_.\-]+/[A-Za-z0-9_.\-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex RepoSlugRegex();

    [GeneratedRegex(@"(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"\b[0-9a-fA-F]{64}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256HexRegex();

    public static string GetDefaultConfigPath() =>
        Path.Combine(AppContext.BaseDirectory, "updater.json");

    public static UpdaterConfig LoadConfig(string? path = null)
    {
        var configPath = string.IsNullOrWhiteSpace(path) ? GetDefaultConfigPath() : path;
        if (!File.Exists(configPath))
        {
            return new UpdaterConfig();
        }

        try
        {
            var json = File.ReadAllText(configPath);
            return JsonSerializer.Deserialize<UpdaterConfig>(json, JsonOptions) ?? new UpdaterConfig();
        }
        catch
        {
            return new UpdaterConfig();
        }
    }

    public static void SaveConfig(UpdaterConfig config, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        var configPath = string.IsNullOrWhiteSpace(path) ? GetDefaultConfigPath() : path;
        var dir = Path.GetDirectoryName(Path.GetFullPath(configPath));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(configPath, JsonSerializer.Serialize(config, JsonOptions));
    }

    public static bool IsValidRepoSlug(string? repo) =>
        !string.IsNullOrWhiteSpace(repo) && RepoSlugRegex().IsMatch(repo.Trim());

    public static Version? ParseVersion(string? tagOrVersion)
    {
        if (string.IsNullOrWhiteSpace(tagOrVersion))
        {
            return null;
        }

        var match = VersionRegex().Match(tagOrVersion);
        if (!match.Success)
        {
            return null;
        }

        var major = int.Parse(match.Groups[1].Value);
        var minor = int.Parse(match.Groups[2].Value);
        var build = match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : 0;
        var rev = match.Groups[4].Success ? int.Parse(match.Groups[4].Value) : 0;
        return new Version(major, minor, build, rev);
    }

    public static ReleaseInfo ParseReleaseJson(string json, string profilesAssetPrefix = "mod-profiles")
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var tag = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? "" : "";
        var htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() ?? "" : "";
        var body = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? "" : "";
        DateTimeOffset? published = null;
        if (root.TryGetProperty("published_at", out var pubProp) &&
            DateTimeOffset.TryParse(pubProp.GetString(), out var parsedDate))
        {
            published = parsedDate;
        }

        string? zipName = null;
        string? zipUrl = null;
        string? shaUrl = null;

        if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsProp.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? "" : "";
                var dl = asset.TryGetProperty("browser_download_url", out var dProp) ? dProp.GetString() ?? "" : "";
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(dl))
                {
                    continue;
                }

                if (name.StartsWith(profilesAssetPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        zipName = name;
                        zipUrl = dl;
                    }
                    else if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase) ||
                             name.EndsWith(".sha256.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        shaUrl = dl;
                    }
                }
            }
        }

        return new ReleaseInfo(tag, ParseVersion(tag), htmlUrl, body, published, zipName, zipUrl, shaUrl);
    }

    public static string? ParseExpectedSha256(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var match = Sha256HexRegex().Match(content);
        return match.Success ? match.Value.ToLowerInvariant() : null;
    }

    public static async Task<UpdateCheckResult> CheckLatestReleaseAsync(
        UpdaterConfig config,
        Version currentAppVersion,
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(currentAppVersion);

        var repo = config.GitHubRepo?.Trim() ?? string.Empty;
        if (!IsValidRepoSlug(repo))
        {
            return new UpdateCheckResult(
                IsConfigured: false,
                Succeeded: false,
                AppUpdateAvailable: false,
                ProfilesAssetAvailable: false,
                CurrentAppVersion: currentAppVersion,
                LatestRelease: null,
                Message: "GitHub depo adresi tanımlı değil (ör. kullanici/MonRaido-Game-Translator). updater.json veya kutudan girin.");
        }

        var owned = httpClient is null;
        var client = httpClient ?? CreateHttpClient(currentAppVersion);
        try
        {
            var apiUrl = $"https://api.github.com/repos/{repo}/releases/latest";
            using var response = await client.GetAsync(apiUrl, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    IsConfigured: true,
                    Succeeded: false,
                    AppUpdateAvailable: false,
                    ProfilesAssetAvailable: false,
                    CurrentAppVersion: currentAppVersion,
                    LatestRelease: null,
                    Message: $"GitHub yanıtı başarısız ({(int)response.StatusCode} {response.ReasonPhrase}). Depoda yayınlanmış bir Release olduğundan emin olun.");
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var release = ParseReleaseJson(json, string.IsNullOrWhiteSpace(config.ProfilesAssetPrefix) ? "mod-profiles" : config.ProfilesAssetPrefix);
            var normalizedCurrent = new Version(
                currentAppVersion.Major,
                Math.Max(0, currentAppVersion.Minor),
                Math.Max(0, currentAppVersion.Build),
                Math.Max(0, currentAppVersion.Revision));
            var appUpdate = release.ParsedVersion is not null && release.ParsedVersion > normalizedCurrent;
            var hasProfiles = !string.IsNullOrWhiteSpace(release.ProfilesZipUrl);

            var msg = appUpdate
                ? $"Yeni sürüm mevcut: {release.TagName} (mevcut: v{normalizedCurrent.ToString(3)})."
                : $"Uygulama güncel (v{normalizedCurrent.ToString(3)} | son Release: {release.TagName}).";
            if (hasProfiles)
            {
                msg += $" Mod profili paketi hazır: {release.ProfilesZipName}.";
            }

            return new UpdateCheckResult(
                IsConfigured: true,
                Succeeded: true,
                AppUpdateAvailable: appUpdate,
                ProfilesAssetAvailable: hasProfiles,
                CurrentAppVersion: normalizedCurrent,
                LatestRelease: release,
                Message: msg);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(
                IsConfigured: true,
                Succeeded: false,
                AppUpdateAvailable: false,
                ProfilesAssetAvailable: false,
                CurrentAppVersion: currentAppVersion,
                LatestRelease: null,
                Message: $"Güncelleme kontrolü başarısız: {ex.Message}");
        }
        finally
        {
            if (owned)
            {
                client.Dispose();
            }
        }
    }

    public static async Task<ProfilesUpdateResult> DownloadAndInstallProfilesAsync(
        ReleaseInfo release,
        string targetProfilesDirectory,
        Version? currentAppVersion = null,
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (string.IsNullOrWhiteSpace(release.ProfilesZipUrl))
        {
            return new ProfilesUpdateResult(false, 0, false, "Bu Release içinde mod-profiles*.zip dosyası bulunamadı.");
        }

        var owned = httpClient is null;
        var client = httpClient ?? CreateHttpClient(currentAppVersion ?? new Version(0, 5, 0));
        var tempZip = Path.Combine(Path.GetTempPath(), $"monraido-profiles-{Guid.NewGuid():N}.zip");
        try
        {
            string? expectedSha = null;
            if (!string.IsNullOrWhiteSpace(release.ProfilesSha256Url))
            {
                var shaText = await client.GetStringAsync(release.ProfilesSha256Url, cancellationToken).ConfigureAwait(false);
                expectedSha = ParseExpectedSha256(shaText);
            }

            await using (var remoteStream = await client.GetStreamAsync(release.ProfilesZipUrl, cancellationToken).ConfigureAwait(false))
            await using (var localStream = File.Create(tempZip))
            {
                await remoteStream.CopyToAsync(localStream, cancellationToken).ConfigureAwait(false);
            }

            return VerifyAndInstallProfilesZip(tempZip, targetProfilesDirectory, expectedSha);
        }
        catch (Exception ex)
        {
            return new ProfilesUpdateResult(false, 0, false, $"Mod profilleri indirilemedi: {ex.Message}");
        }
        finally
        {
            if (File.Exists(tempZip))
            {
                try { File.Delete(tempZip); } catch { /* ignore cleanup failure */ }
            }

            if (owned)
            {
                client.Dispose();
            }
        }
    }

    public static ProfilesUpdateResult VerifyAndInstallProfilesZip(
        string zipPath,
        string targetProfilesDirectory,
        string? expectedSha256Hex = null)
    {
        if (!File.Exists(zipPath))
        {
            return new ProfilesUpdateResult(false, 0, false, $"Zip bulunamadı: {zipPath}");
        }

        var verified = false;
        if (!string.IsNullOrWhiteSpace(expectedSha256Hex))
        {
            var normalizedExpected = ParseExpectedSha256(expectedSha256Hex);
            if (normalizedExpected is null)
            {
                return new ProfilesUpdateResult(false, 0, false, "Beklenen SHA-256 değeri geçersiz.");
            }

            using var stream = File.OpenRead(zipPath);
            var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            if (!string.Equals(actual, normalizedExpected, StringComparison.OrdinalIgnoreCase))
            {
                return new ProfilesUpdateResult(
                    false,
                    0,
                    false,
                    $"SHA-256 doğrulaması BAŞARISIZ! Beklenen: {normalizedExpected[..12]}..., Gerçek: {actual[..12]}... Güncelleme iptal edildi.");
            }

            verified = true;
        }

        var stagingDir = Path.Combine(Path.GetTempPath(), $"monraido-profiles-stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);
        try
        {
            var stagingFull = Path.GetFullPath(stagingDir) + Path.DirectorySeparatorChar;
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        continue; // directory entry
                    }

                    var destPath = Path.GetFullPath(Path.Combine(stagingDir, entry.FullName));
                    if (!destPath.StartsWith(stagingFull, StringComparison.OrdinalIgnoreCase))
                    {
                        return new ProfilesUpdateResult(false, 0, verified, $"Güvenlik nedeniyle iptal edildi (geçersiz arşiv yolu): {entry.FullName}");
                    }

                    var parent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }

                    entry.ExtractToFile(destPath, overwrite: true);
                }
            }

            // Strip a single wrapping folder (e.g. "mod-profiles/index.json").
            var sourceRoot = stagingDir;
            var rootFiles = Directory.GetFiles(stagingDir);
            var rootDirs = Directory.GetDirectories(stagingDir);
            if (rootFiles.Length == 0 && rootDirs.Length == 1)
            {
                sourceRoot = rootDirs[0];
            }

            if (!File.Exists(Path.Combine(sourceRoot, "index.json")))
            {
                return new ProfilesUpdateResult(false, 0, verified, "Arşiv içinde index.json bulunamadı; mevcut profiller korundu.");
            }

            var targetFull = Path.GetFullPath(targetProfilesDirectory);
            Directory.CreateDirectory(targetFull);

            var copied = 0;
            foreach (var file in Directory.GetFiles(sourceRoot, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(sourceRoot, file);
                var dest = Path.Combine(targetFull, rel);
                var destDir = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                File.Copy(file, dest, overwrite: true);
                copied++;
            }

            var shaNote = verified ? " (SHA-256 doğrulandı)" : " (SHA-256 dosyası yoktu)";
            return new ProfilesUpdateResult(true, copied, verified, $"Mod profilleri güncellendi: {copied} dosya{shaNote}.");
        }
        finally
        {
            if (Directory.Exists(stagingDir))
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch { /* ignore */ }
            }
        }
    }

    private static HttpClient CreateHttpClient(Version version)
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MonRaidoGameTranslator", version.ToString(3)));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }
}
