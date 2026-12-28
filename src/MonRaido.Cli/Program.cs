using System.Text;
using MonRaido.Core.Glossary;
using MonRaido.Core.Models;
using MonRaido.Core.Packaging;
using MonRaido.Core.Profiles;
using MonRaido.Core.Quality;
using MonRaido.Core.Storage;
using MonRaido.Core.Translation;
using MonRaido.Core.Translation.Providers;
using MonRaido.Core.Updates;
using MonRaido.Unity.AssetBundles;
using MonRaido.Unity.FileMode;
using MonRaido.Unity.ModMode;
using MonRaido.Unity.Scanning;
using MonRaido.Unreal.Packaging;
using MonRaido.Unreal.Scanning;

Console.OutputEncoding = Encoding.UTF8;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    PrintHelp();
    return 0;
}

try
{
    var command = args[0].ToLowerInvariant();
    return command switch
    {
        "scan" => RunScan(args[1..]),
        "profiles" => RunProfiles(),
        "cache" => RunCache(),
        "offline-models" => RunOfflineModels(),
        "install-bepinex" => RunInstallBepInEx(args[1..]),
        "uninstall-bepinex" => RunUninstallBepInEx(args[1..]),
        "inspect-bundle" => RunInspectBundle(args[1..]),
        "extract-bundle" => RunExtractBundle(args[1..]),
        "apply-bundle" => RunApplyBundle(args[1..]),
        "patch-catalog" => RunPatchCatalog(args[1..]),
        "quality" => RunQuality(args[1..]),
        "apply-glossary" => RunApplyGlossary(args[1..]),
        "export-patch" => RunExportPatch(args[1..]),
        "ue-scan" => RunUeScan(args[1..]),
        "ue-list-locres" => RunUeListLocres(args[1..]),
        "ue-list-fonts" => RunUeListFonts(args[1..]),
        "ue-extract-locres" => RunUeExtractLocres(args[1..]),
        "ue-build-pak" => RunUeBuildPak(args[1..]),
        "check-update" => await RunCheckUpdateAsync(args[1..]),
        "update-profiles" => await RunUpdateProfilesAsync(args[1..]),
        "plan" => RunPlan(args[1..]),
        "install-mod" => RunInstallMod(args[1..]),
        "uninstall-mod" => RunUninstallMod(args[1..]),
        "extract" => RunExtract(args[1..]),
        "stats" => RunStats(args[1..]),
        "import-xml" => RunImportXml(args[1..]),
        "export-xml" => RunExportXml(args[1..]),
        "import-missing" => RunImportMissing(args[1..]),
        "translate" => await RunTranslateAsync(args[1..]),
        "apply" => RunApply(args[1..]),
        "restore" => RunRestore(args[1..]),
        "export-xunity" => RunExportXUnity(args[1..]),
        "mod-config" => RunModConfig(args[1..]),
        _ => UnknownCommand(command)
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[HATA] {ex.Message}");
    return 1;
}

static int RunScan(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: scan <oyun-klasörü>");
        return 1;
    }

    var scanner = new UnityGameScanner();
    var info = scanner.Scan(args[0]);
    var fontRec = TmpFontBundleMatcher.Match(info.EngineVersion);

    Console.WriteLine($"=== Oyun Tarama Raporu ===");
    Console.WriteLine($"Oyun Adı          : {info.GameName}");
    Console.WriteLine($"Klasör            : {info.GameDirectory}");
    Console.WriteLine($"Motor             : {info.EngineType}");
    Console.WriteLine($"Sürüm             : {info.EngineVersion ?? "Tespit edilemedi"}");
    Console.WriteLine($"Backend           : {info.UnityBackend}");
    Console.WriteLine($"Mimari            : {info.Architecture}");
    Console.WriteLine($"BepInEx           : {(info.HasBepInEx ? "Var" : "Yok")}");
    Console.WriteLine($"MelonLoader       : {(info.HasMelonLoader ? "Var" : "Yok")}");
    Console.WriteLine($"XUnity AutoTrans. : {(info.HasXUnityAutoTranslator ? "Var" : "Yok")}");
    Console.WriteLine($"StreamingAssets   : {(info.HasStreamingAssets ? "Var" : "Yok")}");
    Console.WriteLine($"Localization Bdl. : {(info.HasLocalizationBundles ? "Bulundu" : "Bulunamadı")}");
    Console.WriteLine($"Asset Dosyaları   : {info.AssetFiles.Count}");
    Console.WriteLine($"Metin Adayları    : {info.TextFileCandidates.Count}");
    Console.WriteLine($"Önerilen TMP Font : {fontRec.BundleName} ({fontRec.Reason})");

    foreach (var file in info.TextFileCandidates.Take(10))
    {
        Console.WriteLine($"  - {file}");
    }

    if (info.TextFileCandidates.Count > 10)
    {
        Console.WriteLine($"  ... ve {info.TextFileCandidates.Count - 10} dosya daha.");
    }

    foreach (var note in info.Notes)
    {
        Console.WriteLine($"[NOT] {note}");
    }

    return 0;
}

static int RunProfiles()
{
    var profilesDir = ModProfileCatalog.FindDefaultProfilesDirectory();
    var (root, index) = ModProfileCatalog.Load(profilesDir);

    Console.WriteLine($"=== MonRaido Mod Profilleri ({root}) ===");
    foreach (var profile in index.Profiles.OrderByDescending(p => p.Priority))
    {
        var payloadMark = profile.Mode == ModProfileMode.StaticFile
            ? "dosya-modu"
            : ModProfileCatalog.HasPayloadFiles(root, profile) ? "payload-var" : "payload-yok";
        Console.WriteLine($"- {profile.Id,-24} [{profile.Status,-8}] ({profile.Mode,-10}, {payloadMark}) : {profile.DisplayName}");
    }

    return 0;
}

