using System.Text;
using System.Text.Json;
using MonRaido.Core.Storage;

namespace MonRaido.Core.Profiles;

public sealed class InstalledModManifest
{
    public string ProfileId { get; set; } = string.Empty;
    public string GameDirectory { get; set; } = string.Empty;
    public DateTimeOffset InstalledAt { get; set; } = DateTimeOffset.UtcNow;
    public List<string> InstalledFiles { get; set; } = [];
    public List<string> BackedUpFiles { get; set; } = [];
}

public sealed record InstallModResult(string ProfileId, int FilesCopied, int FilesBackedUp, string ManifestPath);

public sealed record UninstallModResult(int FilesRemoved, int FilesRestored, string? ProfileId);

public static class ModInstaller
{
    private const string ManifestRelativePath = ".monraido/mod-manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string GetManifestPath(string gameDirectory) =>
        Path.Combine(Path.GetFullPath(gameDirectory), ManifestRelativePath);

    public static InstallModResult Install(
        string gameDirectory,
        string profilesRoot,
        ModProfile profile,
        bool preserveExistingConfig = true)
    {
        var fullGameDir = Path.GetFullPath(gameDirectory);
        var payloadDir = Path.Combine(Path.GetFullPath(profilesRoot), profile.PayloadFolder.Replace('/', Path.DirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(profile.PayloadFolder) || !Directory.Exists(payloadDir))
        {
            throw new DirectoryNotFoundException($"Payload folder not found for profile '{profile.Id}': {payloadDir}");
        }

        var manifestPath = GetManifestPath(fullGameDir);
        var manifest = LoadManifest(manifestPath) ?? new InstalledModManifest
        {
            ProfileId = profile.Id,
            GameDirectory = fullGameDir
        };
        manifest.ProfileId = profile.Id;
        manifest.InstalledAt = DateTimeOffset.UtcNow;

        var installedSet = new HashSet<string>(manifest.InstalledFiles, StringComparer.OrdinalIgnoreCase);
        var backedUpSet = new HashSet<string>(manifest.BackedUpFiles, StringComparer.OrdinalIgnoreCase);
        var copied = 0;
        var backedUp = 0;

        foreach (var sourceFile in Directory.EnumerateFiles(payloadDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(payloadDir, sourceFile);
            var normalizedRel = rel.Replace('\\', '/');
            var destFile = Path.Combine(fullGameDir, rel);
            var destDir = Path.GetDirectoryName(destFile);
            if (!string.IsNullOrEmpty(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            if (preserveExistingConfig &&
                File.Exists(destFile) &&
                IsUserConfigFile(normalizedRel))
            {
                // Keep user's existing dictionary/settings intact during upgrades.
                continue;
            }

            if (File.Exists(destFile) && !installedSet.Contains(normalizedRel))
            {
                BackupManager.EnsureBackup(fullGameDir, destFile);
                backedUpSet.Add(normalizedRel);
                backedUp++;
            }

            File.Copy(sourceFile, destFile, overwrite: true);
            installedSet.Add(normalizedRel);
            copied++;
        }

        if (profile.Mode == ModProfileMode.RuntimeMod &&
            BepInExCacheManager.EnsureBepInExConsoleAndLifecycle(fullGameDir))
        {
            installedSet.Add("BepInEx/config/BepInEx.cfg");
        }

        manifest.InstalledFiles = installedSet.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        manifest.BackedUpFiles = backedUpSet.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        SaveManifest(manifestPath, manifest);

        return new InstallModResult(profile.Id, copied, backedUp, manifestPath);
    }

    public static UninstallModResult Uninstall(string gameDirectory)
    {
        var fullGameDir = Path.GetFullPath(gameDirectory);
        var manifestPath = GetManifestPath(fullGameDir);
        var manifest = LoadManifest(manifestPath);
        if (manifest is null)
        {
            return new UninstallModResult(0, 0, null);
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

        var restored = BackupManager.RestoreAll(fullGameDir);

        // Clean up empty directories we created inside BepInEx/plugins/MonRaido etc.
        foreach (var dir in touchedDirs.OrderByDescending(d => d.Length))
        {
            TryDeleteEmptyParents(dir, fullGameDir);
        }

        if (File.Exists(manifestPath))
        {
            File.Delete(manifestPath);
        }

        return new UninstallModResult(removed, restored, manifest.ProfileId);
    }

    private static bool IsUserConfigFile(string relativePath) =>
        relativePath.EndsWith("dictionary.tr.txt", StringComparison.OrdinalIgnoreCase) ||
        relativePath.EndsWith("runtime_settings.ini", StringComparison.OrdinalIgnoreCase);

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

    private static InstalledModManifest? LoadManifest(string manifestPath)
    {
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        var json = File.ReadAllText(manifestPath, Encoding.UTF8);
        return JsonSerializer.Deserialize<InstalledModManifest>(json, JsonOptions);
    }

    private static void SaveManifest(string manifestPath, InstalledModManifest manifest)
    {
        var dir = Path.GetDirectoryName(manifestPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(manifest, JsonOptions);
        File.WriteAllText(manifestPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
