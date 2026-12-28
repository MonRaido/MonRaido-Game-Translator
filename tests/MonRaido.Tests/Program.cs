using System.IO.Compression;
using System.Text;
using MonRaido.Core.Glossary;
using MonRaido.Core.Models;
using MonRaido.Core.Packaging;
using MonRaido.Core.Profiles;
using MonRaido.Core.Quality;
using MonRaido.Core.Storage;
using MonRaido.Core.Text;
using MonRaido.Core.Translation;
using MonRaido.Core.Translation.Providers;
using MonRaido.Core.Updates;
using MonRaido.Mod.BepInEx;
using MonRaido.Unity.AssetBundles;
using MonRaido.Unity.FileMode;
using MonRaido.Unity.ModMode;
using MonRaido.Unity.Scanning;
using MonRaido.Unreal.Localization;
using MonRaido.Unreal.Packaging;

Console.OutputEncoding = Encoding.UTF8;

var tests = new (string Name, Func<Task> Run)[]
{
    ("PlaceholderMasker preserves tags, format args and newlines", TestPlaceholderMasker),
    ("ProjectStore delta merge preserves existing translations", TestProjectStoreDeltaMerge),
    ("ProjectStore exports XUnity dictionary with Turkish chars", TestExportXUnityDictionary),
    ("JsonTextExtractor extracts & applies Turkish strings cleanly", TestJsonExtractorRoundTrip),
    ("CsvTextExtractor handles quoted commas and round-trips", TestCsvExtractorRoundTrip),
    ("XmlResourceExtractor extracts, applies & exports Turkish XML", TestXmlResourceExtractorRoundTrip),
    ("UnityFilePipeline + BackupManager safely patches and restores", TestFilePipelineAndBackupRestore),
    ("UnityGameScanner detects Mono and IL2CPP mock games", TestUnityScannerMonoAndIl2Cpp),
    ("PeArchitectureReader parses x86 and x64 PE headers", TestPeArchitectureReader),
    ("TmpFontBundleMatcher maps Unity versions accurately", TestTmpFontBundleMatcher),
    ("TranslationPipeline masks tokens and flags missing placeholders", TestTranslationPipeline),
    ("RuntimeDictionary translates, escapes, reloads & skips loops", TestRuntimeDictionary),
    ("RuntimeTextFilter skips counters, prices, URLs & Turkish text", TestRuntimeTextFilter),
    ("UnityGameScanner reads real name from app.info & builds IL2CPP guide", TestAppInfoAndIl2CppGuide),
    ("NllbApiProvider & RuntimeTranslator parse multi-engine responses", TestMultiEngineParsers),
    ("RuntimeSettings persists engine & endpoint configuration", TestRuntimeSettingsRoundTrip),
    ("ModProfileResolver matches archetypes, overrides & blocks anti-cheat", TestModProfileResolver),
    ("ModInstaller installs with manifest, preserves config & uninstalls cleanly", TestModInstallerLifecycle),
    ("BepInExCacheManager matches zip archives, installs & uninstalls cleanly", TestBepInExCacheManager),
    ("AddressablesCatalogPatcher zeroes CRCs while keeping exact byte length", TestAddressablesCatalogPatcher),
    ("DefaultGameGlossary & TranslationQualityChecker catch issues & polish UI", TestGlossaryAndQuality),
    ("PatchPackageExporter builds clean shareable ZIP excluding secrets", TestPatchPackageExporter),
    ("LocresCodec round-trips v3 CityHash64 & v0 Legacy with Turkish chars", TestLocresCodecRoundTrip),
    ("UnrealPakWriter creates valid v3 ~mods .pak with SHA-1 footer", TestUnrealPakWriter),
    ("UnrealLocresPipeline rewrites target culture cleanly", TestUnrealTargetCultureRewrite),
    ("ManualAiBatchHelper chunks by chars, separator & aligns numbered replies", TestManualAiBatchHelper),
    ("GitHubUpdateService parses releases & verifies SHA-256 profile zips safely", TestGitHubUpdateService),
    ("BepInExCacheManager enables console & FormatNetworkBlockWarning detects DNS blocks", TestBepInExCfgAndNetworkWarning),
    ("OfflineModelCacheManager initializes README & detects Argos/Opus models", TestOfflineModelCacheManager)
};

var passed = 0;
var failed = 0;

foreach (var (name, run) in tests)
{
    try
    {
        await run();
        Console.WriteLine($"[PASS] {name}");
        passed++;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        failed++;
    }
}

Console.WriteLine();
Console.WriteLine($"Sonuç: {passed} geçti, {failed} başarısız.");
return failed == 0 ? 0 : 1;

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void AssertEqual<T>(T expected, T actual, string message)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"{message} | Expected: '{expected}', Actual: '{actual}'");
    }
}