static int RunCache()
{
    var cacheDir = BepInExCacheManager.EnsureCacheDirectory();
    var archives = BepInExCacheManager.ListArchives(cacheDir);
    Console.WriteLine($"=== BepInEx Cache ({cacheDir}) ===");
    if (archives.Count == 0)
    {
        Console.WriteLine("Klasörde henüz .zip paketi yok.");
        return 0;
    }

    foreach (var a in archives)
    {
        Console.WriteLine($"- {a.FileName} ({a.Backend}, {a.Architecture}, {a.SizeBytes / 1024 / 1024.0:F1} MB)");
    }

    return 0;
}

static int RunOfflineModels()
{
    var st = OfflineModelCacheManager.Inspect();
    Console.WriteLine($"OfflineModels Klasörü : {st.BaseDirectory}");
    Console.WriteLine($"Argos (.argosmodel)   : {(st.HasArgosModel ? string.Join(", ", st.ArgosModelFiles) : "Yok")}");
    Console.WriteLine($"  İndirme URL         : {OfflineModelCacheManager.ArgosDirectDownloadUrl}");
    Console.WriteLine($"  İndeks URL          : {OfflineModelCacheManager.ArgosIndexUrl}");
    Console.WriteLine($"Opus-MT (en->tr)      : {(st.HasOpusModel ? "Hazır (yerel)" : "Yok (ilk açılışta Hugging Face'den iner)")}");
    Console.WriteLine($"  Model Sayfası       : {OfflineModelCacheManager.OpusHuggingFaceUrl}");
    Console.WriteLine($"Köprü Script          : {st.HelperScriptPath ?? "Bulunamadı"}");
    if (st.HelperScriptPath is not null)
    {
        Console.WriteLine();
        Console.WriteLine($"Argos başlat : python \"{st.HelperScriptPath}\" --engine argos");
        Console.WriteLine($"Opus başlat  : python \"{st.HelperScriptPath}\" --engine opus");
    }
    return 0;
}

static int RunInstallBepInEx(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: install-bepinex <oyun-klasörü> [zip-dosyası]");
        return 1;
    }

    var gameDir = args[0];
    var scanner = new UnityGameScanner();
    var info = scanner.Scan(gameDir);
    if (info.HasAntiCheat)
    {
        throw new InvalidOperationException("Anti-cheat tespit edildiği için BepInEx kurulumu güvenlik nedeniyle engellendi.");
    }

    string zipPath;
    if (args.Length >= 2)
    {
        zipPath = args[1];
    }
    else
    {
        var cacheDir = BepInExCacheManager.EnsureCacheDirectory();
        var best = BepInExCacheManager.FindBestArchive(info, cacheDir)
                   ?? throw new FileNotFoundException($"Cache klasöründe {info.UnityBackend}/{info.Architecture} uyumlu BepInEx .zip bulunamadı: {cacheDir}");
        zipPath = best.FilePath;
    }

    var result = BepInExCacheManager.InstallFromArchive(gameDir, zipPath);
    Console.WriteLine($"Kurulan Arşiv     : {result.ArchiveName}");
    Console.WriteLine($"Açılan Dosya      : {result.FilesExtracted}");
    Console.WriteLine($"Yedeklenen Dosya  : {result.FilesBackedUp}");
    Console.WriteLine($"Manifest          : {result.ManifestPath}");
    return 0;
}

static int RunUninstallBepInEx(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: uninstall-bepinex <oyun-klasörü>");
        return 1;
    }

    var result = BepInExCacheManager.Uninstall(args[0]);
    if (result.ArchiveName is null)
    {
        Console.WriteLine("Bu oyunda MonRaido ile kurulmuş BepInEx kaydı bulunamadı.");
        return 0;
    }

    Console.WriteLine($"Kaldırılan Arşiv  : {result.ArchiveName}");
    Console.WriteLine($"Silinen Dosya     : {result.FilesRemoved}");
    Console.WriteLine($"Geri Yüklenen     : {result.FilesRestored}");
    return 0;
}

static int RunInspectBundle(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: inspect-bundle <bundle-yolu>");
        return 1;
    }

    var extractor = new UnityLocalizationBundleExtractor();
    var summary = extractor.InspectBundle(args[0]);
    Console.WriteLine($"=== Bundle İnceleme: {summary.BundleFile} ===");
    Console.WriteLine($"Assets Dosyası    : {summary.AssetsFileName}");
    Console.WriteLine($"Unity Sürümü      : {summary.UnityVersion}");
    Console.WriteLine($"TypeTree          : {(summary.TypeTreeEnabled ? "Aktif (doğrudan okunabilir!)" : "Yok (classdata gerekir)")}");
    Console.WriteLine($"MonoBehaviour     : {summary.MonoBehaviourCount}");
    Console.WriteLine($"TextAsset         : {summary.TextAssetCount}");
    Console.WriteLine($"StringTable       : {summary.StringTableCount}");
    Console.WriteLine($"String Satırları  : {summary.StringEntryCount}");
    return 0;
}

