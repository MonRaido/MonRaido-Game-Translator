using System.Diagnostics;
using MonRaido.Core.Models;

namespace MonRaido.Unreal.Scanning;

public sealed class UnrealGameInfo
{
    public GameInfo BaseInfo { get; set; } = new();
    public string PaksDirectory { get; set; } = string.Empty;
    public string ModsDirectory { get; set; } = string.Empty;
    public string ProjectFolderName { get; set; } = string.Empty;
    public bool IsIoStore { get; set; }
    public bool HasModsFolder { get; set; }
    public int PakFileCount { get; set; }
    public int UtocFileCount { get; set; }
}

public sealed class UnrealGameScanner
{
    public static bool IsUnrealDirectory(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return false;
        }

        return FindPaksDirectory(gameDirectory) is not null;
    }

    public UnrealGameInfo Scan(string gameDirectory)
    {
        var fullDir = Path.GetFullPath(gameDirectory);
        if (!Directory.Exists(fullDir))
        {
            throw new DirectoryNotFoundException($"Game directory not found: {fullDir}");
        }

        var paksDir = FindPaksDirectory(fullDir)
                      ?? throw new DirectoryNotFoundException($"Unreal 'Content/Paks' klasörü bulunamadı: {fullDir}");

        var contentDir = Directory.GetParent(paksDir)?.FullName ?? fullDir;
        var projectDir = Directory.GetParent(contentDir)?.FullName ?? fullDir;
        var projectFolderName = Path.GetFileName(projectDir);

        var shippingExe = Directory.EnumerateFiles(fullDir, "*-Win64-Shipping.exe", SearchOption.AllDirectories)
            .FirstOrDefault();

        var pakFiles = Directory.EnumerateFiles(paksDir, "*.pak", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var utocFiles = Directory.EnumerateFiles(paksDir, "*.utoc", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var modsDir = Path.Combine(paksDir, "~mods");
        var version = DetectUnrealVersion(shippingExe);

        var baseInfo = new GameInfo
        {
            GameDirectory = fullDir,
            GameName = FormatGameName(projectFolderName, fullDir),
            ExecutablePath = shippingExe,
            DataDirectory = paksDir,
            EngineType = GameEngineType.Unreal,
            EngineVersion = version,
            Architecture = shippingExe is not null ? CpuArchitecture.X64 : CpuArchitecture.Unknown,
            AssetFiles = pakFiles.Select(p => Path.GetRelativePath(fullDir, p).Replace('\\', '/')).ToList(),
            HasLocalizationBundles = pakFiles.Count > 0 || utocFiles.Count > 0
        };

        DetectAntiCheat(fullDir, baseInfo);

        if (utocFiles.Count > 0)
        {
            baseInfo.Notes.Add($"IoStore tespit edildi ({utocFiles.Count} .utoc / {pakFiles.Count} .pak) — CUE4Parse ile okunur, ~mods/*.pak ile yamalanır.");
        }
        else
        {
            baseInfo.Notes.Add($"Klasik .pak yapısı ({pakFiles.Count} .pak).");
        }

        if (Directory.Exists(modsDir))
        {
            baseInfo.Notes.Add("Mevcut '~mods' klasörü bulundu.");
        }

        return new UnrealGameInfo
        {
            BaseInfo = baseInfo,
            PaksDirectory = paksDir,
            ModsDirectory = modsDir,
            ProjectFolderName = projectFolderName,
            IsIoStore = utocFiles.Count > 0,
            HasModsFolder = Directory.Exists(modsDir),
            PakFileCount = pakFiles.Count,
            UtocFileCount = utocFiles.Count
        };
    }

    private static string? FindPaksDirectory(string rootDir)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(rootDir, "Paks", SearchOption.AllDirectories))
            {
                var parent = Directory.GetParent(dir)?.Name;
                if (string.Equals(parent, "Content", StringComparison.OrdinalIgnoreCase))
                {
                    if (Directory.EnumerateFiles(dir, "*.pak", SearchOption.AllDirectories).Any() ||
                        Directory.EnumerateFiles(dir, "*.utoc", SearchOption.AllDirectories).Any())
                    {
                        return dir;
                    }
                }
            }
        }
        catch
        {
            // Ignore unreadable subdirectories.
        }

        return null;
    }

    private static string? DetectUnrealVersion(string? shippingExe)
    {
        if (string.IsNullOrWhiteSpace(shippingExe) || !File.Exists(shippingExe))
        {
            return null;
        }

        try
        {
            var vi = FileVersionInfo.GetVersionInfo(shippingExe);
            if (!string.IsNullOrWhiteSpace(vi.ProductVersion))
            {
                var clean = vi.ProductVersion.Trim().Split('+')[0].Split('-')[0].Trim();
                if (clean.StartsWith("4.", StringComparison.Ordinal) || clean.StartsWith("5.", StringComparison.Ordinal))
                {
                    return clean;
                }
            }

            if (vi.FileMajorPart is 4 or 5)
            {
                return $"{vi.FileMajorPart}.{vi.FileMinorPart}.{vi.FileBuildPart}";
            }
        }
        catch
        {
            // Version info unavailable.
        }

        return null;
    }

    private static string FormatGameName(string projectFolderName, string rootDir)
    {
        if (!string.IsNullOrWhiteSpace(projectFolderName) &&
            !projectFolderName.Equals("Engine", StringComparison.OrdinalIgnoreCase))
        {
            return projectFolderName;
        }

        return new DirectoryInfo(rootDir).Name;
    }

    private static void DetectAntiCheat(string gameDir, GameInfo info)
    {
        var markers = new (string Folder, string Label)[]
        {
            ("EasyAntiCheat", "EasyAntiCheat"),
            ("EasyAntiCheat_EOS", "EasyAntiCheat EOS"),
            ("BattlEye", "BattlEye")
        };

        foreach (var (folder, label) in markers)
        {
            if (Directory.Exists(Path.Combine(gameDir, folder)))
            {
                info.HasAntiCheat = true;
                info.AntiCheatNames.Add(label);
            }
        }

        if (info.HasAntiCheat)
        {
            info.Notes.Add($"UYARI: Anti-cheat tespit edildi ({string.Join(", ", info.AntiCheatNames)}).");
        }
    }
}