static string CreateTempDir()
{
    var dir = Path.Combine(Path.GetTempPath(), "monraido-tests-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    return dir;
}

static Task TestPlaceholderMasker()
{
    const string input = "<color=#ffcc00>Hello {0}</color>, you have %d coins!\nReady?";
    var masked = PlaceholderMasker.Mask(input);
    Assert(masked.Tokens.Count == 5, $"Expected 5 tokens, got {masked.Tokens.Count}");
    Assert(!masked.Text.Contains("<color", StringComparison.Ordinal), "Tag should be masked.");

    var translated = masked.Text.Replace("Hello", "Merhaba").Replace("you have", "sahipsin:").Replace("coins!", "altın!").Replace("Ready?", "Hazır mısın?");
    var restored = PlaceholderMasker.Restore(masked, translated);
    Assert(restored.Contains("<color=#ffcc00>", StringComparison.Ordinal), "Opening tag missing.");
    Assert(restored.Contains("{0}", StringComparison.Ordinal), "{0} missing.");
    Assert(restored.Contains("</color>", StringComparison.Ordinal), "Closing tag missing.");
    Assert(restored.Contains("%d", StringComparison.Ordinal), "%d missing.");
    Assert(restored.Contains('\n'), "Newline missing.");
    AssertEqual(0, PlaceholderMasker.FindMissingMarkers(masked, translated).Count, "No markers should be missing.");
    return Task.CompletedTask;
}

static Task TestProjectStoreDeltaMerge()
{
    var project = new TranslationProject { ProjectName = "Demo" };
    var first = new[]
    {
        new TranslationEntry { Key = "ui.start", SourceFile = "a.json", SourceText = "Start" },
        new TranslationEntry { Key = "ui.quit", SourceFile = "a.json", SourceText = "Quit" }
    };

    var merge1 = ProjectStore.MergeEntries(project, first);
    AssertEqual(2, merge1.Added, "First merge should add 2 entries.");

    project.Entries[0].TranslatedText = "Başla";
    project.Entries[0].Status = TranslationStatus.Approved;

    var second = new[]
    {
        new TranslationEntry { Key = "ui.start", SourceFile = "a.json", SourceText = "Start" },
        new TranslationEntry { Key = "ui.quit", SourceFile = "a.json", SourceText = "Exit Game" },
        new TranslationEntry { Key = "ui.options", SourceFile = "a.json", SourceText = "Options" }
    };

    var merge2 = ProjectStore.MergeEntries(project, second);
    AssertEqual(1, merge2.Added, "Second merge should add 1.");
    AssertEqual(1, merge2.Updated, "Second merge should update 1.");
    AssertEqual(1, merge2.Unchanged, "Second merge should keep 1 unchanged.");
    AssertEqual(1, merge2.PreservedTranslations, "Approved translation should be preserved.");
    AssertEqual("Başla", project.Entries[0].TranslatedText, "Translation should remain Başla.");
    return Task.CompletedTask;
}

static Task TestExportXUnityDictionary()
{
    var temp = CreateTempDir();
    try
    {
        var project = new TranslationProject
        {
            Entries =
            [
                new TranslationEntry
                {
                    Id = "1",
                    SourceText = "New Game\nA=B",
                    TranslatedText = "Yeni Oyun\nİğüşöç",
                    Status = TranslationStatus.Approved
                },
                new TranslationEntry
                {
                    Id = "2",
                    SourceText = "Ignored",
                    TranslatedText = "Atla",
                    Status = TranslationStatus.Ignored
                }
            ]
        };

        var outPath = Path.Combine(temp, "dict.txt");
        var exported = ProjectStore.ExportXUnityDictionary(project, outPath);
        AssertEqual(1, exported, "Only 1 entry should be exported.");

        var text = File.ReadAllText(outPath, Encoding.UTF8);
        Assert(text.Contains(@"New Game\nA\=B=Yeni Oyun\nİğüşöç", StringComparison.Ordinal), $"Unexpected output: {text}");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestJsonExtractorRoundTrip()
{
    var temp = CreateTempDir();
    try
    {
        var file = Path.Combine(temp, "en.json");
        File.WriteAllText(file, """
            {
              "id": "main_menu",
              "url": "https://example.com",
              "menu": {
                "play": "Start Adventure",
                "items": ["Sword", "Shield"]
              }
            }
            """, Encoding.UTF8);

        var extractor = new JsonTextExtractor();
        var extracted = extractor.Extract(temp, file);
        AssertEqual(3, extracted.Count, "Should skip id and url, extract 3 strings.");

        var map = new Dictionary<string, string>
        {
            ["menu.play"] = "Maceraya Başla",
            ["menu.items[0]"] = "Kılıç",
            ["menu.items[1]"] = "Kalkan"
        };

        var applied = extractor.ApplyTranslations(file, map);
        AssertEqual(3, applied, "Should apply 3 translations.");

        var updated = File.ReadAllText(file, Encoding.UTF8);
        Assert(updated.Contains("Maceraya Başla", StringComparison.Ordinal), "Turkish text should be written unescaped.");
        Assert(updated.Contains("https://example.com", StringComparison.Ordinal), "Technical URL must stay intact.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestCsvExtractorRoundTrip()
{
    var temp = CreateTempDir();
    try
    {
        var file = Path.Combine(temp, "dialogue.csv");
        File.WriteAllText(file, "key,en\r\ngreet,\"Hello, \"\"Hero\"\"!\"\r\nbye,Goodbye\r\n", Encoding.UTF8);

        var extractor = new CsvTextExtractor();
        var extracted = extractor.Extract(temp, file);
        AssertEqual(2, extracted.Count, "Should skip key column and extract 2 rows.");
        AssertEqual("Hello, \"Hero\"!", extracted[0].SourceText, "Quoted CSV field parsed incorrectly.");

        var map = new Dictionary<string, string>
        {
            [extracted[0].Key] = "Merhaba, \"Kahraman\"!",
            [extracted[1].Key] = "Hoşça kal"
        };

        var applied = extractor.ApplyTranslations(file, map);
        AssertEqual(2, applied, "Should apply 2 CSV translations.");

        var updated = File.ReadAllText(file, Encoding.UTF8);
        Assert(updated.Contains("\"Merhaba, \"\"Kahraman\"\"!\"", StringComparison.Ordinal), $"Unexpected CSV output: {updated}");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestXmlResourceExtractorRoundTrip()
{
    var temp = CreateTempDir();
    try
    {
        var xmlPath = Path.Combine(temp, "master_language_data.xml");
        File.WriteAllText(xmlPath, """
            <?xml version="1.0" encoding="utf-8"?>
            <resource>
              <string name="Quit_Sign">Quit</string>
              <string name="Score_Fmt">Score: {0} &amp; Best</string>
            </resource>
            """, Encoding.UTF8);

        var extractor = new XmlResourceExtractor();
        Assert(extractor.IsSupportedResourceXml(xmlPath), "Should recognize <resource> XML.");

        var entries = extractor.Extract(temp, xmlPath);
        AssertEqual(2, entries.Count, "Should extract 2 XML strings.");
        AssertEqual("Score: {0} & Best", entries[1].SourceText, "XML entity should decode.");

        var map = new Dictionary<string, string>
        {
            ["Quit_Sign"] = "Çıkış",
            ["Score_Fmt"] = "Skor: {0} & En İyi"
        };

        AssertEqual(2, extractor.ApplyTranslations(xmlPath, map), "Should apply 2 XML translations.");
        var readBack = XmlResourceExtractor.ReadKeyValueMap(xmlPath);
        AssertEqual("Çıkış", readBack["Quit_Sign"], "Turkish string should round-trip.");
        AssertEqual("Skor: {0} & En İyi", readBack["Score_Fmt"], "Special chars & placeholders should round-trip.");

        var exportedPath = Path.Combine(temp, "turkish_out.xml");
        entries[0].TranslatedText = "Çıkış";
        entries[0].Status = TranslationStatus.Approved;
        AssertEqual(1, XmlResourceExtractor.WriteLanguageFile(exportedPath, entries), "Should export 1 translated XML row.");
        AssertEqual("Çıkış", XmlResourceExtractor.ReadKeyValueMap(exportedPath)["Quit_Sign"], "Exported XML should match.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestFilePipelineAndBackupRestore()
{
    var temp = CreateTempDir();
    try
    {
        var streaming = Path.Combine(temp, "Demo_Data", "StreamingAssets");
        Directory.CreateDirectory(streaming);
        Directory.CreateDirectory(Path.Combine(temp, "Demo_Data", "Managed"));
        File.WriteAllBytes(Path.Combine(temp, "Demo_Data", "Managed", "Assembly-CSharp.dll"), [1, 2, 3]);

        var jsonPath = Path.Combine(streaming, "ui.json");
        const string originalContent = "{\"play\": \"Play\"}";
        File.WriteAllText(jsonPath, originalContent, Encoding.UTF8);

        var project = new TranslationProject();
        var pipeline = new UnityFilePipeline();
        var extract = pipeline.ExtractIntoProject(project, temp);
        AssertEqual(1, extract.FilesScanned, "Should scan 1 JSON file.");
        AssertEqual(1, extract.EntriesExtracted, "Should extract 1 entry.");

        project.Entries[0].TranslatedText = "Oyna";
        project.Entries[0].Status = TranslationStatus.Approved;

        var apply = pipeline.ApplyProjectToGame(project, temp);
        AssertEqual(1, apply.FilesPatched, "Should patch 1 file.");
        Assert(File.ReadAllText(jsonPath, Encoding.UTF8).Contains("Oyna", StringComparison.Ordinal), "File should be patched.");
        Assert(File.Exists(jsonPath + ".bak"), "Side-by-side .bak backup must be created.");
        AssertEqual(originalContent, File.ReadAllText(jsonPath + ".bak", Encoding.UTF8), ".bak must store original content.");

        var restored = BackupManager.RestoreAll(temp);
        AssertEqual(1, restored, "Should restore 1 file.");
        AssertEqual(originalContent, File.ReadAllText(jsonPath, Encoding.UTF8), "Restored content must match original.");
        Assert(!File.Exists(jsonPath + ".bak"), ".bak file should be cleaned up after restore.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestUnityScannerMonoAndIl2Cpp()
{
    var monoTemp = CreateTempDir();
    var il2CppTemp = CreateTempDir();
    try
    {
        // Mono mock game
        Directory.CreateDirectory(Path.Combine(monoTemp, "MonoGame_Data", "Managed"));
        Directory.CreateDirectory(Path.Combine(monoTemp, "MonoGame_Data", "StreamingAssets"));
        Directory.CreateDirectory(Path.Combine(monoTemp, "BepInEx", "core"));
        Directory.CreateDirectory(Path.Combine(monoTemp, "BepInEx", "plugins", "XUnity.AutoTranslator"));
        File.WriteAllBytes(Path.Combine(monoTemp, "MonoGame_Data", "Managed", "Assembly-CSharp.dll"), [0]);
        File.WriteAllBytes(Path.Combine(monoTemp, "BepInEx", "core", "BepInEx.Core.dll"), [0]);
        File.WriteAllBytes(Path.Combine(monoTemp, "BepInEx", "plugins", "XUnity.AutoTranslator", "XUnity.AutoTranslator.Plugin.Core.dll"), [0]);
        File.WriteAllBytes(Path.Combine(monoTemp, "MonoGame_Data", "globalgamemanagers"), Encoding.ASCII.GetBytes("\0\0\0\02021.3.16f1\0\0"));
        File.WriteAllText(Path.Combine(monoTemp, "MonoGame_Data", "StreamingAssets", "strings.json"), "{\"ok\":\"OK\"}");

        // IL2CPP mock game
        Directory.CreateDirectory(Path.Combine(il2CppTemp, "CppGame_Data", "il2cpp_data", "Metadata"));
        File.WriteAllBytes(Path.Combine(il2CppTemp, "GameAssembly.dll"), [0]);
        File.WriteAllBytes(Path.Combine(il2CppTemp, "CppGame_Data", "il2cpp_data", "Metadata", "global-metadata.dat"), [0]);
        File.WriteAllBytes(Path.Combine(il2CppTemp, "CppGame_Data", "globalgamemanagers"), Encoding.ASCII.GetBytes("2022.3.40f1\0"));

        var scanner = new UnityGameScanner();
        var monoInfo = scanner.Scan(monoTemp);
        AssertEqual(GameEngineType.Unity, monoInfo.EngineType, "Should detect Unity.");
        AssertEqual(UnityBackend.Mono, monoInfo.UnityBackend, "Should detect Mono.");
        AssertEqual("2021.3.16f1", monoInfo.EngineVersion, "Should detect 2021.3.16f1.");
        Assert(monoInfo.HasBepInEx && monoInfo.HasXUnityAutoTranslator, "Should detect BepInEx and XUnity.");

        var ini = BepInExConfigBuilder.BuildXUnityConfigIni(monoInfo);
        Assert(ini.Contains("FallbackFontTextMeshPro=arialuni_sdf_u2021", StringComparison.Ordinal), "INI should select u2021 fallback font.");

        var il2CppInfo = scanner.Scan(il2CppTemp);
        AssertEqual(UnityBackend.Il2Cpp, il2CppInfo.UnityBackend, "Should detect IL2CPP.");
        AssertEqual("2022.3.40f1", il2CppInfo.EngineVersion, "Should detect 2022.3.40f1.");
    }
    finally
    {
        Directory.Delete(monoTemp, recursive: true);
        Directory.Delete(il2CppTemp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestPeArchitectureReader()
{
    var temp = CreateTempDir();
    try
    {
        var x64Exe = Path.Combine(temp, "x64.exe");
        var x86Exe = Path.Combine(temp, "x86.exe");

        File.WriteAllBytes(x64Exe, BuildMinimalPe(0x8664));
        File.WriteAllBytes(x86Exe, BuildMinimalPe(0x014C));

        AssertEqual(CpuArchitecture.X64, PeArchitectureReader.Read(x64Exe), "Should read X64.");
        AssertEqual(CpuArchitecture.X86, PeArchitectureReader.Read(x86Exe), "Should read X86.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static byte[] BuildMinimalPe(ushort machine)
{
    var bytes = new byte[0x80];
    bytes[0] = (byte)'M';
    bytes[1] = (byte)'Z';
    BitConverter.GetBytes(0x40).CopyTo(bytes, 0x3C);
    bytes[0x40] = (byte)'P';
    bytes[0x41] = (byte)'E';
    BitConverter.GetBytes(machine).CopyTo(bytes, 0x44);
    return bytes;
}

static Task TestTmpFontBundleMatcher()
{
    AssertEqual("arialuni_sdf_u2019", TmpFontBundleMatcher.Match("2019.4.40f1").BundleName, "2019 match failed.");
    AssertEqual("arialuni_sdf_u2021", TmpFontBundleMatcher.Match("2021.3.10f1").BundleName, "2021 match failed.");
    AssertEqual("arialuni_sdf_u2022", TmpFontBundleMatcher.Match("2022.3.5f1").BundleName, "2022 match failed.");
    AssertEqual("arialuni_sdf_u6000", TmpFontBundleMatcher.Match("6000.0.23f1").BundleName, "Unity 6 match failed.");
    return Task.CompletedTask;
}

static async Task TestTranslationPipeline()
{
    var project = new TranslationProject
    {
        Entries =
        [
            new TranslationEntry { Id = "1", SourceText = "Press {0} to open <b>Inventory</b>", Status = TranslationStatus.Untranslated }
        ]
    };

    var pipeline = new TranslationPipeline(new NoOpProvider("[TR] "));
    var result = await pipeline.TranslatePendingAsync(project);

    AssertEqual(1, result.TranslatedCount, "Should translate 1 entry.");
    AssertEqual(0, result.WarningCount, "No placeholder warnings expected.");
    AssertEqual("[TR] Press {0} to open <b>Inventory</b>", project.Entries[0].TranslatedText, "Tokens should be restored verbatim.");
    AssertEqual(TranslationStatus.MachineTranslated, project.Entries[0].Status, "Status should be MachineTranslated.");
}

static Task TestRuntimeDictionary()
{
    var temp = CreateTempDir();
    try
    {
        var dictPath = Path.Combine(temp, "dictionary.tr.txt");
        var missingPath = Path.Combine(temp, "missing_strings.txt");
        File.WriteAllText(dictPath, "Play Game=Oyuna Başla\nA\\=B\\nC=D\\=E\\nF\n", new UTF8Encoding(false));

        var dict = new RuntimeDictionary();
        AssertEqual(2, dict.LoadFromAutoTranslatorTxt(dictPath), "Should load 2 entries.");
        Assert(dict.TryTranslate("  Play Game  ", out var hit), "Should match trimmed text.");
        AssertEqual("  Oyuna Başla  ", hit, "Should preserve outer whitespace.");
        Assert(dict.TryTranslate("A=B\nC", out var escapedHit), "Should match escaped = and newline.");
        AssertEqual("D=E\nF", escapedHit, "Should unescape target.");
        Assert(dict.TryGetOriginal("  Oyuna Başla  ", out var origHit), "Reverse lookup should restore original.");
        AssertEqual("  Play Game  ", origHit, "Reverse lookup should preserve whitespace.");

        // Prevent loops: already-translated output must NOT be recorded as missing.
        Assert(!dict.RecordMissing(missingPath, "Oyuna Başla"), "Translated output must not be recorded.");
        Assert(dict.RecordMissing(missingPath, "Open Warehouse"), "New English text should be recorded.");
        Assert(!dict.RecordMissing(missingPath, "Open Warehouse"), "Duplicate missing text should be ignored.");

        var missingLines = File.ReadAllLines(missingPath, Encoding.UTF8);
        AssertEqual(1, missingLines.Length, "Only 1 missing line should be written.");
        AssertEqual("Open Warehouse", missingLines[0], "Recorded line mismatch.");

        // Hot-reload verification.
        Thread.Sleep(20);
        File.AppendAllText(dictPath, "Open Warehouse=Depoyu Aç\n", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(dictPath, DateTime.UtcNow.AddSeconds(2));
        Assert(dict.ReloadIfChanged(), "Should detect file update and reload.");
        Assert(dict.TryTranslate("Open Warehouse", out var reloadedHit), "Reloaded entry should translate.");
        AssertEqual("Depoyu Aç", reloadedHit, "Reloaded translation mismatch.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestRuntimeTextFilter()
{
    Assert(RuntimeTextFilter.ShouldCollect("Start Shift"), "Normal UI text should be collected.");
    Assert(!RuntimeTextFilter.ShouldCollect("$12.50"), "Prices should be skipped.");
    Assert(!RuntimeTextFilter.ShouldCollect("14:35"), "Timers should be skipped.");
    Assert(!RuntimeTextFilter.ShouldCollect("v1.0.4"), "Version strings should be skipped.");
    Assert(!RuntimeTextFilter.ShouldCollect("x12"), "Stack counts should be skipped.");
    Assert(!RuntimeTextFilter.ShouldCollect("https://example.com"), "URLs should be skipped.");
    Assert(!RuntimeTextFilter.ShouldCollect("Ayarları Aç"), "Already Turkish text should be skipped.");
    Assert(!RuntimeTextFilter.ShouldCollect("10:30 AM"), "Clock timestamps should be skipped.");
    Assert(!RuntimeTextFilter.ShouldCollect("05:00 PM"), "Clock timestamps should be skipped.");
    Assert(!RuntimeTextFilter.ShouldCollect("← 200m"), "Distance counters should be skipped.");
    Assert(!RuntimeTextFilter.ShouldCollect("60 fps"), "FPS counters should be skipped.");
    return Task.CompletedTask;
}

static Task TestAppInfoAndIl2CppGuide()
{
    var temp = CreateTempDir();
    try
    {
        Directory.CreateDirectory(Path.Combine(temp, "Game_Data", "il2cpp_data", "Metadata"));
        File.WriteAllBytes(Path.Combine(temp, "GameAssembly.dll"), [0]);
        File.WriteAllBytes(Path.Combine(temp, "Game_Data", "il2cpp_data", "Metadata", "global-metadata.dat"), [0]);
        File.WriteAllBytes(Path.Combine(temp, "Game_Data", "globalgamemanagers"), Encoding.ASCII.GetBytes("6000.3.24f1\0"));
        File.WriteAllText(Path.Combine(temp, "Game_Data", "app.info"), "Playstrom\nShipping Store Simulator 2037\n");

        var scanner = new UnityGameScanner();
        var info = scanner.Scan(temp);
        AssertEqual("Shipping Store Simulator 2037", info.GameName, "Should read real game name from app.info.");

        var guide = BepInExConfigBuilder.BuildInstallGuideMarkdown(info);
        Assert(guide.Contains("BepInEx 6.0.0-be (IL2CPP)", StringComparison.Ordinal), "Guide should recommend BepInEx 6 IL2CPP.");
        Assert(guide.Contains("Unity 6 Notu", StringComparison.Ordinal), "Guide should include Unity 6 warning.");
        Assert(guide.Contains("arialuni_sdf_u6000", StringComparison.Ordinal), "Guide should recommend u6000 font bundle.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestMultiEngineParsers()
{
    AssertEqual("eng_Latn", NllbApiProvider.ResolveSourceCode("auto", "Hello world", true), "Auto English NLLB code failed.");
    AssertEqual("rus_Cyrl", NllbApiProvider.ResolveSourceCode("auto", "Продолжить", true), "Auto Russian NLLB code failed.");
    AssertEqual("rus_Cyrl", RuntimeTranslator.ToNllbCode("en", "Новая игра", "eng_Latn"), "Cyrillic override to rus_Cyrl failed.");
    AssertEqual("tur_Latn", RuntimeTranslator.ToNllbCode("tr", "tr", "tur_Latn"), "Turkish NLLB code failed.");

    AssertEqual("Merhaba dünya", NllbApiProvider.ParseResponse("{\"result\":\"Merhaba dünya\"}"), "NLLB core JSON parse failed.");
    AssertEqual("Devam Et", RuntimeTranslator.ParseNllbResponse("{\"translated_text\":\"Devam Et\"}"), "NLLB runtime JSON parse failed.");
    AssertEqual("Yeni Oyun", RuntimeTranslator.ParseNllbResponse("\"Yeni Oyun\""), "NLLB plain response parse failed.");

    const string googleSample = "[[[\"Merhaba \",\"Hello \",null,null,10],[\"dünya\",\"world\",null,null,10]],null,\"en\"]";
    AssertEqual("Merhaba dünya", RuntimeTranslator.ParseGoogleFreeResponse(googleSample), "Google Free multi-segment parse failed.");

    const string deepLSample = "{\"translations\":[{\"detected_source_language\":\"EN\",\"text\":\"Çıkış Yap\"}]}";
    AssertEqual("Çıkış Yap", RuntimeTranslator.ParseDeepLResponse(deepLSample), "DeepL parse failed.");

    const string openAiSample = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"Ayarları Aç\"}}]}";
    AssertEqual("Ayarları Aç", RuntimeTranslator.ParseOpenAiResponse(openAiSample), "OpenAI parse failed.");

    var tokens = new List<string>();
    var masked = RuntimeTranslator.Mask("Movement:<br><b>{0}</b>", tokens);
    AssertEqual(4, tokens.Count, "Expected 4 tokens.");
    AssertEqual("Hareket:<br><b>{0}</b>", RuntimeTranslator.Restore(masked.Replace("Movement", "Hareket").Replace("[[P0]]", "[[ P0 ]]"), tokens), "Restore with spaced brackets failed.");
    return Task.CompletedTask;
}

static Task TestRuntimeSettingsRoundTrip()
{
    var temp = CreateTempDir();
    try
    {
        var path = Path.Combine(temp, "runtime_settings.ini");
        var original = new RuntimeSettings
        {
            Engine = RuntimeEngineKind.NllbLocal,
            SourceLanguage = "auto",
            TargetLanguage = "tr",
            AutoTranslate = true,
            CollectMissing = false,
            NllbEndpoint = "http://127.0.0.1:7860/api/v4/translator",
            OpenAiModel = "qwen2.5:14b"
        };

        original.Save(path);
        var loaded = RuntimeSettings.Load(path);
        AssertEqual(RuntimeEngineKind.NllbLocal, loaded.Engine, "Engine mismatch.");
        AssertEqual("auto", loaded.SourceLanguage, "SourceLanguage mismatch.");
        AssertEqual("tr", loaded.TargetLanguage, "TargetLanguage mismatch.");
        Assert(!loaded.CollectMissing, "CollectMissing mismatch.");
        AssertEqual("qwen2.5:14b", loaded.OpenAiModel, "OpenAiModel mismatch.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestModProfileResolver()
{
    var (_, index) = ModProfileCatalog.Load(ModProfileCatalog.FindDefaultProfilesDirectory());

    // 1. Unity 6 IL2CPP X64 -> unity-il2cpp-u6000-x64
    var u6 = new GameInfo
    {
        GameName = "Shipping Store Simulator 2037",
        EngineType = GameEngineType.Unity,
        EngineVersion = "6000.3.24f1",
        UnityBackend = UnityBackend.Il2Cpp,
        Architecture = CpuArchitecture.X64
    };
    var r1 = ModProfileResolver.Resolve(u6, index.Profiles);
    AssertEqual("unity-il2cpp-u6000-x64", r1.Primary?.Id, "Expected Unity 6 IL2CPP profile.");

    // 2. Unity 2022 IL2CPP X64 -> unity-il2cpp-u2022-x64
    var u22 = new GameInfo
    {
        GameName = "Power Network Tycoon",
        EngineType = GameEngineType.Unity,
        EngineVersion = "2022.3.62f3",
        UnityBackend = UnityBackend.Il2Cpp,
        Architecture = CpuArchitecture.X64
    };
    var r2 = ModProfileResolver.Resolve(u22, index.Profiles);
    AssertEqual("unity-il2cpp-u2022-x64", r2.Primary?.Id, "Expected Unity 2022 IL2CPP profile.");

    // 3. Mono + XML -> static XML primary, Mono runtime alt
    var monoXml = new GameInfo
    {
        GameName = "FortressCraftPhoenix",
        EngineType = GameEngineType.Unity,
        EngineVersion = "6000.2.7f2",
        UnityBackend = UnityBackend.Mono,
        Architecture = CpuArchitecture.X64,
        TextFileCandidates = ["Default/Lang/master_language_data.xml"]
    };
    var r3 = ModProfileResolver.Resolve(monoXml, index.Profiles);
    AssertEqual("unity-file-xml", r3.Primary?.Id, "Expected static XML profile first.");
    Assert(r3.Alternatives.Any(a => a.Id == "unity-mono-bep5-x64"), "Expected Mono runtime profile as alternative.");

    // 4. Anti-cheat blocks runtime mod
    var antiCheatGame = new GameInfo
    {
        GameName = "OnlineGame",
        EngineType = GameEngineType.Unity,
        EngineVersion = "6000.1.0f1",
        UnityBackend = UnityBackend.Il2Cpp,
        Architecture = CpuArchitecture.X64,
        HasAntiCheat = true,
        AntiCheatNames = ["EasyAntiCheat"]
    };
    var r4 = ModProfileResolver.Resolve(antiCheatGame, index.Profiles);
    Assert(r4.BlockedByAntiCheat, "Anti-cheat flag should be set.");
    Assert(r4.Primary is null, "Runtime mod profile must not be selected when anti-cheat is present.");

    // 5. Game-specific override wins priority
    var withOverride = index.Profiles.Append(new ModProfile
    {
        Id = "override-shipping",
        Mode = ModProfileMode.RuntimeMod,
        Status = ModProfileStatus.Ready,
        Priority = 100,
        Match = new ModProfileMatchRules { EngineType = GameEngineType.Unity, GameNameContains = "Shipping Store" }
    });
    var r5 = ModProfileResolver.Resolve(u6, withOverride);
    AssertEqual("override-shipping", r5.Primary?.Id, "Game-specific override should win.");
    return Task.CompletedTask;
}

static Task TestModInstallerLifecycle()
{
    var temp = CreateTempDir();
    try
    {
        var profilesRoot = Path.Combine(temp, "profiles");
        var payloadDir = Path.Combine(profilesRoot, "demo", "payload", "BepInEx", "plugins", "MonRaido");
        var payloadCfg = Path.Combine(profilesRoot, "demo", "payload", "BepInEx", "config", "MonRaido");
        Directory.CreateDirectory(payloadDir);
        Directory.CreateDirectory(payloadCfg);
        File.WriteAllText(Path.Combine(payloadDir, "Plugin.dll"), "NEW-DLL");
        File.WriteAllText(Path.Combine(payloadCfg, "dictionary.tr.txt"), "Play=Oyna");

        var gameDir = Path.Combine(temp, "game");
        var existingPluginDir = Path.Combine(gameDir, "BepInEx", "plugins", "MonRaido");
        Directory.CreateDirectory(existingPluginDir);
        File.WriteAllText(Path.Combine(existingPluginDir, "Plugin.dll"), "OLD-DLL");

        var profile = new ModProfile
        {
            Id = "demo",
            Mode = ModProfileMode.RuntimeMod,
            Status = ModProfileStatus.Ready,
            PayloadFolder = "demo/payload"
        };

        var install1 = ModInstaller.Install(gameDir, profilesRoot, profile);
        AssertEqual(2, install1.FilesCopied, "Should copy 2 files.");
        AssertEqual(1, install1.FilesBackedUp, "Should back up overwritten Plugin.dll.");
        AssertEqual("NEW-DLL", File.ReadAllText(Path.Combine(existingPluginDir, "Plugin.dll")), "Plugin should be updated.");

        // Simulate user editing dictionary, then re-installing upgrade.
        var dictPath = Path.Combine(gameDir, "BepInEx", "config", "MonRaido", "dictionary.tr.txt");
        File.WriteAllText(dictPath, "Play=Oyna\nSave=Kaydet");
        var install2 = ModInstaller.Install(gameDir, profilesRoot, profile, preserveExistingConfig: true);
        AssertEqual(1, install2.FilesCopied, "Only Plugin.dll should be overwritten; user dictionary preserved.");
        Assert(File.ReadAllText(dictPath).Contains("Save=Kaydet", StringComparison.Ordinal), "User dictionary must stay intact.");

        var uninstall = ModInstaller.Uninstall(gameDir);
        AssertEqual("demo", uninstall.ProfileId, "Manifest profile ID mismatch.");
        AssertEqual(3, uninstall.FilesRemoved, "Should remove 3 installed files (including BepInEx.cfg).");
        AssertEqual(1, uninstall.FilesRestored, "Should restore original Plugin.dll.");
        AssertEqual("OLD-DLL", File.ReadAllText(Path.Combine(existingPluginDir, "Plugin.dll")), "Restored Plugin.dll content mismatch.");
        Assert(!File.Exists(dictPath), "Dictionary created by installer should be removed.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestBepInExCacheManager()
{
    var temp = CreateTempDir();
    try
    {
        var cacheDir = BepInExCacheManager.EnsureCacheDirectory(temp);
        Assert(Directory.Exists(cacheDir), "Cache directory should be created.");
        Assert(File.Exists(Path.Combine(cacheDir, "BENI_OKU.txt")), "BENI_OKU.txt should be created.");

        var il2CppZip = Path.Combine(cacheDir, "BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.794.zip");
        using (var zip = ZipFile.Open(il2CppZip, ZipArchiveMode.Create))
        {
            // Wrap inside a single top-level folder to test wrapper stripping.
            AddZipTextEntry(zip, "pkg/winhttp.dll", "WINHTTP-NEW");
            AddZipTextEntry(zip, "pkg/BepInEx/core/BepInEx.Core.dll", "CORE");
        }

        var monoZip = Path.Combine(cacheDir, "BepInEx_win_x64_5.4.23.zip");
        using (var zip = ZipFile.Open(monoZip, ZipArchiveMode.Create))
        {
            AddZipTextEntry(zip, "winhttp.dll", "MONO-WINHTTP");
            AddZipTextEntry(zip, "BepInEx/core/BepInEx.dll", "MONO-CORE");
        }

        var il2CppGame = new GameInfo { EngineType = GameEngineType.Unity, UnityBackend = UnityBackend.Il2Cpp, Architecture = CpuArchitecture.X64 };
        var monoGame = new GameInfo { EngineType = GameEngineType.Unity, UnityBackend = UnityBackend.Mono, Architecture = CpuArchitecture.X64 };

        var bestIl2Cpp = BepInExCacheManager.FindBestArchive(il2CppGame, cacheDir);
        var bestMono = BepInExCacheManager.FindBestArchive(monoGame, cacheDir);
        AssertEqual("BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.794.zip", bestIl2Cpp?.FileName, "Should select IL2CPP x64 zip.");
        AssertEqual("BepInEx_win_x64_5.4.23.zip", bestMono?.FileName, "Should select Mono x64 zip.");

        var gameDir = Path.Combine(temp, "MyGame");
        Directory.CreateDirectory(gameDir);
        File.WriteAllText(Path.Combine(gameDir, "winhttp.dll"), "ORIG-WINHTTP");

        var install = BepInExCacheManager.InstallFromArchive(gameDir, il2CppZip);
        AssertEqual(2, install.FilesExtracted, "Should extract 2 files.");
        AssertEqual(1, install.FilesBackedUp, "Should back up pre-existing winhttp.dll.");
        Assert(File.Exists(Path.Combine(gameDir, "BepInEx", "core", "BepInEx.Core.dll")), "Wrapper folder should be stripped.");
        AssertEqual("WINHTTP-NEW", File.ReadAllText(Path.Combine(gameDir, "winhttp.dll")), "winhttp.dll should be replaced.");

        var uninstall = BepInExCacheManager.Uninstall(gameDir);
        AssertEqual(3, uninstall.FilesRemoved, "Should remove 3 extracted files (including BepInEx.cfg).");
        AssertEqual(1, uninstall.FilesRestored, "Should restore original winhttp.dll.");
        AssertEqual("ORIG-WINHTTP", File.ReadAllText(Path.Combine(gameDir, "winhttp.dll")), "Original winhttp.dll should be restored.");
        Assert(!Directory.Exists(Path.Combine(gameDir, "BepInEx")), "Empty BepInEx folder should be removed.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static void AddZipTextEntry(ZipArchive zip, string entryName, string content)
{
    var entry = zip.CreateEntry(entryName);
    using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
    writer.Write(content);
}

static Task TestAddressablesCatalogPatcher()
{
    const string asm = "Unity.ResourceManager";
    const string typeName = "UnityEngine.ResourceManagement.ResourceProviders.AssetBundleRequestOptions";
    const string json = "{\"m_Crc\":1581878815,\"m_BundleSize\":7574}";
    var jsonBytes = Encoding.Unicode.GetBytes(json);

    using var ms = new MemoryStream();
    ms.WriteByte(7);
    ms.WriteByte((byte)asm.Length);
    ms.Write(Encoding.UTF8.GetBytes(asm));
    ms.WriteByte((byte)typeName.Length);
    ms.Write(Encoding.UTF8.GetBytes(typeName));
    ms.Write(BitConverter.GetBytes(jsonBytes.Length));
    ms.Write(jsonBytes);

    var raw = ms.ToArray();
    var originalLen = raw.Length;
    var zeroed = AddressablesCatalogPatcher.ZeroCrcsInExtraData(raw);

    AssertEqual(1, zeroed, "Expected 1 CRC entry to be zeroed.");
    AssertEqual(originalLen, raw.Length, "Byte length must stay identical.");

    var updatedJsonBytes = raw[^jsonBytes.Length..];
    var updatedJson = Encoding.Unicode.GetString(updatedJsonBytes);
    Assert(updatedJson.Contains("\"m_Crc\":         0", StringComparison.Ordinal), $"Unexpected JSON: {updatedJson}");
    AssertEqual(json.Length, updatedJson.Length, "JSON length must stay identical.");

    // Second pass must be idempotent.
    AssertEqual(0, AddressablesCatalogPatcher.ZeroCrcsInExtraData(raw), "Second pass should change 0 entries.");
    return Task.CompletedTask;
}

static Task TestGlossaryAndQuality()
{
    var project = new TranslationProject
    {
        Entries =
        [
            new TranslationEntry { Id = "1", Key = "k1", SourceText = "SAVE GAME", TranslatedText = "Oyunu kurtarın.", Status = TranslationStatus.MachineTranslated },
            new TranslationEntry { Id = "2", Key = "k2", SourceText = "Score: {0}", TranslatedText = "Skor: [[P0]]", Status = TranslationStatus.MachineTranslated },
            new TranslationEntry { Id = "3", Key = "k3", SourceText = "Settings", TranslatedText = "Settings", Status = TranslationStatus.MachineTranslated }
        ]
    };

    var updated = DefaultGameGlossary.ApplyExactMatches(project);
    AssertEqual(2, updated, "Should upgrade SAVE GAME and Settings from glossary.");
    AssertEqual("OYUNU KAYDET", project.Entries[0].TranslatedText, "Uppercase Turkish preservation failed.");
    AssertEqual("Ayarlar", project.Entries[2].TranslatedText, "Settings should become Ayarlar.");
    AssertEqual(TranslationStatus.Approved, project.Entries[0].Status, "Glossary match should be marked Approved.");

    var report = TranslationQualityChecker.Audit(project, markIssuesAsNeedsReview: true);
    AssertEqual(1, report.IssueCount, "Only the broken placeholder row should fail audit.");
    AssertEqual(TranslationStatus.NeedsReview, project.Entries[1].Status, "Broken row should be marked NeedsReview.");
    return Task.CompletedTask;
}

static Task TestPatchPackageExporter()
{
    var temp = CreateTempDir();
    try
    {
        var bundleFile = Path.Combine(temp, "en.bundle");
        var settingsFile = Path.Combine(temp, "runtime_settings.ini");
        var bakFile = Path.Combine(temp, "en.bundle.bak");
        var zipPath = Path.Combine(temp, "Demo_TR_Yama.zip");

        File.WriteAllText(bundleFile, "BUNDLE");
        File.WriteAllText(settingsFile, "ApiKey=SECRET");
        File.WriteAllText(bakFile, "BAK");

        var project = new TranslationProject
        {
            ProjectName = "DemoGame",
            Entries =
            [
                new TranslationEntry { Id = "1", SourceText = "Play", TranslatedText = "Oyna", Status = TranslationStatus.Approved }
            ]
        };

        var result = PatchPackageExporter.ExportZip(project, zipPath,
        [
            (bundleFile, "Demo_Data/StreamingAssets/aa/en.bundle"),
            (settingsFile, "BepInEx/config/MonRaido/runtime_settings.ini"),
            (bakFile, "Demo_Data/StreamingAssets/aa/en.bundle.bak")
        ]);

        AssertEqual(1, result.FilesIncluded, "Secrets and .bak files must be excluded.");
        using var zip = ZipFile.OpenRead(zipPath);
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Assert(names.Contains("yama-bilgisi.json"), "Metadata JSON missing.");
        Assert(names.Contains("KURULUM.md"), "KURULUM.md missing.");
        Assert(names.Contains("kaldir.bat"), "kaldir.bat missing.");
        Assert(names.Contains("dosyalari_oyuna_at/Demo_Data/StreamingAssets/aa/en.bundle"), "Patched bundle missing.");
        Assert(!names.Any(n => n.Contains("runtime_settings.ini")), "Secrets must never be shared.");
        Assert(!names.Any(n => n.EndsWith(".bak")), ".bak must never be shared.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestLocresCodecRoundTrip()
{
    var sample = new LocresFile
    {
        Version = LocresVersion.OptimizedCityHash64,
        Namespaces =
        [
            new LocresNamespace
            {
                Name = "UI",
                NameHash = 0x12345678,
                Entries =
                [
                    new LocresEntry { Key = "Play", KeyHash = 0xAABBCCDD, SourceStringHash = 0x11111111, Value = "Oyna" },
                    new LocresEntry { Key = "Exit", KeyHash = 0x22334455, SourceStringHash = 0x22222222, Value = "Çıkış Yap — ğüşıİöç" }
                ]
            }
        ]
    };

    var bytes = LocresCodec.Write(sample);
    var readBack = LocresCodec.Read(bytes);
    AssertEqual(LocresVersion.OptimizedCityHash64, readBack.Version, "Version must match.");
    AssertEqual(1, readBack.Namespaces.Count, "Namespace count mismatch.");
    AssertEqual(0x12345678u, readBack.Namespaces[0].NameHash, "Namespace hash must survive round-trip.");
    AssertEqual(0xAABBCCDDu, readBack.Namespaces[0].Entries[0].KeyHash, "Key hash must survive round-trip.");
    AssertEqual("Çıkış Yap — ğüşıİöç", readBack.Namespaces[0].Entries[1].Value, "Turkish UTF-16LE string mismatch.");

    // Also test v0 Legacy format
    sample.Version = LocresVersion.Legacy;
    var legacyRead = LocresCodec.Read(LocresCodec.Write(sample));
    AssertEqual(LocresVersion.Legacy, legacyRead.Version, "Legacy version mismatch.");
    AssertEqual("Çıkış Yap — ğüşıİöç", legacyRead.Namespaces[0].Entries[1].Value, "Legacy Turkish string mismatch.");
    return Task.CompletedTask;
}

static Task TestUnrealPakWriter()
{
    var temp = CreateTempDir();
    try
    {
        var pakPath = Path.Combine(temp, "zzz_MonRaido_TR_P.pak");
        var payload = Encoding.UTF8.GetBytes("TEST-LOCRES-PAYLOAD");
        UnrealPakWriter.WritePak(pakPath, new Dictionary<string, byte[]>
        {
            ["Demo/Content/Localization/Game/en/Game.locres"] = payload
        });

        var allBytes = File.ReadAllBytes(pakPath);
        Assert(allBytes.Length > 44, "Pak file too small.");
        var footerPos = allBytes.Length - 44;
        var magic = BitConverter.ToUInt32(allBytes, footerPos);
        var version = BitConverter.ToUInt32(allBytes, footerPos + 4);
        AssertEqual(UnrealPakWriter.PakMagic, magic, "Pak magic mismatch.");
        AssertEqual(UnrealPakWriter.PakVersion, version, "Pak version mismatch.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestUnrealTargetCultureRewrite()
{
    const string src = "CashCleanerSimulator/Content/Localization/Game/en/Game.locres";
    AssertEqual("CashCleanerSimulator/Content/Localization/Game", UnrealLocresPipeline.ExtractLocalizationTarget(src), "Target mismatch.");
    AssertEqual("en", UnrealLocresPipeline.ExtractCultureFromLocresPath(src), "Culture mismatch.");
    AssertEqual(src, UnrealLocresPipeline.RewriteLocresCulture(src, null), "Null culture should keep original.");
    AssertEqual(
        "CashCleanerSimulator/Content/Localization/Game/de/Game.locres",
        UnrealLocresPipeline.RewriteLocresCulture(src, "de"),
        "Culture rewrite mismatch.");
    AssertEqual(
        "MyGame/Content/Localization/UI/zh-Hans/UI.locres",
        UnrealLocresPipeline.RewriteLocresCulture("MyGame/Content/Localization/UI/en-US/UI.locres", "zh-Hans"),
        "Hyphenated culture rewrite mismatch.");

    var threw = false;
    try
    {
        UnrealLocresPipeline.RewriteLocresCulture(src, "../evil");
    }
    catch (ArgumentException)
    {
        threw = true;
    }

    Assert(threw, "Invalid culture with path traversal must throw.");
    return Task.CompletedTask;
}

static Task TestManualAiBatchHelper()
{
    var entries = new[]
    {
        new TranslationEntry { Key = "k1", SourceFile = "a.locres", SourceText = "Hello {0}\nSecond line" },
        new TranslationEntry { Key = "k2", SourceFile = "a.locres", SourceText = "Start Game" },
        new TranslationEntry { Key = "k3", SourceFile = "a.locres", SourceText = "Settings" },
        new TranslationEntry { Key = "k4", SourceFile = "a.locres", SourceText = "Quit Game" }
    };

    var opts = new ManualAiBatchOptions
    {
        MaxCharacters = 200,
        Separator = "|||",
        IncludeNumbers = true,
        IncludePromptHeader = false,
        EscapeNewlines = true
    };

    var chunks = ManualAiBatchHelper.BuildChunks(entries, opts);
    AssertEqual(1, chunks.Count, "Expected single chunk under 200 chars.");
    Assert(chunks[0].FormattedText.Contains("|||", StringComparison.Ordinal), "Custom separator missing.");
    Assert(chunks[0].FormattedText.Contains("\\nSecond line", StringComparison.Ordinal), "Newline should be escaped.");

    // Strict check: missing #3 must be rejected with zero partial overwrites!
    const string missingOne = """
        ```
        [1] Merhaba {0}\nİkinci satır
        |||
        [2] Oyunu Başlat
        |||
        [4] Oyundan Çık
        ```
        """;
    var missingRes = ManualAiBatchHelper.ParseAndApply(chunks[0], missingOne, opts, TranslationStatus.Approved);
    Assert(!missingRes.Succeeded, "Missing item must be rejected strictly.");
    AssertEqual(0, missingRes.AppliedCount, "Nothing should be overwritten on missing item.");
    AssertEqual(3, missingRes.ParsedCount, "Parsed count should be 3.");
    AssertEqual(1, missingRes.MissingNumbers.Count, "Missing number 3 should be reported.");
    AssertEqual(3, missingRes.MissingNumbers[0], "Expected missing #3.");
    Assert(entries[0].TranslatedText is null, "Entry 1 must stay untouched on rejected import.");

    // Exact match with code fence + escaped newline succeeds cleanly.
    const string exactMatch = """
        ```
        [1] Merhaba {0}\nİkinci satır
        |||
        [2] Oyunu Başlat
        |||
        [3] Ayarlar
        |||
        [4] Oyundan Çık
        ```
        """;
    var res = ManualAiBatchHelper.ParseAndApply(chunks[0], exactMatch, opts, TranslationStatus.Approved);
    Assert(res.Succeeded, "Exact numbered import should succeed.");
    AssertEqual(4, res.AppliedCount, "Should apply all 4 numbered rows.");
    AssertEqual(0, res.MissingNumbers.Count, "No missing numbers expected.");
    AssertEqual("Merhaba {0}\nİkinci satır", entries[0].TranslatedText, "Unescaped multiline mismatch.");
    AssertEqual("Oyunu Başlat", entries[1].TranslatedText, "Entry 2 mismatch.");
    AssertEqual("Ayarlar", entries[2].TranslatedText, "Entry 3 mismatch.");
    AssertEqual("Oyundan Çık", entries[3].TranslatedText, "Entry 4 mismatch.");
    AssertEqual(TranslationStatus.Approved, entries[0].Status, "Status mismatch.");

    // Duplicate number with same segment count must also be rejected strictly!
    const string dupNum = "[1] A ||| [2] B ||| [2] C ||| [4] D";
    var dupRes = ManualAiBatchHelper.ParseAndApply(chunks[0], dupNum, opts, TranslationStatus.Approved);
    Assert(!dupRes.Succeeded, "Duplicate number must be rejected strictly.");
    AssertEqual(0, dupRes.AppliedCount, "Nothing should be overwritten on duplicate number.");

    // Positional mismatch must fail safely without overwriting.
    var posOpts = new ManualAiBatchOptions { MaxCharacters = 500, Separator = "---", IncludeNumbers = false, IncludePromptHeader = false };
    var posChunks = ManualAiBatchHelper.BuildChunks(entries, posOpts);
    var badRes = ManualAiBatchHelper.ParseAndApply(posChunks[0], "A\n---\nB", posOpts);
    Assert(!badRes.Succeeded, "Count mismatch must fail safely.");
    AssertEqual(0, badRes.AppliedCount, "Nothing should be overwritten on count mismatch.");

    return Task.CompletedTask;
}

static Task TestGitHubUpdateService()
{
    AssertEqual(new Version(0, 6, 1, 0), GitHubUpdateService.ParseVersion("v0.6.1"), "Tag version parse failed.");
    AssertEqual(new Version(1, 2, 0, 0), GitHubUpdateService.ParseVersion("1.2-beta.1"), "Prerelease parse failed.");
    Assert(GitHubUpdateService.IsValidRepoSlug("MonRaido/Game-Translator"), "Valid slug rejected.");
    Assert(!GitHubUpdateService.IsValidRepoSlug("https://github.com/a/b"), "URL should not be accepted as slug.");

    const string releaseJson = """
        {
          "tag_name": "v0.6.0",
          "html_url": "https://github.com/MonRaido/Game-Translator/releases/tag/v0.6.0",
          "body": "Notes",
          "published_at": "2026-12-28T10:00:00Z",
          "assets": [
            { "name": "mod-profiles-v0.6.0.zip", "browser_download_url": "https://example.com/mod-profiles-v0.6.0.zip" },
            { "name": "mod-profiles-v0.6.0.sha256", "browser_download_url": "https://example.com/mod-profiles-v0.6.0.sha256" }
          ]
        }
        """;
    var release = GitHubUpdateService.ParseReleaseJson(releaseJson);
    AssertEqual("v0.6.0", release.TagName, "Tag mismatch.");
    AssertEqual("mod-profiles-v0.6.0.zip", release.ProfilesZipName, "Zip asset mismatch.");
    Assert(release.ProfilesSha256Url is not null, "SHA-256 asset should be detected.");

    var temp = CreateTempDir();
    try
    {
        var goodZip = Path.Combine(temp, "good.zip");
        using (var za = ZipFile.Open(goodZip, ZipArchiveMode.Create))
        {
            var e = za.CreateEntry("mod-profiles/index.json");
            using var w = new StreamWriter(e.Open());
            w.Write("{\"profiles\":[]}");
        }

        var goodHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(goodZip))).ToLowerInvariant();
        var target = Path.Combine(temp, "profiles");

        // Wrong SHA must fail without creating target index.json.
        var badShaRes = GitHubUpdateService.VerifyAndInstallProfilesZip(goodZip, target, new string('0', 64));
        Assert(!badShaRes.Succeeded, "Wrong SHA-256 must fail.");
        Assert(!File.Exists(Path.Combine(target, "index.json")), "Target must stay untouched on bad SHA.");

        // Valid SHA + wrapper folder stripping must succeed.
        var okRes = GitHubUpdateService.VerifyAndInstallProfilesZip(goodZip, target, goodHash);
        Assert(okRes.Succeeded && okRes.Sha256Verified, "Valid SHA-256 install must succeed.");
        Assert(File.Exists(Path.Combine(target, "index.json")), "Wrapper folder should be stripped.");

        // Zip-slip archive must be rejected.
        var evilZip = Path.Combine(temp, "evil.zip");
        using (var za = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var e = za.CreateEntry("../escape.txt");
            using var w = new StreamWriter(e.Open());
            w.Write("nope");
        }
        var evilRes = GitHubUpdateService.VerifyAndInstallProfilesZip(evilZip, Path.Combine(temp, "profiles2"));
        Assert(!evilRes.Succeeded, "Zip-slip must be rejected.");

        // Missing index.json must be rejected.
        var noIdxZip = Path.Combine(temp, "noidx.zip");
        using (var za = ZipFile.Open(noIdxZip, ZipArchiveMode.Create))
        {
            var e = za.CreateEntry("readme.txt");
            using var w = new StreamWriter(e.Open());
            w.Write("hi");
        }
        var noIdxRes = GitHubUpdateService.VerifyAndInstallProfilesZip(noIdxZip, Path.Combine(temp, "profiles3"));
        Assert(!noIdxRes.Succeeded, "Missing index.json must be rejected.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestBepInExCfgAndNetworkWarning()
{
    var temp = CreateTempDir();
    try
    {
        // Fresh install (no BepInEx.cfg yet)
        BepInExCacheManager.EnsureBepInExConsoleAndLifecycle(temp);
        var cfgPath = Path.Combine(temp, "BepInEx", "config", "BepInEx.cfg");
        var fresh = File.ReadAllText(cfgPath);
        Assert(fresh.Contains("HideManagerGameObject = true", StringComparison.Ordinal), "Fresh cfg must enable HideManagerGameObject.");
        Assert(fresh.Contains("[Logging.Console]", StringComparison.Ordinal) && fresh.Contains("Enabled = true", StringComparison.Ordinal), "Fresh cfg must enable console.");

        // Existing config with both disabled
        File.WriteAllText(cfgPath, "[Chainloader]\nHideManagerGameObject = false\n\n[Logging.Console]\nEnabled = false\n\n[Logging.Disk]\nEnabled = false\n");
        BepInExCacheManager.EnsureBepInExConsoleAndLifecycle(temp);
        var patched = File.ReadAllText(cfgPath);
        Assert(patched.Contains("HideManagerGameObject = true", StringComparison.Ordinal), "Patched cfg must enable HideManagerGameObject.");
        Assert(patched.Contains("[Logging.Console]" + Environment.NewLine + "Enabled = true", StringComparison.Ordinal) ||
               patched.Contains("[Logging.Console]\nEnabled = true", StringComparison.Ordinal), "Patched cfg must enable Logging.Console.");
        Assert(patched.Contains("[Logging.Disk]" + Environment.NewLine + "Enabled = false", StringComparison.Ordinal) ||
               patched.Contains("[Logging.Disk]\nEnabled = false", StringComparison.Ordinal), "Unrelated section must stay untouched.");

        // Network block warnings
        var dnsEx = new System.Net.WebException("Curl error 6: getaddrinfo() thread failed to start", System.Net.WebExceptionStatus.NameResolutionFailure);
        var googleWarn = RuntimeTranslator.FormatNetworkBlockWarning(dnsEx, RuntimeEngineKind.GoogleFree);
        Assert(googleWarn is not null && googleWarn.Contains("DNS", StringComparison.OrdinalIgnoreCase), "DNS warning missing for GoogleFree.");

        var nllbWarn = RuntimeTranslator.FormatNetworkBlockWarning(
            new System.Net.WebException("Connection refused", System.Net.WebExceptionStatus.ConnectFailure),
            RuntimeEngineKind.NllbLocal);
        Assert(nllbWarn is not null && nllbWarn.Contains("NllbLocal", StringComparison.Ordinal), "Local server warning missing for NllbLocal.");

        Assert(RuntimeTranslator.FormatNetworkBlockWarning(new InvalidOperationException("Bad JSON"), RuntimeEngineKind.GoogleFree) is null,
            "Non-network exception should not trigger network block warning.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}

static Task TestOfflineModelCacheManager()
{
    var temp = CreateTempDir();
    try
    {
        var initial = OfflineModelCacheManager.Inspect(temp);
        Assert(!initial.HasArgosModel && !initial.HasOpusModel, "Empty cache must report no models.");
        var readme = File.ReadAllText(Path.Combine(temp, "BENI_OKU.txt"));
        Assert(readme.Contains("argosopentech.com", StringComparison.OrdinalIgnoreCase), "Argos URL missing in BENI_OKU.txt.");
        Assert(readme.Contains("huggingface.co/Helsinki-NLP/opus-mt-en-tr", StringComparison.OrdinalIgnoreCase), "Opus URL missing in BENI_OKU.txt.");

        File.WriteAllText(Path.Combine(initial.ArgosDirectory, "translate-en_tr-1_5.argosmodel"), "stub");
        File.WriteAllText(Path.Combine(initial.OpusDirectory, "config.json"), "{}");
        File.WriteAllText(Path.Combine(initial.OpusDirectory, "model.safetensors"), "stub");

        var ready = OfflineModelCacheManager.Inspect(temp);
        Assert(ready.HasArgosModel && ready.ArgosModelFiles[0] == "translate-en_tr-1_5.argosmodel", "Argos model not detected.");
        Assert(ready.HasOpusModel, "Opus model not detected.");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return Task.CompletedTask;
}