static int RunExtractBundle(string[] args)
{
    if (args.Length < 3)
    {
        Console.Error.WriteLine("Kullanım: extract-bundle <oyun-klasörü> <bundle-yolu> <proje.json>");
        return 1;
    }

    var gameDir = Path.GetFullPath(args[0]);
    var bundlePath = Path.GetFullPath(args[1]);
    var projectPath = Path.GetFullPath(args[2]);

    var project = File.Exists(projectPath)
        ? ProjectStore.Load(projectPath)
        : new TranslationProject { SourceLanguage = "en", TargetLanguage = "tr" };

    var scanner = new UnityGameScanner();
    project.Game = scanner.Scan(gameDir);
    if (string.IsNullOrWhiteSpace(project.ProjectName))
    {
        project.ProjectName = project.Game.GameName;
    }

    var extractor = new UnityLocalizationBundleExtractor();
    var entries = extractor.ExtractFromBundle(gameDir, bundlePath);
    var merge = ProjectStore.MergeEntries(project, entries);
    ProjectStore.Save(project, projectPath);

    Console.WriteLine($"Bundle            : {Path.GetFileName(bundlePath)}");
    Console.WriteLine($"Çıkarılan satır   : {entries.Count}");
    Console.WriteLine($"Yeni eklenen      : {merge.Added}");
    Console.WriteLine($"Güncellenen       : {merge.Updated}");
    Console.WriteLine($"Korunan çeviri    : {merge.PreservedTranslations}");
    Console.WriteLine($"Kaydedildi        : {projectPath}");
    return 0;
}

static int RunApplyBundle(string[] args)
{
    if (args.Length < 3)
    {
        Console.Error.WriteLine("Kullanım: apply-bundle <proje.json> <kaynak.bundle> <hedef.bundle> [--uncompressed]");
        return 1;
    }

    var projectPath = Path.GetFullPath(args[0]);
    var sourceBundle = Path.GetFullPath(args[1]);
    var targetBundle = Path.GetFullPath(args[2]);
    var compressLz4 = !args.Any(a => a.Equals("--uncompressed", StringComparison.OrdinalIgnoreCase));

    var project = ProjectStore.Load(projectPath);
    var map = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var entry in project.Entries)
    {
        if (!string.IsNullOrWhiteSpace(entry.TranslatedText) &&
            entry.Status is TranslationStatus.Approved or TranslationStatus.MachineTranslated)
        {
            map[entry.Key] = entry.TranslatedText!;
        }
    }

    if (sourceBundle.Equals(targetBundle, StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(project.Game.GameDirectory) &&
        targetBundle.StartsWith(project.Game.GameDirectory, StringComparison.OrdinalIgnoreCase))
    {
        BackupManager.EnsureBackup(project.Game.GameDirectory, targetBundle);
    }

    var extractor = new UnityLocalizationBundleExtractor();
    var applied = extractor.ApplyToBundle(sourceBundle, targetBundle, map, compressLz4);
    Console.WriteLine($"Uygulanan satır   : {applied}");
    Console.WriteLine($"Sıkıştırma        : {(compressLz4 ? "LZ4" : "Uncompressed")}");
    Console.WriteLine($"Kaydedildi        : {targetBundle}");

    var catalogPath = AddressablesCatalogPatcher.FindCatalogJsonForBundle(targetBundle);
    if (catalogPath is not null)
    {
        var patch = AddressablesCatalogPatcher.DisableAllBundleCrcs(catalogPath, project.Game.GameDirectory);
        Console.WriteLine($"Catalog CRC       : {patch.CrcEntriesZeroed} kayıt sıfırlandı ({patch.CatalogPath})");
    }

    return 0;
}

static int RunPatchCatalog(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: patch-catalog <catalog.json> [oyun-klasörü]");
        return 1;
    }

    var gameDir = args.Length >= 2 ? args[1] : null;
    var patch = AddressablesCatalogPatcher.DisableAllBundleCrcs(args[0], gameDir);
    Console.WriteLine($"Catalog bulundu   : {patch.CatalogFound}");
    Console.WriteLine($"Sıfırlanan CRC    : {patch.CrcEntriesZeroed}");
    Console.WriteLine($"Yol               : {patch.CatalogPath}");
    return 0;
}

static int RunApplyGlossary(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: apply-glossary <proje.json>");
        return 1;
    }

    var project = ProjectStore.Load(args[0]);
    var updated = DefaultGameGlossary.ApplyExactMatches(project, project.Glossary, overwriteMachineTranslated: true);
    ProjectStore.Save(project, args[0]);
    Console.WriteLine($"Sözlükle güncellenen satır: {updated}");
    return 0;
}

static int RunQuality(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: quality <proje.json>");
        return 1;
    }

    var project = ProjectStore.Load(args[0]);
    var report = TranslationQualityChecker.Audit(project, markIssuesAsNeedsReview: true);
    ProjectStore.Save(project, args[0]);
    Console.WriteLine($"Denetlenen satır : {report.CheckedCount}");
    Console.WriteLine($"Sorunlu satır    : {report.IssueCount}");
    foreach (var issue in report.Issues.Take(20))
    {
        Console.WriteLine($"  - {issue.Key}: {issue.Reason}");
    }

    return 0;
}

static int RunExportPatch(string[] args)
{
    if (args.Length < 3)
    {
        Console.Error.WriteLine("Kullanım: export-patch <proje.json> <oyun-klasörü> <cikti.zip> [--version 1.0.0]");
        return 1;
    }

    var project = ProjectStore.Load(args[0]);
    var gameDir = Path.GetFullPath(args[1]);
    var zipPath = Path.GetFullPath(args[2]);
    var version = GetOption(args, "--version") ?? "1.0.0";

    var files = new List<(string, string)>();
    foreach (var rel in project.Entries.Select(e => e.SourceFile).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase))
    {
        var full = Path.Combine(gameDir, rel.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(full))
        {
            files.Add((full, rel));
            if (full.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))
            {
                var cat = AddressablesCatalogPatcher.FindCatalogJsonForBundle(full);
                if (cat is not null && File.Exists(cat))
                {
                    var catRel = Path.GetRelativePath(gameDir, cat).Replace('\\', '/');
                    if (!files.Any(f => f.Item2.Equals(catRel, StringComparison.OrdinalIgnoreCase)))
                    {
                        files.Add((cat, catRel));
                    }
                }
            }
        }
    }

    var result = PatchPackageExporter.ExportZip(project, zipPath, files, version);
    Console.WriteLine($"Yama paketi hazır : {result.ZipPath} ({result.FilesIncluded} dosya, %{result.CompletionPercent:F1})");
    return 0;
}

