using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MonRaido.Core.Storage;

public sealed class BackupManifestEntry
{
    public string RelativePath { get; set; } = string.Empty;
    public string OriginalSha256 { get; set; } = string.Empty;
    public long OriginalLength { get; set; }
    public DateTimeOffset BackedUpAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BackupManifest
{
    public string GameDirectory { get; set; } = string.Empty;
    public Dictionary<string, BackupManifestEntry> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class BackupManager
{
    private const string BackupFolderName = ".monraido/backups";
    private const string ManifestFileName = "manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string GetBackupRoot(string gameDirectory) =>
        Path.Combine(Path.GetFullPath(gameDirectory), BackupFolderName);

    public static BackupManifestEntry EnsureBackup(string gameDirectory, string targetFilePath)
    {
        var fullGameDir = Path.GetFullPath(gameDirectory);
        var fullTargetPath = Path.GetFullPath(targetFilePath);
        var relativePath = Path.GetRelativePath(fullGameDir, fullTargetPath);
        if (relativePath.StartsWith("..", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Target file is outside the game directory: {fullTargetPath}");
        }

        var normalizedKey = relativePath.Replace('\\', '/');
        var backupRoot = GetBackupRoot(fullGameDir);
        Directory.CreateDirectory(backupRoot);

        var manifestPath = Path.Combine(backupRoot, ManifestFileName);
        var manifest = LoadManifest(manifestPath, fullGameDir);
        var backupFilePath = Path.Combine(backupRoot, "files", relativePath);
        var sidecarBakPath = fullTargetPath + ".bak";

        // Always keep a visible side-by-side .bak file next to the original (never overwrite an existing .bak).
        if (!File.Exists(sidecarBakPath) && File.Exists(fullTargetPath))
        {
            File.Copy(fullTargetPath, sidecarBakPath, overwrite: false);
        }

        if (manifest.Files.TryGetValue(normalizedKey, out var existing) && File.Exists(backupFilePath))
        {
            return existing;
        }

        var backupFileDir = Path.GetDirectoryName(backupFilePath);
        if (!string.IsNullOrEmpty(backupFileDir))
        {
            Directory.CreateDirectory(backupFileDir);
        }

        File.Copy(fullTargetPath, backupFilePath, overwrite: true);
        var info = new FileInfo(backupFilePath);
        var entry = new BackupManifestEntry
        {
            RelativePath = normalizedKey,
            OriginalSha256 = ComputeFileSha256(backupFilePath),
            OriginalLength = info.Length,
            BackedUpAt = DateTimeOffset.UtcNow
        };

        manifest.Files[normalizedKey] = entry;
        SaveManifest(manifestPath, manifest);
        return entry;
    }

    public static int RestoreAll(string gameDirectory)
    {
        var fullGameDir = Path.GetFullPath(gameDirectory);
        var backupRoot = GetBackupRoot(fullGameDir);
        var manifestPath = Path.Combine(backupRoot, ManifestFileName);
        var restoredPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Prefer visible side-by-side *.bak backups and remove .bak after restoring.
        foreach (var bakPath in Directory.EnumerateFiles(fullGameDir, "*.bak", SearchOption.AllDirectories))
        {
            if (bakPath.Contains($"{Path.DirectorySeparatorChar}.monraido{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var originalPath = bakPath[..^4];
            File.Copy(bakPath, originalPath, overwrite: true);
            File.Delete(bakPath);
            restoredPaths.Add(Path.GetFullPath(originalPath));
        }

        // 2. Fallback to .monraido/backups manifest for any files without a .bak file.
        if (File.Exists(manifestPath))
        {
            var manifest = LoadManifest(manifestPath, fullGameDir);
            foreach (var entry in manifest.Files.Values)
            {
                var destinationPath = Path.GetFullPath(Path.Combine(fullGameDir, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                if (restoredPaths.Contains(destinationPath))
                {
                    continue;
                }

                var backupFilePath = Path.Combine(backupRoot, "files", entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(backupFilePath))
                {
                    continue;
                }

                var destinationDir = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(destinationDir))
                {
                    Directory.CreateDirectory(destinationDir);
                }

                File.Copy(backupFilePath, destinationPath, overwrite: true);
                restoredPaths.Add(destinationPath);
            }
        }

        return restoredPaths.Count;
    }

    private static BackupManifest LoadManifest(string manifestPath, string gameDirectory)
    {
        if (!File.Exists(manifestPath))
        {
            return new BackupManifest { GameDirectory = gameDirectory };
        }

        var json = File.ReadAllText(manifestPath, Encoding.UTF8);
        return JsonSerializer.Deserialize<BackupManifest>(json, JsonOptions)
               ?? new BackupManifest { GameDirectory = gameDirectory };
    }

    private static void SaveManifest(string manifestPath, BackupManifest manifest)
    {
        var json = JsonSerializer.Serialize(manifest, JsonOptions);
        File.WriteAllText(manifestPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexStringLower(hash);
    }
}
