using System.IO.Compression;
using System.Text;
using System.Text.Json;
using MonRaido.Core.Models;
using MonRaido.Core.Storage;

namespace MonRaido.Core.Profiles;

public sealed record CachedBepInExArchive(
    string FilePath,
    string FileName,
    UnityBackend Backend,
    CpuArchitecture Architecture,
    long SizeBytes,
    DateTimeOffset LastModified);

public sealed class BepInExInstallManifest
{
    public string ArchiveName { get; set; } = string.Empty;
    public string GameDirectory { get; set; } = string.Empty;
    public DateTimeOffset InstalledAt { get; set; } = DateTimeOffset.UtcNow;
    public List<string> InstalledFiles { get; set; } = [];
    public List<string> BackedUpFiles { get; set; } = [];
}

public sealed record BepInExInstallResult(string ArchiveName, int FilesExtracted, int FilesBackedUp, string ManifestPath);

public sealed record BepInExUninstallResult(string? ArchiveName, int FilesRemoved, int FilesRestored);

public static class BepInExCacheManager
{
    public const string CacheFolderName = "Cache";
    private const string ManifestRelativePath = ".monraido/bepinex-manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string GetCacheDirectory(string? baseDirectory = null) =>
        Path.Combine(Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory), CacheFolderName);

    public static string GetManifestPath(string gameDirectory) =>
        Path.Combine(Path.GetFullPath(gameDirectory), ManifestRelativePath);

    public static string EnsureCacheDirectory(string? baseDirectory = null)
    {
        var dir = GetCacheDirectory(baseDirectory);
        Directory.CreateDirectory(dir);

        var readmePath = Path.Combine(dir, "BENI_OKU.txt");
        if (!File.Exists(readmePath))
        {
            const string text = """
                MonRaido Game Translator — BepInEx Cache Klasörü

                İndirdiğiniz resmi BepInEx .zip paketlerini bu klasöre atmanız yeterlidir.
                Program oyunu analiz ederek uygun paketi otomatik seçip kurar ve tek tıkla kaldırır.

                Örnek dosya adları:
                - Unity 6 / 2021 / 2022 IL2CPP (64-bit): BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.xxx.zip
                  (https://builds.bepinex.dev/projects/bepinex_be)
                - Unity Mono (64-bit): BepInEx_win_x64_5.4.x.zip
                - Unity Mono (32-bit): BepInEx_win_x86_5.4.x.zip
                  (https://github.com/BepInEx/BepInEx/releases)
                """;
            File.WriteAllText(readmePath, text, new UTF8Encoding(false));
        }

        return dir;
    }

    public static IReadOnlyList<CachedBepInExArchive> ListArchives(string cacheDirectory)
    {
        if (!Directory.Exists(cacheDirectory))
        {
            return [];
        }

        var results = new List<CachedBepInExArchive>();
        foreach (var zipPath in Directory.EnumerateFiles(cacheDirectory, "*.zip", SearchOption.TopDirectoryOnly))
        {
            var info = new FileInfo(zipPath);
            var (backend, arch) = ClassifyArchive(zipPath, info.Name);
            results.Add(new CachedBepInExArchive(
                zipPath,
                info.Name,
                backend,
                arch,
                info.Length,
                info.LastWriteTimeUtc));
        }

        return results
            .OrderByDescending(a => a.LastModified)
            .ToList();
    }

    public static CachedBepInExArchive? FindBestArchive(GameInfo game, string cacheDirectory)
    {
        ArgumentNullException.ThrowIfNull(game);
        var archives = ListArchives(cacheDirectory);
        if (archives.Count == 0)
        {
            return null;
        }

        // Exact backend + architecture match first.
        var exact = archives.FirstOrDefault(a =>
            a.Backend == game.UnityBackend &&
            (game.Architecture == CpuArchitecture.Unknown || a.Architecture == game.Architecture));
        if (exact is not null)
        {
            return exact;
        }

        // Backend match when archive arch couldn't be determined.
        return archives.FirstOrDefault(a =>
            a.Backend == game.UnityBackend &&
            a.Architecture == CpuArchitecture.Unknown);
    }

    public static BepInExInstallResult InstallFromArchive(string gameDirectory, string zipPath)
    {
        var fullGameDir = Path.GetFullPath(gameDirectory);
        if (!Directory.Exists(fullGameDir))
        {
            throw new DirectoryNotFoundException($"Game directory not found: {fullGameDir}");
        }

        if (!File.Exists(zipPath))
        {
            throw new FileNotFoundException($"BepInEx archive not found: {zipPath}");
        }

        var manifestPath = GetManifestPath(fullGameDir);
        var manifest = LoadManifest(manifestPath) ?? new BepInExInstallManifest
        {
            GameDirectory = fullGameDir
        };
        manifest.ArchiveName = Path.GetFileName(zipPath);
        manifest.InstalledAt = DateTimeOffset.UtcNow;

        var installedSet = new HashSet<string>(manifest.InstalledFiles, StringComparer.OrdinalIgnoreCase);
        var backedUpSet = new HashSet<string>(manifest.BackedUpFiles, StringComparer.OrdinalIgnoreCase);
        var extractedCount = 0;
        var backedUpCount = 0;

        using var archive = ZipFile.OpenRead(zipPath);
        var stripPrefix = DetectSingleWrapperPrefix(archive);

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue; // directory entry
            }

            var relEntry = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (!string.IsNullOrEmpty(stripPrefix) && relEntry.StartsWith(stripPrefix, StringComparison.OrdinalIgnoreCase))
            {
                relEntry = relEntry[stripPrefix.Length..];
            }

            if (string.IsNullOrWhiteSpace(relEntry))
            {
                continue;
            }

            var destinationPath = Path.GetFullPath(Path.Combine(fullGameDir, relEntry.Replace('/', Path.DirectorySeparatorChar)));
            var boundary = fullGameDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!destinationPath.StartsWith(boundary, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Unsafe archive path blocked: {entry.FullName}");
            }

            var destinationDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(destinationDir))
            {
                Directory.CreateDirectory(destinationDir);
            }

            if (File.Exists(destinationPath) && !installedSet.Contains(relEntry))
            {
                BackupManager.EnsureBackup(fullGameDir, destinationPath);
                backedUpSet.Add(relEntry);
                backedUpCount++;
            }

            entry.ExtractToFile(destinationPath, overwrite: true);
            installedSet.Add(relEntry);
            extractedCount++;
        }

        manifest.InstalledFiles = installedSet.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        manifest.BackedUpFiles = backedUpSet.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        SaveManifest(manifestPath, manifest);

        return new BepInExInstallResult(manifest.ArchiveName, extractedCount, backedUpCount, manifestPath);
    }

    public static BepInExUninstallResult Uninstall(string gameDirectory)
    {
        var fullGameDir = Path.GetFullPath(gameDirectory);
        var manifestPath = GetManifestPath(fullGameDir);
        var manifest = LoadManifest(manifestPath);
        if (manifest is null)
        {
            return new BepInExUninstallResult(null, 0, 0);
        }

        var removed = 0;
        var touchedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rel in manifest.InstalledFiles)
        {
            var fullPath = Path.Combine(fullGameDir, rel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
                removed++;
                var dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    touchedDirs.Add(dir);
                }
            }
        }

        var restored = RestoreOnlyManifestBackups(fullGameDir, manifest.BackedUpFiles);

        foreach (var dir in touchedDirs.OrderByDescending(d => d.Length))
        {
            TryDeleteEmptyParents(dir, fullGameDir);
        }

        if (File.Exists(manifestPath))
        {
            File.Delete(manifestPath);
        }

        return new BepInExUninstallResult(manifest.ArchiveName, removed, restored);
    }

    private static (UnityBackend Backend, CpuArchitecture Architecture) ClassifyArchive(string zipPath, string fileName)
    {
        var backend = UnityBackend.Unknown;
        var arch = CpuArchitecture.Unknown;
        var lower = fileName.ToLowerInvariant();

        if (lower.Contains("il2cpp", StringComparison.Ordinal))
        {
            backend = UnityBackend.Il2Cpp;
        }
        else if (lower.Contains("mono", StringComparison.Ordinal) || lower.Contains("bepinex_win_", StringComparison.Ordinal))
        {
            backend = UnityBackend.Mono;
        }

        if (lower.Contains("x64", StringComparison.Ordinal) || lower.Contains("win64", StringComparison.Ordinal))
        {
            arch = CpuArchitecture.X64;
        }
        else if (lower.Contains("x86", StringComparison.Ordinal) || lower.Contains("win32", StringComparison.Ordinal))
        {
            arch = CpuArchitecture.X86;
        }

        if (backend == UnityBackend.Unknown)
        {
            try
            {
                using var archive = ZipFile.OpenRead(zipPath);
                if (archive.Entries.Any(e => e.FullName.Contains("BepInEx.Unity.IL2CPP.dll", StringComparison.OrdinalIgnoreCase)))
                {
                    backend = UnityBackend.Il2Cpp;
                }
                else if (archive.Entries.Any(e =>
                             e.FullName.Contains("BepInEx.dll", StringComparison.OrdinalIgnoreCase) ||
                             e.FullName.Contains("BepInEx.Unity.Mono.dll", StringComparison.OrdinalIgnoreCase)))
                {
                    backend = UnityBackend.Mono;
                }
            }
            catch
            {
                // Ignore corrupt zip archives during listing.
            }
        }

        return (backend, arch);
    }

    private static string DetectSingleWrapperPrefix(ZipArchive archive)
    {
        var topLevel = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasRootBepInEx = false;

        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (normalized.Length == 0) continue;
            var slash = normalized.IndexOf('/');
            if (slash < 0)
            {
                topLevel.Add(normalized);
                continue;
            }

            var root = normalized[..slash];
            if (root.Equals("BepInEx", StringComparison.OrdinalIgnoreCase))
            {
                hasRootBepInEx = true;
                break;
            }

            topLevel.Add(root);
        }

        if (!hasRootBepInEx && topLevel.Count == 1)
        {
            var only = topLevel.First();
            var prefix = only + "/";
            if (archive.Entries.Any(e => e.FullName.Replace('\\', '/').TrimStart('/').StartsWith(prefix + "BepInEx/", StringComparison.OrdinalIgnoreCase)))
            {
                return prefix;
            }
        }

        return string.Empty;
    }

    private static int RestoreOnlyManifestBackups(string fullGameDir, IReadOnlyList<string> backedUpRelativePaths)
    {
        var backupRoot = Path.Combine(BackupManager.GetBackupRoot(fullGameDir), "files");
        var restored = 0;

        foreach (var rel in backedUpRelativePaths)
        {
            var backupPath = Path.Combine(backupRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(backupPath))
            {
                continue;
            }

            var destPath = Path.Combine(fullGameDir, rel.Replace('/', Path.DirectorySeparatorChar));
            var destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            File.Copy(backupPath, destPath, overwrite: true);
            restored++;
        }

        return restored;
    }

    private static void TryDeleteEmptyParents(string directory, string stopAt)
    {
        var current = Path.GetFullPath(directory);
        var boundary = Path.GetFullPath(stopAt).TrimEnd(Path.DirectorySeparatorChar);

        while (current.Length > boundary.Length &&
               current.StartsWith(boundary, StringComparison.OrdinalIgnoreCase) &&
               Directory.Exists(current) &&
               !Directory.EnumerateFileSystemEntries(current).Any())
        {
            Directory.Delete(current);
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent))
            {
                break;
            }

            current = parent;
        }
    }

    private static BepInExInstallManifest? LoadManifest(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var json = File.ReadAllText(path, Encoding.UTF8);
        return JsonSerializer.Deserialize<BepInExInstallManifest>(json, JsonOptions);
    }

    private static void SaveManifest(string path, BepInExInstallManifest manifest)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(manifest, JsonOptions);
        File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