static int RunUeScan(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: ue-scan <oyun-klasörü>");
        return 1;
    }

    var ue = new UnrealGameScanner().Scan(args[0]);
    Console.WriteLine($"=== Unreal Engine Tarama Raporu ===");
    Console.WriteLine($"Oyun Adı          : {ue.BaseInfo.GameName}");
    Console.WriteLine($"Motor / Sürüm     : Unreal / {ue.BaseInfo.EngineVersion ?? "Tespit edilemedi"}");
    Console.WriteLine($"Paks Klasörü      : {ue.PaksDirectory}");
    Console.WriteLine($"Yapı              : {(ue.IsIoStore ? $"IoStore ({ue.UtocFileCount} .utoc / {ue.PakFileCount} .pak)" : $"Klasik .pak ({ue.PakFileCount})")}");
    Console.WriteLine($"~mods Klasörü     : {(ue.HasModsFolder ? "Var" : "Yok")}");
    Console.WriteLine($"Anti-Cheat        : {(ue.BaseInfo.HasAntiCheat ? string.Join(", ", ue.BaseInfo.AntiCheatNames) : "Tespit edilmedi")}");
    foreach (var note in ue.BaseInfo.Notes) Console.WriteLine($"[NOT] {note}");
    return 0;
}

static int RunUeListLocres(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: ue-list-locres <oyun-klasörü> [--aes 0x...]");
        return 1;
    }

    var aes = GetOption(args, "--aes");
    var includeEngine = args.Any(a => a.Equals("--include-engine", StringComparison.OrdinalIgnoreCase));
    var ue = new UnrealGameScanner().Scan(args[0]);
    var reader = new UnrealPakReader();
    var files = reader.ListLocresFiles(ue.PaksDirectory, ue.BaseInfo.EngineVersion, aes, includeEngine);
    Console.WriteLine($"Bulunan oyun .locres sayısı: {files.Count}");
    if (files.Count == 0 && !includeEngine)
    {
        Console.WriteLine("[NOT] <Oyun>/Content/Localization/ altında .locres bulunamadı (metinler StringTable/DataTable/Blueprint içinde olabilir).");
    }
    foreach (var f in files) Console.WriteLine($"  - {f}");
    return 0;
}

static int RunUeListFonts(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: ue-list-fonts <oyun-klasörü> [--aes 0x...]");
        return 1;
    }

    var aes = GetOption(args, "--aes");
    var ue = new UnrealGameScanner().Scan(args[0]);
    var reader = new UnrealPakReader();
    var fonts = reader.ListUfontFiles(ue.PaksDirectory, ue.BaseInfo.EngineVersion, aes);
    Console.WriteLine($"Bulunan .ufont sayısı: {fonts.Count}");
    foreach (var f in fonts) Console.WriteLine($"  - {f}");
    return 0;
}

static int RunUeExtractLocres(string[] args)
{
    if (args.Length < 3)
    {
        Console.Error.WriteLine("Kullanım: ue-extract-locres <oyun-klasörü> <ic-locres-yolu> <proje.json> [--aes 0x...]");
        return 1;
    }

    var gameDir = Path.GetFullPath(args[0]);
    var internalPath = args[1];
    var projectPath = Path.GetFullPath(args[2]);
    var aes = GetOption(args, "--aes");

    var ue = new UnrealGameScanner().Scan(gameDir);
    var project = File.Exists(projectPath)
        ? ProjectStore.Load(projectPath)
        : new TranslationProject { ProjectName = ue.BaseInfo.GameName, SourceLanguage = "en", TargetLanguage = "tr" };
    project.Game = ue.BaseInfo;

    var reader = new UnrealPakReader();
    var entries = reader.ExtractLocresEntries(ue.PaksDirectory, internalPath, ue.BaseInfo.EngineVersion, aes);
    var merge = ProjectStore.MergeEntries(project, entries);
    ProjectStore.Save(project, projectPath);

    Console.WriteLine($"Çıkarılan satır   : {entries.Count}");
    Console.WriteLine($"Yeni eklenen      : {merge.Added}");
    Console.WriteLine($"Korunan çeviri    : {merge.PreservedTranslations}");
    Console.WriteLine($"Kaydedildi        : {projectPath}");
    return 0;
}

static async Task<int> RunCheckUpdateAsync(string[] args)
{
    var config = GitHubUpdateService.LoadConfig();
    if (args.Length > 0 && !args[0].StartsWith('-'))
    {
        config.GitHubRepo = args[0].Trim();
    }

    var current = typeof(Program).Assembly.GetName().Version ?? new Version(0, 5, 0);
    var res = await GitHubUpdateService.CheckLatestReleaseAsync(config, current);
    Console.WriteLine(res.Message);
    if (res.LatestRelease is not null && !string.IsNullOrWhiteSpace(res.LatestRelease.HtmlUrl))
    {
        Console.WriteLine($"Release: {res.LatestRelease.HtmlUrl}");
    }
    return res.Succeeded ? 0 : 1;
}

static async Task<int> RunUpdateProfilesAsync(string[] args)
{
    var config = GitHubUpdateService.LoadConfig();
    if (args.Length > 0 && !args[0].StartsWith('-'))
    {
        config.GitHubRepo = args[0].Trim();
    }

    var current = typeof(Program).Assembly.GetName().Version ?? new Version(0, 5, 0);
    var check = await GitHubUpdateService.CheckLatestReleaseAsync(config, current);
    if (!check.Succeeded || check.LatestRelease is null)
    {
        Console.Error.WriteLine(check.Message);
        return 1;
    }

    var profilesDir = ModProfileCatalog.FindDefaultProfilesDirectory();
    var res = await GitHubUpdateService.DownloadAndInstallProfilesAsync(check.LatestRelease, profilesDir, current);
    Console.WriteLine(res.Message);
    return res.Succeeded ? 0 : 1;
}

