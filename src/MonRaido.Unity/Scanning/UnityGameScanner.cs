using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using MonRaido.Core.Models;

namespace MonRaido.Unity.Scanning;

public sealed partial class UnityGameScanner
{
    private static readonly HashSet<string> IgnoredConfigFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "RuntimeInitializeOnLoads.json",
        "ScriptingAssemblies.json",
        "catalog.json",
        "settings.json",
        "manifest.json",
        "package.json",
        "SteamConfig.json",
        "UnityServicesProjectConfiguration.json",
        "UnitySubsystemsManifest.json",
        "link.xml"
    };

    private static readonly HashSet<string> SupportedTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json",
        ".csv",
        ".xml"
    };

    private static readonly string[] ExternalLocalizationFolders =
    [
        "Lang",
        "Language",
        "Languages",
        "Localization",
        "Locale",
        Path.Combine("Default", "Lang"),
        Path.Combine("Default", "Localization")
    ];

    [GeneratedRegex(@"\b(5|201[7-9]|202[0-9]|6000)\.\d+\.\d+[abfp]\d+\b", RegexOptions.Compiled)]
    private static partial Regex UnityVersionRegex();

    public GameInfo Scan(string gameDirectory)
    {
        var fullDir = Path.GetFullPath(gameDirectory);
        if (!Directory.Exists(fullDir))
        {
            throw new DirectoryNotFoundException($"Game directory not found: {fullDir}");
        }

        var info = new GameInfo
        {
            GameDirectory = fullDir,
            GameName = new DirectoryInfo(fullDir).Name
        };

        var dataDir = Directory.EnumerateDirectories(fullDir, "*_Data", SearchOption.TopDirectoryOnly)
            .FirstOrDefault();

        if (dataDir is null)
        {
            info.EngineType = GameEngineType.Unknown;
            info.Notes.Add("Unity '*_Data' klasörü bulunamadı.");
            return info;
        }

        info.EngineType = GameEngineType.Unity;
        info.DataDirectory = dataDir;

        var dataFolderName = Path.GetFileName(dataDir);
        var baseGameName = dataFolderName[..^"_Data".Length];
        info.GameName = ReadGameNameFromAppInfo(dataDir) ?? baseGameName;

        var expectedExe = Path.Combine(fullDir, baseGameName + ".exe");
        if (File.Exists(expectedExe))
        {
            info.ExecutablePath = expectedExe;
        }
        else
        {
            info.ExecutablePath = Directory.EnumerateFiles(fullDir, "*.exe", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(p => !Path.GetFileName(p).Contains("CrashHandler", StringComparison.OrdinalIgnoreCase));
        }

        if (info.ExecutablePath is not null)
        {
            info.Architecture = PeArchitectureReader.Read(info.ExecutablePath);
            if (info.Architecture == CpuArchitecture.Unknown)
            {
                info.Notes.Add("Çalıştırılabilir dosya (.exe) mimarisi okunamadı (erişim izni veya paketlenmiş EXE).");
            }
        }

        DetectBackend(fullDir, dataDir, info);
        info.EngineVersion = DetectUnityVersion(fullDir, dataDir);
        DetectModLoaders(fullDir, info);
        DetectAntiCheat(fullDir, info);
        ScanAssetsAndTextFiles(fullDir, dataDir, info);
        ScanExternalLocalizationFolders(fullDir, info);

        return info;
    }

    private static string? ReadGameNameFromAppInfo(string dataDir)
    {
        var appInfoPath = Path.Combine(dataDir, "app.info");
        if (!File.Exists(appInfoPath))
        {
            return null;
        }

        try
        {
            var lines = File.ReadAllLines(appInfoPath, Encoding.UTF8);
            if (lines.Length >= 2 && !string.IsNullOrWhiteSpace(lines[1]))
            {
                return lines[1].Trim();
            }

            if (lines.Length >= 1 && !string.IsNullOrWhiteSpace(lines[0]))
            {
                return lines[0].Trim();
            }
        }
        catch
        {
            // Fall back to *_Data prefix.
        }

        return null;
    }

    private static void DetectBackend(string gameDir, string dataDir, GameInfo info)
    {
        var hasIl2Cpp =
            File.Exists(Path.Combine(gameDir, "GameAssembly.dll")) ||
            File.Exists(Path.Combine(dataDir, "il2cpp_data", "Metadata", "global-metadata.dat"));

        var hasMono =
            File.Exists(Path.Combine(dataDir, "Managed", "Assembly-CSharp.dll")) ||
            Directory.Exists(Path.Combine(gameDir, "MonoBleedingEdge"));

        if (hasIl2Cpp)
        {
            info.UnityBackend = UnityBackend.Il2Cpp;
            info.Notes.Add("Backend: IL2CPP (BepInEx 6 BE + Il2CppInterop önerilir).");
        }
        else if (hasMono)
        {
            info.UnityBackend = UnityBackend.Mono;
            info.Notes.Add("Backend: Mono (BepInEx 5.x önerilir).");
        }
        else
        {
            info.UnityBackend = UnityBackend.Unknown;
            info.Notes.Add("Unity backend (Mono/IL2CPP) kesin olarak tespit edilemedi.");
        }
    }

    private static string? DetectUnityVersion(string gameDir, string dataDir)
    {
        var playerDll = Path.Combine(gameDir, "UnityPlayer.dll");
        if (File.Exists(playerDll))
        {
            try
            {
                var versionInfo = FileVersionInfo.GetVersionInfo(playerDll);
                if (!string.IsNullOrWhiteSpace(versionInfo.ProductVersion))
                {
                    var match = UnityVersionRegex().Match(versionInfo.ProductVersion);
                    if (match.Success)
                    {
                        return match.Value;
                    }

                    return versionInfo.ProductVersion.Split(' ')[0].Trim();
                }
            }
            catch
            {
                // Fall back to asset header inspection.
            }
        }

        foreach (var candidate in new[] { "globalgamemanagers", "data.unity3d", "mainData" })
        {
            var path = Path.Combine(dataDir, candidate);
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                using var stream = File.OpenRead(path);
                var buffer = new byte[Math.Min(4096, stream.Length)];
                var read = stream.Read(buffer, 0, buffer.Length);
                var ascii = Encoding.ASCII.GetString(buffer, 0, read);
                var match = UnityVersionRegex().Match(ascii);
                if (match.Success)
                {
                    return match.Value;
                }
            }
            catch
            {
                // Ignore unreadable files during scan.
            }
        }

        return null;
    }

    private static void DetectModLoaders(string gameDir, GameInfo info)
    {
        var bepInExDir = Path.Combine(gameDir, "BepInEx");
        var coreDir = Path.Combine(bepInExDir, "core");
        info.HasBepInEx =
            File.Exists(Path.Combine(coreDir, "BepInEx.Core.dll")) ||
            File.Exists(Path.Combine(coreDir, "BepInEx.dll"));
        info.HasMelonLoader =
            Directory.Exists(Path.Combine(gameDir, "MelonLoader")) &&
            (File.Exists(Path.Combine(gameDir, "version.dll")) || File.Exists(Path.Combine(gameDir, "dobby.dll")));

        if (info.HasBepInEx)
        {
            var pluginsDir = Path.Combine(bepInExDir, "plugins");
            if (Directory.Exists(pluginsDir))
            {
                info.HasXUnityAutoTranslator = Directory
                    .EnumerateFiles(pluginsDir, "*AutoTranslator*.dll", SearchOption.AllDirectories)
                    .Any();
            }
        }
    }

    private static void DetectAntiCheat(string gameDir, GameInfo info)
    {
        var signatures = new (string Marker, string Label)[]
        {
            ("EasyAntiCheat", "EasyAntiCheat"),
            ("EasyAntiCheat_EOS", "EasyAntiCheat EOS"),
            ("BattlEye", "BattlEye"),
            ("GameGuard", "GameGuard"),
            ("XIGNCODE", "XIGNCODE")
        };

        foreach (var (marker, label) in signatures)
        {
            if (Directory.Exists(Path.Combine(gameDir, marker)) ||
                File.Exists(Path.Combine(gameDir, marker + ".dll")) ||
                File.Exists(Path.Combine(gameDir, marker + "_x64.dll")))
            {
                info.HasAntiCheat = true;
                if (!info.AntiCheatNames.Contains(label, StringComparer.OrdinalIgnoreCase))
                {
                    info.AntiCheatNames.Add(label);
                }
            }
        }

        if (info.HasAntiCheat)
        {
            info.Notes.Add($"UYARI: Anti-cheat tespit edildi ({string.Join(", ", info.AntiCheatNames)}). Runtime mod kurmayın!");
        }
    }

    private static void ScanAssetsAndTextFiles(string gameDir, string dataDir, GameInfo info)
    {
        var streamingAssetsDir = Path.Combine(dataDir, "StreamingAssets");
        info.HasStreamingAssets = Directory.Exists(streamingAssetsDir);

        foreach (var assetPath in Directory.EnumerateFiles(dataDir, "*.*", SearchOption.AllDirectories))
        {
            if (IsInsideIgnoredFolder(assetPath))
            {
                continue;
            }

            var ext = Path.GetExtension(assetPath);
            var fileName = Path.GetFileName(assetPath);
            var relative = Path.GetRelativePath(gameDir, assetPath).Replace('\\', '/');

            if (ext.Equals(".assets", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".bundle", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".unity3d", StringComparison.OrdinalIgnoreCase))
            {
                info.AssetFiles.Add(relative);
                if (relative.Contains("localization", StringComparison.OrdinalIgnoreCase) ||
                    relative.Contains("stringtable", StringComparison.OrdinalIgnoreCase))
                {
                    info.HasLocalizationBundles = true;
                }

                continue;
            }

            if (!SupportedTextExtensions.Contains(ext))
            {
                continue;
            }

            if (IgnoredConfigFiles.Contains(fileName))
            {
                continue;
            }

            info.TextFileCandidates.Add(relative);
        }

        info.AssetFiles.Sort(StringComparer.OrdinalIgnoreCase);
        info.TextFileCandidates.Sort(StringComparer.OrdinalIgnoreCase);

        if (info.HasLocalizationBundles)
        {
            info.Notes.Add("Unity Localization bundle'ları bulundu (ileriki fazda AssetsTools.NET ile açılacak).");
        }
    }

    private static void ScanExternalLocalizationFolders(string gameDir, GameInfo info)
    {
        var seen = new HashSet<string>(info.TextFileCandidates, StringComparer.OrdinalIgnoreCase);
        var hasTurkishFile = false;

        foreach (var relativeFolder in ExternalLocalizationFolders)
        {
            var folderPath = Path.Combine(gameDir, relativeFolder);
            if (!Directory.Exists(folderPath))
            {
                continue;
            }

            foreach (var filePath in Directory.EnumerateFiles(folderPath, "*.*", SearchOption.AllDirectories))
            {
                var ext = Path.GetExtension(filePath);
                if (!SupportedTextExtensions.Contains(ext))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(gameDir, filePath).Replace('\\', '/');
                if (seen.Add(relative))
                {
                    info.TextFileCandidates.Add(relative);
                }

                if (Path.GetFileName(filePath).Contains("turkish", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileNameWithoutExtension(filePath).EndsWith("_tr", StringComparison.OrdinalIgnoreCase))
                {
                    hasTurkishFile = true;
                }
            }
        }

        info.TextFileCandidates.Sort(StringComparer.OrdinalIgnoreCase);
        if (hasTurkishFile)
        {
            info.Notes.Add("Mevcut kısmi Türkçe dil dosyası tespit edildi (import-xml ile başlangıç çevirisi olarak içe aktarılabilir).");
        }
    }

    private static bool IsInsideIgnoredFolder(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}.monraido{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
        path.Contains($"{Path.DirectorySeparatorChar}Managed{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
        path.Contains($"{Path.DirectorySeparatorChar}il2cpp_data{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
}