static int RunUeBuildPak(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Kullanım: ue-build-pak <proje.json> <oyun-klasörü> [--out hedef.pak] [--aes 0x...] [--target-culture dil] [--font-target yol.ufont --font-source dosya.ttf/.ufont]");
        return 1;
    }

    var project = ProjectStore.Load(args[0]);
    var outPak = GetOption(args, "--out");
    var aes = GetOption(args, "--aes");
    var targetCulture = GetOption(args, "--target-culture");
    var fontTarget = GetOption(args, "--font-target");
    var fontSource = GetOption(args, "--font-source");
    Dictionary<string, string>? fontOverrides = null;
    if (!string.IsNullOrWhiteSpace(fontTarget) && !string.IsNullOrWhiteSpace(fontSource))
    {
        fontOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [fontTarget] = fontSource
        };
    }

    var pipeline = new UnrealLocresPipeline();
    var result = pipeline.BuildModsPak(
        project,
        args[1],
        outPak,
        aes,
        fontOverrides: fontOverrides,
        overrideCulture: targetCulture);
    Console.WriteLine($"Yama .pak hazır   : {result.OutputPakPath}");
    Console.WriteLine($"Dosya / Satır     : {result.FilesPatched} / {result.EntriesApplied}");
    if (result.WrittenLocresPaths is { Count: > 0 })
    {
        foreach (var path in result.WrittenLocresPaths)
        {
            Console.WriteLine($"  -> {path}");
        }
    }
    return 0;
}

static int RunPlan(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: plan <oyun-klasörü>");
        return 1;
    }

    var scanner = new UnityGameScanner();
    var info = scanner.Scan(args[0]);
    var profilesDir = ModProfileCatalog.FindDefaultProfilesDirectory();
    var (root, index) = ModProfileCatalog.Load(profilesDir);
    var result = ModProfileResolver.Resolve(info, index.Profiles);

    Console.WriteLine($"=== Kurulum Planı: {info.GameName} ===");
    Console.WriteLine($"Motor / Sürüm     : {info.EngineType} / {info.EngineVersion ?? "?"} ({info.UnityBackend}, {info.Architecture})");
    Console.WriteLine($"BepInEx           : {(info.HasBepInEx ? "Kurulu" : "Kurulu değil")}");
    Console.WriteLine($"Anti-Cheat        : {(info.HasAntiCheat ? "VAR (" + string.Join(", ", info.AntiCheatNames) + ")" : "Tespit edilmedi")}");

    if (result.Primary is not null)
    {
        var hasPayload = ModProfileCatalog.HasPayloadFiles(root, result.Primary);
        Console.WriteLine($"Önerilen Profil   : {result.Primary.Id} [{result.Primary.Status}] — {result.Primary.DisplayName}");
        Console.WriteLine($"Mod Türü          : {result.Primary.Mode}");
        if (!string.IsNullOrWhiteSpace(result.Primary.BepInExDownloadHint))
        {
            Console.WriteLine($"Gerekli BepInEx   : {result.Primary.BepInExDownloadHint}");
        }
        if (result.Primary.Mode == ModProfileMode.RuntimeMod)
        {
            Console.WriteLine($"Hazır Payload     : {(hasPayload ? "Var (kuruluma hazır)" : "Yok (şablon)")}");
        }
        if (!string.IsNullOrWhiteSpace(result.Primary.RecommendedFontBundle))
        {
            Console.WriteLine($"Önerilen Font     : {result.Primary.RecommendedFontBundle}");
        }
    }
    else
    {
        Console.WriteLine("Önerilen Profil   : Eşleşen profil bulunamadı.");
    }

    if (result.Alternatives.Count > 0)
    {
        Console.WriteLine("Alternatifler     :");
        foreach (var alt in result.Alternatives)
        {
            Console.WriteLine($"  - {alt.Id} [{alt.Status}] ({alt.Mode}) : {alt.DisplayName}");
        }
    }

    foreach (var warning in result.Warnings)
    {
        Console.WriteLine($"[UYARI] {warning}");
    }

    return 0;
}

static int RunInstallMod(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: install-mod <oyun-klasörü> [--profile id]");
        return 1;
    }

    var gameDir = args[0];
    var requestedProfileId = GetOption(args, "--profile");
    var scanner = new UnityGameScanner();
    var info = scanner.Scan(gameDir);
    var profilesDir = ModProfileCatalog.FindDefaultProfilesDirectory();
    var (root, index) = ModProfileCatalog.Load(profilesDir);

    ModProfile? selected;
    if (!string.IsNullOrWhiteSpace(requestedProfileId))
    {
        selected = index.Profiles.FirstOrDefault(p => p.Id.Equals(requestedProfileId, StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidOperationException($"Profil bulunamadı: {requestedProfileId}");
    }
    else
    {
        var plan = ModProfileResolver.Resolve(info, index.Profiles);
        if (plan.BlockedByAntiCheat)
        {
            throw new InvalidOperationException("Anti-cheat tespit edildiği için runtime mod kurulumu güvenlik nedeniyle durduruldu.");
        }

        selected = plan.Primary ?? throw new InvalidOperationException("Bu oyun için uygun profil bulunamadı.");
    }

    if (info.HasAntiCheat && selected.Mode == ModProfileMode.RuntimeMod)
    {
        throw new InvalidOperationException("Anti-cheat tespit edildiği için runtime mod kurulumu engellendi.");
    }

    if (selected.Mode == ModProfileMode.StaticFile)
    {
        Console.WriteLine($"'{selected.Id}' bir Dosya Modu profilidir. Kullanmak için: extract -> translate -> apply");
        return 0;
    }

    if (!ModProfileCatalog.HasPayloadFiles(root, selected))
    {
        throw new InvalidOperationException($"'{selected.Id}' profilinde henüz hazır payload dosyası yok (Durum: {selected.Status}).");
    }

    var install = ModInstaller.Install(gameDir, root, selected);
    Console.WriteLine($"Kurulan Profil    : {install.ProfileId}");
    Console.WriteLine($"Kopyalanan Dosya  : {install.FilesCopied}");
    Console.WriteLine($"Yedeklenen Dosya  : {install.FilesBackedUp}");
    Console.WriteLine($"Manifest          : {install.ManifestPath}");
    if (!info.HasBepInEx && !string.IsNullOrWhiteSpace(selected.BepInExDownloadHint))
    {
        Console.WriteLine($"[NOT] Oyunda BepInEx henüz kurulu değil. Önce şunu indirip kurun: {selected.BepInExDownloadHint}");
    }

    return 0;
}

static int RunUninstallMod(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: uninstall-mod <oyun-klasörü>");
        return 1;
    }

    var result = ModInstaller.Uninstall(args[0]);
    if (result.ProfileId is null)
    {
        Console.WriteLine("Bu oyun klasöründe kayıtlı MonRaido mod kurulumu bulunamadı.");
        return 0;
    }

    Console.WriteLine($"Kaldırılan Profil : {result.ProfileId}");
    Console.WriteLine($"Silinen Dosya     : {result.FilesRemoved}");
    Console.WriteLine($"Geri Yüklenen     : {result.FilesRestored}");
    return 0;
}

static int RunExtract(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Kullanım: extract <oyun-klasörü> <proje.json> [--file filtre]");
        return 1;
    }

    var gameDir = args[0];
    var projectPath = args[1];
    var fileFilter = GetOption(args, "--file");

    var project = File.Exists(projectPath)
        ? ProjectStore.Load(projectPath)
        : new TranslationProject { SourceLanguage = "en", TargetLanguage = "tr" };

    var pipeline = new UnityFilePipeline();
    var summary = pipeline.ExtractIntoProject(project, gameDir, fileFilter);
    ProjectStore.Save(project, projectPath);

    Console.WriteLine($"Taranan dosya     : {summary.FilesScanned}");
    Console.WriteLine($"Bulunan satır     : {summary.EntriesExtracted}");
    Console.WriteLine($"Yeni eklenen      : {summary.Merge.Added}");
    Console.WriteLine($"Güncellenen       : {summary.Merge.Updated}");
    Console.WriteLine($"Değişmeyen        : {summary.Merge.Unchanged}");
    Console.WriteLine($"Korunan çeviri    : {summary.Merge.PreservedTranslations}");
    Console.WriteLine($"Kaydedildi        : {Path.GetFullPath(projectPath)}");
    return 0;
}

static int RunStats(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: stats <proje.json>");
        return 1;
    }

    var project = ProjectStore.Load(args[0]);
    var total = project.Entries.Count;
    var approved = project.Entries.Count(e => e.Status == TranslationStatus.Approved);
    var machine = project.Entries.Count(e => e.Status == TranslationStatus.MachineTranslated);
    var review = project.Entries.Count(e => e.Status == TranslationStatus.NeedsReview);
    var ignored = project.Entries.Count(e => e.Status == TranslationStatus.Ignored);
    var untranslated = project.Entries.Count(e => e.Status == TranslationStatus.Untranslated);
    var done = approved + machine;
    var pct = total > 0 ? (double)done / total * 100.0 : 0.0;

    Console.WriteLine($"=== Proje İstatistikleri: {project.ProjectName} ===");
    Console.WriteLine($"Toplam satır      : {total}");
    Console.WriteLine($"Onaylı (Approved) : {approved}");
    Console.WriteLine($"Makine (Machine)  : {machine}");
    Console.WriteLine($"İnceleme (Review) : {review}");
    Console.WriteLine($"Çevrilmemiş       : {untranslated}");
    Console.WriteLine($"Yoksayılan        : {ignored}");
    Console.WriteLine($"İlerleme          : %{pct:F1}");
    return 0;
}

static int RunImportXml(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Kullanım: import-xml <proje.json> <mevcut-turkce.xml>");
        return 1;
    }

    var projectPath = args[0];
    var xmlPath = args[1];
    var project = ProjectStore.Load(projectPath);
    var existingMap = XmlResourceExtractor.ReadKeyValueMap(xmlPath);

    var matched = 0;
    foreach (var entry in project.Entries)
    {
        if (existingMap.TryGetValue(entry.Key, out var value))
        {
            entry.TranslatedText = value;
            entry.Status = TranslationStatus.Approved;
            entry.UpdatedAt = DateTimeOffset.UtcNow;
            matched++;
        }
    }

    var projectKeys = new HashSet<string>(project.Entries.Select(e => e.Key), StringComparer.Ordinal);
    var unmatched = existingMap.Keys.Count(k => !projectKeys.Contains(k));

    ProjectStore.Save(project, projectPath);
    Console.WriteLine($"XML'deki toplam anahtar : {existingMap.Count}");
    Console.WriteLine($"Projeyle eşleşen        : {matched}");
    Console.WriteLine($"Ana kaynakta olmayan    : {unmatched}");
    return 0;
}

static int RunExportXml(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Kullanım: export-xml <proje.json> <cikti.xml>");
        return 1;
    }

    var project = ProjectStore.Load(args[0]);
    var count = XmlResourceExtractor.WriteLanguageFile(args[1], project.Entries);
    Console.WriteLine($"Dışa aktarılan XML satır: {count} -> {Path.GetFullPath(args[1])}");
    return 0;
}

static int RunImportMissing(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Kullanım: import-missing <proje.json> <missing_strings.txt>");
        return 1;
    }

    var projectPath = args[0];
    var missingPath = args[1];
    if (!File.Exists(missingPath))
    {
        throw new FileNotFoundException($"Eksik metin dosyası bulunamadı: {missingPath}");
    }

    var project = File.Exists(projectPath)
        ? ProjectStore.Load(projectPath)
        : new TranslationProject { SourceLanguage = "en", TargetLanguage = "tr" };

    var incoming = new List<TranslationEntry>();
    var seen = new HashSet<string>(StringComparer.Ordinal);
    const string sourceTag = "runtime/missing_strings.txt";

    foreach (var rawLine in File.ReadAllLines(missingPath, Encoding.UTF8))
    {
        var line = rawLine.TrimEnd('\r', '\n');
        if (string.IsNullOrWhiteSpace(line))
        {
            continue;
        }

        var unescaped = line
            .Replace("\\=", "=", StringComparison.Ordinal)
            .Replace("\\n", "\n", StringComparison.Ordinal)
            .Replace("\\\\", "\\", StringComparison.Ordinal);

        if (!seen.Add(unescaped))
        {
            continue;
        }

        var key = "rt:" + MonRaido.Core.Text.TextHasher.ComputeSha256Hex(unescaped)[..12];
        incoming.Add(new TranslationEntry
        {
            Id = MonRaido.Core.Text.TextHasher.CreateEntryId(sourceTag, key),
            Key = key,
            SourceFile = sourceTag,
            SourceText = unescaped,
            SourceHash = MonRaido.Core.Text.TextHasher.ComputeSha256Hex(unescaped),
            Context = "runtime-hook",
            Status = TranslationStatus.Untranslated
        });
    }

    var merge = ProjectStore.MergeEntries(project, incoming);
    ProjectStore.Save(project, projectPath);

    Console.WriteLine($"Okunan benzersiz metin : {incoming.Count}");
    Console.WriteLine($"Yeni eklenen           : {merge.Added}");
    Console.WriteLine($"Değişmeyen             : {merge.Unchanged}");
    Console.WriteLine($"Korunan çeviri         : {merge.PreservedTranslations}");
    Console.WriteLine($"Kaydedildi             : {Path.GetFullPath(projectPath)}");
    return 0;
}

static async Task<int> RunTranslateAsync(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: translate <proje.json> [--provider noop|nllb|openai] [--endpoint URL] [--model MODEL] [--batch-size N]");
        return 1;
    }

    var projectPath = args[0];
    var providerName = GetOption(args, "--provider") ?? "noop";
    var batchSize = int.TryParse(GetOption(args, "--batch-size"), out var parsedBatch) ? parsedBatch : 25;

    var project = ProjectStore.Load(projectPath);
    ITranslationProvider provider;

    if (providerName.Equals("nllb", StringComparison.OrdinalIgnoreCase))
    {
        var endpoint = GetOption(args, "--endpoint")
                       ?? Environment.GetEnvironmentVariable("MONRAIDO_NLLB_ENDPOINT")
                       ?? "http://127.0.0.1:7860/api/v4/translator";
        provider = new NllbApiProvider(new NllbApiOptions { Endpoint = endpoint, AutoDetectScript = true });
    }
    else if (providerName.Equals("openai", StringComparison.OrdinalIgnoreCase))
    {
        var endpoint = GetOption(args, "--endpoint")
                       ?? Environment.GetEnvironmentVariable("MONRAIDO_API_ENDPOINT")
                       ?? "https://api.openai.com/v1/chat/completions";
        var model = GetOption(args, "--model")
                    ?? Environment.GetEnvironmentVariable("MONRAIDO_MODEL")
                    ?? "gpt-4o-mini";
        var apiKey = GetOption(args, "--api-key")
                     ?? Environment.GetEnvironmentVariable("MONRAIDO_API_KEY");

        provider = new OpenAiCompatibleProvider(new OpenAiCompatibleOptions
        {
            Endpoint = endpoint,
            Model = model,
            ApiKey = apiKey
        });
    }
    else
    {
        provider = new NoOpProvider("[TR] ");
    }

    var pipeline = new TranslationPipeline(provider);
    var result = await pipeline.TranslatePendingAsync(project, batchSize);
    ProjectStore.Save(project, projectPath);

    Console.WriteLine($"Sağlayıcı         : {provider.Name}");
    Console.WriteLine($"Çevrilen satır    : {result.TranslatedCount}");
    Console.WriteLine($"Atlanan satır     : {result.SkippedCount}");
    Console.WriteLine($"Uyarı (etiket)    : {result.WarningCount}");
    return 0;
}

static int RunApply(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Kullanım: apply <proje.json> <oyun-klasörü>");
        return 1;
    }

    var project = ProjectStore.Load(args[0]);
    var pipeline = new UnityFilePipeline();
    var summary = pipeline.ApplyProjectToGame(project, args[1]);

    Console.WriteLine($"Yamalanan dosya   : {summary.FilesPatched}");
    Console.WriteLine($"Uygulanan satır   : {summary.EntriesApplied}");
    Console.WriteLine($"Yedek klasörü     : {BackupManager.GetBackupRoot(args[1])}");
    return 0;
}

static int RunRestore(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Kullanım: restore <oyun-klasörü>");
        return 1;
    }

    var restored = BackupManager.RestoreAll(args[0]);
    Console.WriteLine($"Geri yüklenen dosya: {restored}");
    return 0;
}

static int RunExportXUnity(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Kullanım: export-xunity <proje.json> <cikti.txt>");
        return 1;
    }

    var project = ProjectStore.Load(args[0]);
    var count = ProjectStore.ExportXUnityDictionary(project, args[1]);
    Console.WriteLine($"Dışa aktarılan satır: {count} -> {Path.GetFullPath(args[1])}");
    return 0;
}

static int RunModConfig(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Kullanım: mod-config <oyun-klasörü> <çıktı-klasörü> [--project proje.json]");
        return 1;
    }

    var scanner = new UnityGameScanner();
    var info = scanner.Scan(args[0]);
    var outputDir = Path.GetFullPath(args[1]);
    var configRoot = Path.Combine(outputDir, "BepInEx", "config");
    var monRaidoDir = Path.Combine(configRoot, "MonRaido");
    Directory.CreateDirectory(monRaidoDir);

    var iniPath = Path.Combine(configRoot, "AutoTranslatorConfig.ini");
    var monRaidoConfigPath = Path.Combine(monRaidoDir, "monraido_runtime.json");
    var dictionaryPath = Path.Combine(monRaidoDir, "dictionary.tr.txt");
    var guidePath = Path.Combine(outputDir, "KURULUM.md");

    File.WriteAllText(iniPath, BepInExConfigBuilder.BuildXUnityConfigIni(info), new UTF8Encoding(false));
    var config = BepInExConfigBuilder.BuildMonRaidoConfig(info);
    File.WriteAllText(monRaidoConfigPath, BepInExConfigBuilder.SerializeMonRaidoConfig(config), new UTF8Encoding(false));
    File.WriteAllText(guidePath, BepInExConfigBuilder.BuildInstallGuideMarkdown(info), new UTF8Encoding(false));

    var projectArg = GetOption(args, "--project");
    if (!string.IsNullOrWhiteSpace(projectArg) && File.Exists(projectArg))
    {
        var project = ProjectStore.Load(projectArg);
        var exported = ProjectStore.ExportXUnityDictionary(project, dictionaryPath);
        Console.WriteLine($"Sözlük aktarıldı          : {exported} satır -> {dictionaryPath}");
    }
    else if (!File.Exists(dictionaryPath))
    {
        File.WriteAllText(dictionaryPath, "// MonRaido sözlük dosyası (kaynak=hedef, UTF-8)\n", new UTF8Encoding(false));
    }

    Console.WriteLine($"Oyun Adı                  : {info.GameName} ({info.EngineVersion ?? "?"}, {info.UnityBackend}, {info.Architecture})");
    Console.WriteLine($"XUnity Config             : {iniPath}");
    Console.WriteLine($"MonRaido Runtime Config   : {monRaidoConfigPath}");
    Console.WriteLine($"Sözlük Dosyası            : {dictionaryPath}");
    Console.WriteLine($"Kurulum Rehberi           : {guidePath}");
    Console.WriteLine($"Önerilen TMP Font Fallback: {config.FallbackTmpFontBundle}");
    return 0;
}

static string? GetOption(string[] args, string name)
{
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            return args[i + 1];
        }
    }

    return null;
}

static int UnknownCommand(string command)
{
    Console.Error.WriteLine($"Bilinmeyen komut: {command}");
    PrintHelp();
    return 1;
}

static void PrintHelp()
{
    Console.WriteLine("""
        MonRaido Game Translator CLI (Unity Çift Mod İskeleti)

        Komutlar:
          scan <oyun-klasörü>                                  Unity sürümünü, Mono/IL2CPP backend ve dosyaları tara
          profiles                                             Hazır mod profillerini ve durumlarını listele
          cache                                                Program Cache klasöründeki BepInEx .zip paketlerini listele
          offline-models                                       Cache\OfflineModels (Argos & Opus-MT) durumu ve indirme linkleri
          install-bepinex <oyun-klasörü> [zip]                 Cache'den uygun BepInEx paketini manifestli kur
          uninstall-bepinex <oyun-klasörü>                     Manifestteki BepInEx dosyalarını temiz kaldır
          inspect-bundle <bundle-yolu>                         UnityFS localization bundle içeriğini (StringTable) incele
          extract-bundle <oyun> <bundle> <proje.json>          Bundle içindeki StringTable / TextAsset metinlerini çıkar
          apply-bundle <proje.json> <kaynak> <hedef>           Çevirileri yeni UnityFS bundle içine geri paketle (LZ4)
          plan <oyun-klasörü>                                  Oyunu analiz edip en uygun mod profilini ve BepInEx'i öner
          install-mod <oyun-klasörü> [--profile id]            Uygun profili manifestli şekilde oyuna kur
          uninstall-mod <oyun-klasörü>                         Manifestteki MonRaido dosyalarını temiz kaldır
          extract <oyun-klasörü> <proje.json> [--file filtre]  JSON/CSV/XML metinlerini proje dosyasına çıkar (delta merge)
          stats <proje.json>                                   Projedeki çeviri ilerleme istatistiklerini göster
          import-xml <proje.json> <mevcut-turkce.xml>          Mevcut kısmi XML çevirilerini projeye aktar
          export-xml <proje.json> <cikti.xml>                  Çevirileri <resource> XML dil dosyası olarak dışa aktar
          import-missing <proje.json> <missing_strings.txt>    Mod modunda yakalanan yeni metinleri projeye ekle
          translate <proje.json> [--provider noop|nllb|openai]  Bekleyen satırları maskeleyerek çevir
          apply <proje.json> <oyun-klasörü>                    Orijinalleri yedekleyip çevirileri oyun dosyalarına yaz
          restore <oyun-klasörü>                               Yedeklenmiş orijinal oyun dosyalarını geri yükle
          export-xunity <proje.json> <cikti.txt>               XUnity / BepInEx ortak sözlüğünü (.txt) dışa aktar
          mod-config <oyun-klasörü> <çıktı-klasörü>            BepInEx / XUnity ayarlarını ve TMP font önerisini üret
          check-update [sahip/depo]                            GitHub Releases üzerinden yeni sürümü kontrol et
          update-profiles [sahip/depo]                         GitHub Release içindeki mod-profiles*.zip paketini doğrula ve güncelle
        """);
}
