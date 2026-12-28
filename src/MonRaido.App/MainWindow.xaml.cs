using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using MonRaido.Core.Glossary;
using MonRaido.Core.Models;
using MonRaido.Core.Packaging;
using MonRaido.Core.Profiles;
using MonRaido.Core.Quality;
using MonRaido.Core.Storage;
using MonRaido.Core.Text;
using MonRaido.Core.Translation;
using MonRaido.Core.Updates;
using MonRaido.Mod.BepInEx;
using MonRaido.Unity.AssetBundles;
using MonRaido.Unity.FileMode;
using MonRaido.Unity.ModMode;
using MonRaido.Unity.Scanning;
using MonRaido.Unreal.Packaging;
using MonRaido.Unreal.Scanning;

namespace MonRaido.App;

public partial class MainWindow : Window
{
    private readonly UnityGameScanner _scanner = new();
    private readonly UnrealGameScanner _unrealScanner = new();
    private readonly UnrealPakReader _unrealPakReader = new();
    private readonly UnrealLocresPipeline _unrealPipeline = new();
    private readonly UnityFilePipeline _filePipeline = new();
    private readonly UnityLocalizationBundleExtractor _bundleExtractor = new();
    private UnrealGameInfo? _currentUnrealInfo;

    private sealed record BundleChoice(string DisplayName, string FullPath)
    {
        public override string ToString() => DisplayName;
    }

    private sealed record UeCultureChoice(string DisplayName, string? CultureCode)
    {
        public override string ToString() => DisplayName;
    }

    private string _profilesRoot = string.Empty;
    private string _cacheDirectory = string.Empty;
    private CachedBepInExArchive? _matchedBepInExArchive;
    private List<ModProfile> _allProfiles = [];
    private sealed record ManualAiChunkChoice(string DisplayName, ManualAiBatchChunk Chunk)
    {
        public override string ToString() => DisplayName;
    }

    private List<BundleChoice> _detectedBundles = [];
    private List<string> _cachedUeLocresPaths = [];
    private List<ManualAiBatchChunk> _manualAiChunks = [];
    private ManualAiBatchOptions _manualAiOptions = new();
    private UpdaterConfig _updaterConfig = new();
    private ReleaseInfo? _latestRelease;
    private readonly Version _appVersion = typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 5, 0);
    private GameInfo? _currentGame;
    private ModProfile? _selectedProfile;
    private TranslationProject? _currentProject;
    private List<TranslationEntry> _filteredEntries = [];
    private CancellationTokenSource? _translateCts;
    private bool _syncingDetail;

    public MainWindow()
    {
        InitializeComponent();
        EngineCombo.ItemsSource = Enum.GetValues<RuntimeEngineKind>();
        EngineCombo.SelectedItem = RuntimeEngineKind.GoogleFree;
        EditorStatusFilter.ItemsSource = new[]
        {
            "Tümü",
            "Untranslated",
            "MachineTranslated",
            "NeedsReview",
            "Approved",
            "Ignored"
        };
        EditorStatusFilter.SelectedIndex = 0;

        ManualAiFilterCombo.ItemsSource = new[]
        {
            "Çevrilmemiş",
            "Çevrilmemiş + Makine",
            "İncelemede",
            "Tümü"
        };
        ManualAiFilterCombo.SelectedIndex = 0;

        ManualAiSepPresetCombo.ItemsSource = new[]
        {
            "---",
            "===",
            "###",
            "|||",
            "[SEP]",
            "Özel"
        };
        ManualAiSepPresetCombo.SelectedIndex = 0;

        ManualAiTargetStatusCombo.ItemsSource = new[]
        {
            TranslationStatus.NeedsReview,
            TranslationStatus.Approved,
            TranslationStatus.MachineTranslated
        };
        ManualAiTargetStatusCombo.SelectedIndex = 0;

        _cacheDirectory = BepInExCacheManager.EnsureCacheDirectory();
        Directory.CreateDirectory(Path.Combine(_cacheDirectory, "Fonts"));
        Directory.CreateDirectory(Path.Combine(_cacheDirectory, "UnrealFonts"));
        AppVersionText.Text = $"v{_appVersion.ToString(3)}";
        _updaterConfig = GitHubUpdateService.LoadConfig();
        UpdaterRepoBox.Text = _updaterConfig.GitHubRepo;

        LoadProfilesCatalog();
        RefreshCacheStatus();
        RefreshOfflineModelsStatus();
        Log($"Cache klasörü hazır: {_cacheDirectory}");
        Log("MonRaido Game Translator hazır. Bir Unity veya Unreal oyun klasörü seçip 'Oyunu Analiz Et' butonuna tıklayın.");

        if (_updaterConfig.CheckOnStartup && GitHubUpdateService.IsValidRepoSlug(_updaterConfig.GitHubRepo))
        {
            Loaded += async (_, _) => await CheckUpdatesCoreAsync(silentIfUpToDate: true);
        }
    }

    private void LoadProfilesCatalog()
    {
        try
        {
            var dir = ModProfileCatalog.FindDefaultProfilesDirectory();
            var (root, index) = ModProfileCatalog.Load(dir);
            _profilesRoot = root;
            _allProfiles = index.Profiles.OrderByDescending(p => p.Priority).ToList();
            ProfileCombo.ItemsSource = _allProfiles;
            Log($"{_allProfiles.Count} mod profili yüklendi ({_profilesRoot}).");
        }
        catch (Exception ex)
        {
            Log($"[HATA] Mod profilleri yüklenemedi: {ex.Message}");
        }
    }

    private void OnBrowseGameClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Unity Oyun Klasörünü Seçin" };
        if (dialog.ShowDialog(this) == true)
        {
            GamePathBox.Text = dialog.FolderName;
            AnalyzeCurrentGame();
        }
    }

    private void OnAnalyzeGameClick(object sender, RoutedEventArgs e) => AnalyzeCurrentGame();

    private void AnalyzeCurrentGame()
    {
        var path = GamePathBox.Text.Trim();
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            Log("[UYARI] Geçerli bir oyun klasörü girin.");
            return;
        }

        try
        {
            SetStatus("Analiz ediliyor...", "#F59E0B");
            GameInfo info;
            if (UnrealGameScanner.IsUnrealDirectory(path))
            {
                _currentUnrealInfo = _unrealScanner.Scan(path);
                info = _currentUnrealInfo.BaseInfo;
            }
            else
            {
                _currentUnrealInfo = null;
                info = _scanner.Scan(path);
            }
            _currentGame = info;

            GameNameText.Text = info.GameName;
            EngineText.Text = $"{info.EngineType} / {info.EngineVersion ?? "Bilinmiyor"}";
            BackendText.Text = $"{info.UnityBackend} / {info.Architecture}";
            BepInExText.Text = info.HasBepInEx ? "Kurulu" : "Kurulu değil";
            BepInExText.Foreground = info.HasBepInEx ? Brushes.LightGreen : Brushes.LightGray;

            var hasMonRaidoMod = File.Exists(ModInstaller.GetManifestPath(info.GameDirectory));
            MonRaidoModText.Text = hasMonRaidoMod ? "Kurulu" : "Kurulu değil";
            MonRaidoModText.Foreground = hasMonRaidoMod ? Brushes.LightGreen : Brushes.LightGray;

            if (info.HasAntiCheat)
            {
                AntiCheatText.Text = $"VAR ({string.Join(", ", info.AntiCheatNames)})";
                AntiCheatText.Foreground = Brushes.Salmon;
            }
            else
            {
                AntiCheatText.Text = "Tespit edilmedi";
                AntiCheatText.Foreground = Brushes.LightGreen;
            }

            AssetsText.Text = info.EngineType == GameEngineType.Unreal && _currentUnrealInfo is not null
                ? $"{_currentUnrealInfo.PakFileCount} .pak / {_currentUnrealInfo.UtocFileCount} .utoc"
                : $"{info.AssetFiles.Count} / {info.TextFileCandidates.Count}";
            LocBundleText.Text = info.EngineType == GameEngineType.Unreal
                ? (_currentUnrealInfo?.IsIoStore == true ? "IoStore" : "Klasik .pak")
                : (info.HasLocalizationBundles ? "Bulundu" : "Yok");
            FontText.Text = info.EngineType == GameEngineType.Unreal
                ? "-"
                : TmpFontBundleMatcher.Match(info.EngineVersion).BundleName;
            ScanNotesText.Text = info.Notes.Count > 0 ? string.Join("\n", info.Notes) : "Ek not yok.";

            PopulateDetectedBundles(info);

            var resolution = ModProfileResolver.Resolve(info, _allProfiles);
            if (resolution.Primary is not null)
            {
                ProfileCombo.SelectedItem = resolution.Primary;
                UpdateProfileCard(resolution.Primary);
                Log($"Analiz tamam: {info.GameName} ({info.EngineVersion}, {info.UnityBackend}, {info.Architecture}) -> Önerilen profil: {resolution.Primary.Id}");
            }
            else
            {
                ProfileTitleText.Text = "Uygun profil bulunamadı";
                ProfileStatusText.Text = resolution.BlockedByAntiCheat ? "ENGELLENDİ" : "YOK";
                ProfileDescText.Text = string.Join(" ", resolution.Warnings);
                ProfileBepInExText.Text = string.Empty;
                InstallModButton.IsEnabled = false;
                Log($"Analiz tamam: {info.GameName} — uygun profil yok.");
            }

            foreach (var warning in resolution.Warnings)
            {
                Log($"[UYARI] {warning}");
            }

            if (string.IsNullOrWhiteSpace(ProjectPathBox.Text))
            {
                var safeName = string.Concat(info.GameName.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_').ToLowerInvariant();
                ProjectPathBox.Text = Path.Combine(AppContext.BaseDirectory, "projects", $"{safeName}.monraido.json");
            }

            LoadRuntimeSettingsIfPresent();
            RefreshCacheStatus();
            SetStatus("Analiz tamam", "#22C55E");
        }
        catch (Exception ex)
        {
            SetStatus("Hata", "#EF4444");
            Log($"[HATA] Analiz başarısız: {ex.Message}");
        }
    }

    private void PopulateDetectedBundles(GameInfo info)
    {
        _detectedBundles = info.AssetFiles
            .Where(f => f.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase) &&
                        (f.Contains("localization-string-tables", StringComparison.OrdinalIgnoreCase) ||
                         f.Contains("localization", StringComparison.OrdinalIgnoreCase) ||
                         f.Contains("stringtable", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(f => f.Contains("english(en)", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(f => f.Contains("string-tables", StringComparison.OrdinalIgnoreCase))
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Select(f =>
            {
                var full = Path.Combine(info.GameDirectory, f.Replace('/', Path.DirectorySeparatorChar));
                return new BundleChoice(Path.GetFileName(full), full);
            })
            .ToList();

        BundleCombo.ItemsSource = _detectedBundles;
        BundleCombo.DisplayMemberPath = nameof(BundleChoice.DisplayName);
        if (_detectedBundles.Count > 0)
        {
            BundleCombo.SelectedIndex = 0;
        }
    }

    private void OnProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfileCombo.SelectedItem is ModProfile profile)
        {
            UpdateProfileCard(profile);
        }
    }

    private void UpdateProfileCard(ModProfile profile)
    {
        _selectedProfile = profile;
        ProfileTitleText.Text = profile.DisplayName;
        ProfileDescText.Text = profile.Description;
        ProfileStatusText.Text = profile.Status.ToString().ToUpperInvariant();

        var hasPayload = profile.Mode == ModProfileMode.StaticFile ||
                         (!string.IsNullOrEmpty(_profilesRoot) && ModProfileCatalog.HasPayloadFiles(_profilesRoot, profile));

        ProfileStatusPill.Background = profile.Status switch
        {
            ModProfileStatus.Ready => new SolidColorBrush(Color.FromRgb(22, 101, 52)),
            ModProfileStatus.Template => new SolidColorBrush(Color.FromRgb(146, 64, 14)),
            _ => new SolidColorBrush(Color.FromRgb(55, 65, 81))
        };

        if (profile.Mode == ModProfileMode.StaticFile)
        {
            ProfileBepInExText.Text = "Dosya Modu: BepInEx gerekmez. 'Dosya & Bundle Modu' sekmesini kullanın.";
            InstallModButton.IsEnabled = false;
        }
        else
        {
            ProfileBepInExText.Text = $"Gerekli BepInEx: {profile.BepInExDownloadHint}\nPayload: {(hasPayload ? "Hazır (kurulabilir)" : "Henüz eklenmedi (Şablon)")}";
            InstallModButton.IsEnabled = _currentGame is not null &&
                                         !_currentGame.HasAntiCheat &&
                                         hasPayload;
        }
    }

    private void OnInstallModClick(object sender, RoutedEventArgs e)
    {
        if (_currentGame is null || _selectedProfile is null) return;

        try
        {
            var freshInfo = _scanner.Scan(_currentGame.GameDirectory);
            _currentGame = freshInfo;
            var result = ModInstaller.Install(freshInfo.GameDirectory, _profilesRoot, _selectedProfile);
            AnalyzeCurrentGame();
            Log($"[OK] '{result.ProfileId}' kuruldu! Kopyalanan: {result.FilesCopied}, Yedeklenen: {result.FilesBackedUp}");
            if (!freshInfo.HasBepInEx)
            {
                Log($"[NOT] Oyunda BepInEx loader bulunamadı! Önce Cache'den kurun: {_selectedProfile.BepInExDownloadHint}");
            }
            SetStatus("Mod kuruldu", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] Mod kurulumu başarısız: {ex.Message}");
            SetStatus("Kurulum hatası", "#EF4444");
        }
    }

    private void OnUninstallModClick(object sender, RoutedEventArgs e)
    {
        if (_currentGame is null) { Log("[UYARI] Önce oyun seçin."); return; }

        try
        {
            var result = ModInstaller.Uninstall(_currentGame.GameDirectory);
            if (result.ProfileId is null)
            {
                Log("Bu oyun klasöründe kayıtlı MonRaido mod kurulumu bulunamadı.");
            }
            else
            {
                AnalyzeCurrentGame();
                Log($"[OK] '{result.ProfileId}' kaldırıldı. Silinen: {result.FilesRemoved}, Geri yüklenen: {result.FilesRestored}");
            }
            SetStatus("Hazır", "#93C5FD");
        }
        catch (Exception ex)
        {
            Log($"[HATA] Kaldırma başarısız: {ex.Message}");
        }
    }

    private void RefreshCacheStatus()
    {
        if (string.IsNullOrEmpty(_cacheDirectory))
        {
            _cacheDirectory = BepInExCacheManager.EnsureCacheDirectory();
        }

        var allArchives = BepInExCacheManager.ListArchives(_cacheDirectory);
        if (_currentGame is null)
        {
            _matchedBepInExArchive = null;
            CacheStatusText.Text = allArchives.Count == 0
                ? $"Cache klasöründe .zip yok. İndirdiğiniz BepInEx paketlerini '{_cacheDirectory}' içine atın."
                : $"Cache'de {allArchives.Count} BepInEx .zip paketi bulundu. Oyun seçince otomatik eşleştirilir.";
            CacheStatusText.Foreground = allArchives.Count == 0 ? Brushes.Khaki : Brushes.LightSkyBlue;
            InstallBepInExButton.IsEnabled = false;
            UninstallBepInExButton.IsEnabled = false;
            return;
        }

        _matchedBepInExArchive = BepInExCacheManager.FindBestArchive(_currentGame, _cacheDirectory);
        UninstallBepInExButton.IsEnabled = File.Exists(BepInExCacheManager.GetManifestPath(_currentGame.GameDirectory));

        if (_matchedBepInExArchive is not null)
        {
            CacheStatusText.Text = $"Eşleşen paket: {_matchedBepInExArchive.FileName} ({_matchedBepInExArchive.Backend} / {_matchedBepInExArchive.Architecture})";
            CacheStatusText.Foreground = Brushes.LightGreen;
            InstallBepInExButton.IsEnabled = !_currentGame.HasAntiCheat;
        }
        else
        {
            var hint = _currentGame.UnityBackend == UnityBackend.Mono
                ? $"BepInEx 5.x (Mono {_currentGame.Architecture}) — GitHub Releases"
                : $"BepInEx 6 BE (IL2CPP {_currentGame.Architecture}) — builds.bepinex.dev/projects/bepinex_be";
            CacheStatusText.Text = $"Cache'de {_currentGame.UnityBackend}/{_currentGame.Architecture} uyumlu BepInEx .zip yok. İndirin: {hint} (Toplam: {allArchives.Count}).";
            CacheStatusText.Foreground = Brushes.Khaki;
            InstallBepInExButton.IsEnabled = false;
        }
    }

    private async void OnInstallBepInExClick(object sender, RoutedEventArgs e)
    {
        if (_currentGame is null) { Log("[UYARI] Önce oyun seçin."); return; }
        RefreshCacheStatus();
        if (_currentGame.HasAntiCheat || _matchedBepInExArchive is null) return;

        try
        {
            SetStatus("BepInEx kuruluyor...", "#F59E0B");
            InstallBepInExButton.IsEnabled = false;
            var gameDir = _currentGame.GameDirectory;
            var zipPath = _matchedBepInExArchive.FilePath;
            var result = await Task.Run(() => BepInExCacheManager.InstallFromArchive(gameDir, zipPath));
            AnalyzeCurrentGame();
            Log($"[OK] BepInEx kuruldu ({result.ArchiveName}): {result.FilesExtracted} dosya açıldı, {result.FilesBackedUp} dosya yedeklendi.");
            SetStatus("BepInEx kuruldu", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] BepInEx kurulamadı: {ex.Message}");
            SetStatus("Kurulum hatası", "#EF4444");
        }
    }

    private async void OnUninstallBepInExClick(object sender, RoutedEventArgs e)
    {
        if (_currentGame is null) { Log("[UYARI] Önce oyun seçin."); return; }

        try
        {
            SetStatus("BepInEx kaldırılıyor...", "#F59E0B");
            var gameDir = _currentGame.GameDirectory;
            var result = await Task.Run(() => BepInExCacheManager.Uninstall(gameDir));
            if (result.ArchiveName is null)
            {
                Log("Bu oyun klasöründe MonRaido manifestiyle kurulmuş BepInEx kaydı yok.");
            }
            else
            {
                AnalyzeCurrentGame();
                Log($"[OK] BepInEx kaldırıldı ({result.ArchiveName}): {result.FilesRemoved} dosya silindi, {result.FilesRestored} dosya geri yüklendi.");
            }
            SetStatus("Hazır", "#93C5FD");
        }
        catch (Exception ex)
        {
            Log($"[HATA] BepInEx kaldırılamadı: {ex.Message}");
        }
    }

    private void OnOpenCacheFolderClick(object sender, RoutedEventArgs e)
    {
        _cacheDirectory = BepInExCacheManager.EnsureCacheDirectory();
        Process.Start(new ProcessStartInfo { FileName = _cacheDirectory, UseShellExecute = true });
    }

    private void OnRefreshCacheClick(object sender, RoutedEventArgs e)
    {
        RefreshCacheStatus();
        Log("Cache klasörü yenilendi.");
    }

    private void OnOpenGameFolderClick(object sender, RoutedEventArgs e)
    {
        var path = GamePathBox.Text.Trim();
        if (Directory.Exists(path))
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
    }

    private void OnOpenBepInExUrlClick(object sender, RoutedEventArgs e)
    {
        var isMono = _currentGame?.UnityBackend == UnityBackend.Mono ||
                     (_currentGame is null && _selectedProfile?.BepInExTrack == "BepInEx5Mono");
        var url = isMono ? "https://github.com/BepInEx/BepInEx/releases" : "https://builds.bepinex.dev/projects/bepinex_be";
        Log($"Açılıyor ({(isMono ? "BepInEx 5.x Mono" : "BepInEx 6 BE IL2CPP")}): {url}");
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
    }

    // ---------- Offline AI Models (Argos Translate & Opus-MT) ----------

    private void RefreshOfflineModelsStatus()
    {
        var st = OfflineModelCacheManager.Inspect();
        var argosText = st.HasArgosModel
            ? $"Hazır ({string.Join(", ", st.ArgosModelFiles)})"
            : "Cache'de .argosmodel yok";
        var opusText = st.HasOpusModel
            ? "Hazır (yerel model bulundu)"
            : "Cache'de model yok (ilk açılışta HF'den indirilebilir)";
        OfflineModelsStatusText.Text = $"Argos: {argosText}  |  Opus-MT: {opusText}";
    }

    private void OnRefreshOfflineModelsClick(object sender, RoutedEventArgs e)
    {
        RefreshOfflineModelsStatus();
        Log("OfflineModels cache durumu yenilendi.");
    }

    private void OnOpenOfflineModelsFolderClick(object sender, RoutedEventArgs e)
    {
        var dir = OfflineModelCacheManager.EnsureDirectory();
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    private void OnOpenArgosDownloadClick(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo { FileName = OfflineModelCacheManager.ArgosDirectDownloadUrl, UseShellExecute = true });
        Log($"Argos EN->TR indirme açıldı: {OfflineModelCacheManager.ArgosDirectDownloadUrl} (Cache\\OfflineModels\\argos\\ içine atın)");
    }

    private void OnOpenOpusDownloadClick(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo { FileName = OfflineModelCacheManager.OpusHuggingFaceUrl, UseShellExecute = true });
        Log($"Opus-MT EN->TR sayfası açıldı: {OfflineModelCacheManager.OpusHuggingFaceUrl} (Cache\\OfflineModels\\opus-mt-en-tr\\ içine atın)");
    }

    private void OnStartArgosServerClick(object sender, RoutedEventArgs e) => StartOfflineBridge("argos");
    private void OnStartOpusServerClick(object sender, RoutedEventArgs e) => StartOfflineBridge("opus");

    private void StartOfflineBridge(string engine)
    {
        var st = OfflineModelCacheManager.Inspect();
        if (string.IsNullOrWhiteSpace(st.HelperScriptPath))
        {
            Log("[HATA] local_offline_translator_server.py bulunamadı.");
            return;
        }

        try
        {
            var args = $"/k python \"{st.HelperScriptPath}\" --engine {engine} --cache-dir \"{st.BaseDirectory}\"";
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = args,
                UseShellExecute = true
            });
            EngineCombo.SelectedItem = RuntimeEngineKind.NllbLocal;
            NllbEndpointBox.Text = "http://127.0.0.1:7860/api/v4/translator";
            Log($"[OFFLINE AI] {engine} köprü sunucusu başlatıldı (:7860). Motor 'NllbLocal' olarak ayarlandı.");
            SetStatus($"{engine} (:7860)", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] Offline sunucu başlatılamadı (Python kurulu mu?): {ex.Message}");
        }
    }

    // ---------- Translation Engine Settings ----------

    private string? GetRuntimeSettingsPath()
    {
        var gameDir = GamePathBox.Text.Trim();
        return string.IsNullOrEmpty(gameDir) || !Directory.Exists(gameDir)
            ? null
            : Path.Combine(gameDir, "BepInEx", "config", "MonRaido", "runtime_settings.ini");
    }

    private RuntimeSettings BuildSettingsFromUi() => new()
    {
        Engine = EngineCombo.SelectedItem is RuntimeEngineKind kind ? kind : RuntimeEngineKind.GoogleFree,
        SourceLanguage = SourceLangBox.Text.Trim(),
        TargetLanguage = TargetLangBox.Text.Trim(),
        NllbEndpoint = NllbEndpointBox.Text.Trim(),
        OpenAiEndpoint = OpenAiEndpointBox.Text.Trim(),
        OpenAiModel = OpenAiModelBox.Text.Trim(),
        DeepLEndpoint = DeepLEndpointBox.Text.Trim(),
        ApiKey = ApiKeyBox.Password.Trim(),
        AutoTranslate = AutoTranslateCheck.IsChecked == true,
        CollectMissing = CollectMissingCheck.IsChecked == true,
        LoadFallbackFont = LoadFallbackFontCheck.IsChecked == true
    };

    private void ApplySettingsToUi(RuntimeSettings settings)
    {
        EngineCombo.SelectedItem = settings.Engine;
        SourceLangBox.Text = settings.SourceLanguage;
        TargetLangBox.Text = settings.TargetLanguage;
        NllbEndpointBox.Text = settings.NllbEndpoint;
        OpenAiEndpointBox.Text = settings.OpenAiEndpoint;
        OpenAiModelBox.Text = settings.OpenAiModel;
        DeepLEndpointBox.Text = settings.DeepLEndpoint;
        ApiKeyBox.Password = settings.ApiKey;
        AutoTranslateCheck.IsChecked = settings.AutoTranslate;
        CollectMissingCheck.IsChecked = settings.CollectMissing;
        LoadFallbackFontCheck.IsChecked = settings.LoadFallbackFont;
    }

    private void OnSaveRuntimeSettingsClick(object sender, RoutedEventArgs e)
    {
        var path = GetRuntimeSettingsPath();
        if (path is null) { Log("[UYARI] Önce geçerli bir oyun klasörü seçin."); return; }

        try
        {
            BuildSettingsFromUi().Save(path);
            Log($"[OK] Oyun içi ayarlar kaydedildi: {path}");
        }
        catch (Exception ex) { Log($"[HATA] Ayarlar kaydedilemedi: {ex.Message}"); }
    }

    private void OnLoadRuntimeSettingsClick(object sender, RoutedEventArgs e) => LoadRuntimeSettingsIfPresent(true);

    private void LoadRuntimeSettingsIfPresent(bool logWhenMissing = false)
    {
        var path = GetRuntimeSettingsPath();
        if (path is null || !File.Exists(path))
        {
            if (logWhenMissing) Log("Oyunda kayıtlı runtime_settings.ini bulunamadı.");
            return;
        }

        try
        {
            var settings = RuntimeSettings.Load(path);
            ApplySettingsToUi(settings);
            Log($"Oyun içi ayarlar yüklendi ({settings.Engine}).");
        }
        catch (Exception ex) { Log($"[HATA] Ayarlar okunamadı: {ex.Message}"); }
    }

    private async void OnTestEngineClick(object sender, RoutedEventArgs e)
    {
        var settings = BuildSettingsFromUi();
        EngineTestResultText.Text = "Test ediliyor...";
        EngineTestResultText.Foreground = Brushes.Khaki;

        try
        {
            if (settings.Engine == RuntimeEngineKind.Offline)
            {
                EngineTestResultText.Text = "Offline mod seçili (çeviri isteği atılmadı).";
                return;
            }

            var sw = Stopwatch.StartNew();
            var result = await Task.Run(() => RuntimeTranslator.Translate("Hello world", settings));
            sw.Stop();
            EngineTestResultText.Text = $"OK ({sw.ElapsedMilliseconds} ms): {result}";
            EngineTestResultText.Foreground = Brushes.LightGreen;
            Log($"[TEST OK] {settings.Engine} ({sw.ElapsedMilliseconds} ms): Hello world -> {result}");
        }
        catch (Exception ex)
        {
            EngineTestResultText.Text = $"Hata: {ex.Message}";
            EngineTestResultText.Foreground = Brushes.Salmon;
            Log($"[TEST HATA] {settings.Engine}: {ex.Message}");
        }
    }

    // ---------- File & AssetsTools.NET Bundle Mode ----------

    private void OnBrowseProjectClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "MonRaido Proje (*.json)|*.json",
            FileName = Path.GetFileName(ProjectPathBox.Text)
        };
        if (dialog.ShowDialog(this) == true)
        {
            ProjectPathBox.Text = dialog.FileName;
        }
    }

    private void OnBrowseBundleClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Unity Localization Bundle Seçin",
            Filter = "Unity Bundle (*.bundle;*.unity3d)|*.bundle;*.unity3d|Tüm Dosyalar (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        var existing = _detectedBundles.FirstOrDefault(b => b.FullPath.Equals(dialog.FileName, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            existing = new BundleChoice(Path.GetFileName(dialog.FileName), dialog.FileName);
            _detectedBundles.Insert(0, existing);
            BundleCombo.ItemsSource = null;
            BundleCombo.ItemsSource = _detectedBundles;
            BundleCombo.DisplayMemberPath = nameof(BundleChoice.DisplayName);
        }
        BundleCombo.SelectedItem = existing;
    }

    private string? GetSelectedBundlePath() => (BundleCombo.SelectedItem as BundleChoice)?.FullPath;

    private async void OnInspectBundleClick(object sender, RoutedEventArgs e)
    {
        var bundlePath = GetSelectedBundlePath();
        if (string.IsNullOrEmpty(bundlePath) || !File.Exists(bundlePath))
        {
            Log("[UYARI] Geçerli bir .bundle dosyası seçin.");
            return;
        }

        try
        {
            SetStatus("Bundle inceleniyor...", "#F59E0B");
            var summary = await Task.Run(() => _bundleExtractor.InspectBundle(bundlePath));
            Log($"[BUNDLE] {summary.BundleFile} | Unity {summary.UnityVersion} | TypeTree={(summary.TypeTreeEnabled ? "Aktif" : "Yok")} | StringTable={summary.StringTableCount} | Satır={summary.StringEntryCount}");
            SetStatus("Hazır", "#93C5FD");
        }
        catch (Exception ex)
        {
            Log($"[HATA] Bundle incelenemedi: {ex.Message}");
            SetStatus("Hata", "#EF4444");
        }
    }

    private async void OnExtractBundleClick(object sender, RoutedEventArgs e)
    {
        var bundlePath = GetSelectedBundlePath();
        if (string.IsNullOrEmpty(bundlePath) || !File.Exists(bundlePath))
        {
            Log("[UYARI] Önce bir .bundle dosyası seçin.");
            return;
        }

        var gameDir = _currentGame?.GameDirectory ?? Path.GetDirectoryName(bundlePath)!;
        var projPath = ProjectPathBox.Text.Trim();
        if (string.IsNullOrEmpty(projPath))
        {
            projPath = Path.Combine(AppContext.BaseDirectory, "projects", $"{Path.GetFileNameWithoutExtension(bundlePath)}.monraido.json");
            ProjectPathBox.Text = projPath;
        }

        try
        {
            SetStatus("Bundle çıkarılıyor...", "#F59E0B");
            var project = File.Exists(projPath)
                ? ProjectStore.Load(projPath)
                : new TranslationProject { ProjectName = _currentGame?.GameName ?? Path.GetFileNameWithoutExtension(bundlePath), SourceLanguage = SourceLangBox.Text.Trim(), TargetLanguage = TargetLangBox.Text.Trim() };
            if (_currentGame is not null) project.Game = _currentGame;

            var entries = await Task.Run(() => _bundleExtractor.ExtractFromBundle(gameDir, bundlePath));
            var merge = ProjectStore.MergeEntries(project, entries);
            ProjectStore.Save(project, projPath);

            LoadProjectIntoEditor(project);
            Log($"[OK] Bundle çıkarıldı ({Path.GetFileName(bundlePath)}): {entries.Count} satır (Yeni: {merge.Added}, Korunan: {merge.PreservedTranslations}).");
            SetStatus("Hazır", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] Bundle çıkarılamadı: {ex.Message}");
            SetStatus("Hata", "#EF4444");
        }
    }

    private async void OnApplyBundleClick(object sender, RoutedEventArgs e)
    {
        var bundlePath = GetSelectedBundlePath();
        if (string.IsNullOrEmpty(bundlePath) || !File.Exists(bundlePath))
        {
            Log("[UYARI] Önce hedef .bundle dosyasını seçin.");
            return;
        }

        await RepackBundleAsync(bundlePath, bundlePath, createBackup: true);
    }

    private async void OnSaveBundleAsClick(object sender, RoutedEventArgs e)
    {
        var bundlePath = GetSelectedBundlePath();
        if (string.IsNullOrEmpty(bundlePath) || !File.Exists(bundlePath))
        {
            Log("[UYARI] Önce kaynak .bundle dosyasını seçin.");
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Türkçe Bundle Dosyasını Kaydet",
            Filter = "Unity Bundle (*.bundle)|*.bundle",
            FileName = Path.GetFileName(bundlePath)
        };
        if (dialog.ShowDialog(this) != true) return;

        await RepackBundleAsync(bundlePath, dialog.FileName, createBackup: false);
    }

    private async Task RepackBundleAsync(string sourceBundle, string targetBundle, bool createBackup)
    {
        var project = EnsureProjectLoaded();
        if (project is null) return;

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in project.Entries)
        {
            if (!string.IsNullOrWhiteSpace(entry.TranslatedText) &&
                entry.Status is TranslationStatus.Approved or TranslationStatus.MachineTranslated)
            {
                map[entry.Key] = entry.TranslatedText!;
            }
        }

        if (map.Count == 0)
        {
            Log("[UYARI] Paketlenecek onaylı veya makine çevirisi satır yok.");
            return;
        }

        try
        {
            SetStatus("Bundle paketleniyor...", "#F59E0B");
            if (createBackup && _currentGame is not null &&
                targetBundle.StartsWith(_currentGame.GameDirectory, StringComparison.OrdinalIgnoreCase))
            {
                BackupManager.EnsureBackup(_currentGame.GameDirectory, targetBundle);
            }

            var applied = await Task.Run(() => _bundleExtractor.ApplyToBundle(sourceBundle, targetBundle, map, compressLz4: true));
            Log($"[OK] Bundle LZ4 olarak paketlendi! Uygulanan satır: {applied} -> {targetBundle}");

            if (createBackup)
            {
                var catalogPath = AddressablesCatalogPatcher.FindCatalogJsonForBundle(targetBundle);
                if (catalogPath is not null)
                {
                    var patch = await Task.Run(() => AddressablesCatalogPatcher.DisableAllBundleCrcs(catalogPath, _currentGame?.GameDirectory));
                    if (patch.CrcEntriesZeroed > 0)
                    {
                        Log($"[OK] Addressables CRC kontrolü kapatıldı ({patch.CrcEntriesZeroed} kayıt) -> {catalogPath}");
                    }
                    else
                    {
                        Log($"[OK] Addressables catalog.json CRC zaten devre dışı ({catalogPath}).");
                    }
                }
            }

            SetStatus("Paketleme tamam", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] Bundle paketlenemedi: {ex.Message}");
            SetStatus("Paketleme hatası", "#EF4444");
        }
    }

    private void OnExtractClick(object sender, RoutedEventArgs e)
    {
        if (_currentGame is null) { Log("[UYARI] Önce oyun seçip analiz edin."); return; }
        var projPath = ProjectPathBox.Text.Trim();
        if (string.IsNullOrEmpty(projPath)) { Log("[UYARI] Proje dosya yolu belirtin."); return; }

        try
        {
            var project = File.Exists(projPath)
                ? ProjectStore.Load(projPath)
                : new TranslationProject { SourceLanguage = SourceLangBox.Text.Trim(), TargetLanguage = TargetLangBox.Text.Trim() };
            var filter = string.IsNullOrWhiteSpace(FileFilterBox.Text) ? null : FileFilterBox.Text.Trim();
            var summary = _filePipeline.ExtractIntoProject(project, _currentGame.GameDirectory, filter);
            ProjectStore.Save(project, projPath);
            LoadProjectIntoEditor(project);
            Log($"[OK] Çıkarıldı: {summary.FilesScanned} dosya, {summary.EntriesExtracted} satır (Yeni: {summary.Merge.Added}, Korunan: {summary.Merge.PreservedTranslations}).");
        }
        catch (Exception ex) { Log($"[HATA] Çıkarma başarısız: {ex.Message}"); }
    }

    private void OnLoadXmlFileClick(object sender, RoutedEventArgs e)
    {
        var initialDir = _currentGame is not null
            ? Path.Combine(_currentGame.GameDirectory, "Default", "Lang")
            : string.Empty;

        var dialog = new OpenFileDialog
        {
            Title = "Kaynak XML Dil Dosyasını Seçin (<resource><string name=\"...\">)",
            Filter = "XML Dosyaları (*.xml)|*.xml|Tüm Dosyalar (*.*)|*.*"
        };
        if (!string.IsNullOrEmpty(initialDir) && Directory.Exists(initialDir))
        {
            dialog.InitialDirectory = initialDir;
        }
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var extractor = new XmlResourceExtractor();
            if (!extractor.IsSupportedResourceXml(dialog.FileName))
            {
                Log($"[UYARI] Desteklenmeyen XML formatı (<resource><string name=\"...\"> bekleniyor): {dialog.FileName}");
                return;
            }

            var baseDir = _currentGame is not null &&
                          Path.GetFullPath(dialog.FileName).StartsWith(Path.GetFullPath(_currentGame.GameDirectory), StringComparison.OrdinalIgnoreCase)
                ? _currentGame.GameDirectory
                : Path.GetDirectoryName(dialog.FileName) ?? AppContext.BaseDirectory;

            var projPath = ProjectPathBox.Text.Trim();
            if (string.IsNullOrEmpty(projPath))
            {
                var name = _currentGame?.GameName ?? Path.GetFileNameWithoutExtension(dialog.FileName);
                projPath = Path.Combine(AppContext.BaseDirectory, "projects", $"{name}.monraido.json");
                ProjectPathBox.Text = projPath;
            }

            var project = File.Exists(projPath)
                ? ProjectStore.Load(projPath)
                : new TranslationProject
                {
                    ProjectName = _currentGame?.GameName ?? Path.GetFileNameWithoutExtension(dialog.FileName),
                    SourceLanguage = SourceLangBox.Text.Trim(),
                    TargetLanguage = TargetLangBox.Text.Trim()
                };

            var entries = extractor.Extract(baseDir, dialog.FileName);
            var merge = ProjectStore.MergeEntries(project, entries);
            ProjectStore.Save(project, projPath);
            LoadProjectIntoEditor(project);
            Log($"[XML OK] {Path.GetFileName(dialog.FileName)} yüklendi: {entries.Count} satır (Yeni: {merge.Added}, Korunan: {merge.PreservedTranslations}).");
            SetStatus($"XML yüklendi ({entries.Count})", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] XML açılamadı: {ex.Message}");
            SetStatus("Hata", "#EF4444");
        }
    }

    private void OnExportXmlFileClick(object sender, RoutedEventArgs e)
    {
        var project = EnsureProjectLoaded();
        if (project is null) return;

        var initialDir = _currentGame is not null
            ? Path.Combine(_currentGame.GameDirectory, "Default", "Lang")
            : string.Empty;

        var dialog = new SaveFileDialog
        {
            Title = "Çevrilmiş Türkçe XML Olarak Kaydet",
            Filter = "XML Dosyaları (*.xml)|*.xml",
            FileName = "language_data_turkish.xml"
        };
        if (!string.IsNullOrEmpty(initialDir) && Directory.Exists(initialDir))
        {
            dialog.InitialDirectory = initialDir;
        }
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            if (File.Exists(dialog.FileName))
            {
                var bakPath = dialog.FileName + ".bak";
                if (!File.Exists(bakPath))
                {
                    File.Copy(dialog.FileName, bakPath);
                }
            }

            var written = XmlResourceExtractor.WriteLanguageFile(dialog.FileName, project.Entries, includeApprovedAndMachine: true);
            Log($"[XML OK] {written} çeviri yazıldı -> {dialog.FileName}");
            SetStatus($"XML yazıldı ({written})", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] XML dışa aktarılamadı: {ex.Message}");
            SetStatus("Hata", "#EF4444");
        }
    }

    private void OnImportTurkishXmlClick(object sender, RoutedEventArgs e)
    {
        var project = EnsureProjectLoaded();
        if (project is null) return;

        var dialog = new OpenFileDialog
        {
            Title = "Mevcut Türkçe XML Dil Dosyasını Seçin",
            Filter = "XML Dosyaları (*.xml)|*.xml"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var map = XmlResourceExtractor.ReadKeyValueMap(dialog.FileName);
            var matched = 0;
            foreach (var entry in project.Entries)
            {
                if (map.TryGetValue(entry.Key, out var value))
                {
                    entry.TranslatedText = value;
                    entry.Status = TranslationStatus.Approved;
                    entry.UpdatedAt = DateTimeOffset.UtcNow;
                    matched++;
                }
            }

            SaveCurrentProject();
            LoadProjectIntoEditor(project);
            Log($"[OK] Türkçe XML içe aktarıldı: {matched}/{map.Count} satır eşleşti.");
        }
        catch (Exception ex) { Log($"[HATA] İçe aktarma başarısız: {ex.Message}"); }
    }

    private async void OnTranslateProjectClick(object sender, RoutedEventArgs e)
    {
        var project = EnsureProjectLoaded();
        if (project is null) return;

        var settings = BuildSettingsFromUi();
        if (settings.Engine == RuntimeEngineKind.Offline)
        {
            Log("[UYARI] Toplu çeviri için 'Çeviri Motoru' sekmesinden NLLB, Google, OpenAI veya DeepL seçin.");
            return;
        }

        var pending = project.Entries
            .Where(en => en.Status != TranslationStatus.Ignored &&
                         !string.IsNullOrWhiteSpace(en.SourceText) &&
                         (en.Status is TranslationStatus.Untranslated or TranslationStatus.NeedsReview ||
                          string.IsNullOrWhiteSpace(en.TranslatedText)))
            .ToList();

        if (pending.Count == 0)
        {
            Log("Çevrilecek bekleyen satır yok.");
            return;
        }

        _translateCts = new CancellationTokenSource();
        var token = _translateCts.Token;
        BatchTranslateButton.IsEnabled = false;
        CancelTranslateButton.IsEnabled = true;
        TranslateProgressBar.Maximum = pending.Count;
        TranslateProgressBar.Value = 0;

        var done = 0;
        var failed = 0;

        try
        {
            SetStatus($"Çevriliyor (0/{pending.Count})...", "#F59E0B");
            await Task.Run(() =>
            {
                foreach (var entry in pending)
                {
                    if (token.IsCancellationRequested) break;

                    try
                    {
                        var result = RuntimeTranslator.Translate(entry.SourceText, settings);
                        if (!string.IsNullOrWhiteSpace(result))
                        {
                            entry.TranslatedText = result;
                            entry.Status = TranslationStatus.MachineTranslated;
                            entry.UpdatedAt = DateTimeOffset.UtcNow;
                        }
                        else
                        {
                            failed++;
                        }
                    }
                    catch
                    {
                        failed++;
                    }

                    done++;
                    if (done % 10 == 0 || done == pending.Count)
                    {
                        var currentDone = done;
                        Dispatcher.Invoke(() =>
                        {
                            TranslateProgressBar.Value = currentDone;
                            SetStatus($"Çevriliyor ({currentDone}/{pending.Count})...", "#F59E0B");
                            UpdateProjectStats(project);
                        });
                    }
                }
            }, token);

            SaveCurrentProject();
            ApplyEditorFilter();
            UpdateProjectStats(project);
            Log($"[OK] Toplu çeviri {(token.IsCancellationRequested ? "durduruldu" : "tamamlandı")}: {done}/{pending.Count} işlendi, {failed} hata ({settings.Engine}).");
            SetStatus("Hazır", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] Çeviri başarısız: {ex.Message}");
            SetStatus("Çeviri hatası", "#EF4444");
        }
        finally
        {
            BatchTranslateButton.IsEnabled = true;
            CancelTranslateButton.IsEnabled = false;
            _translateCts?.Dispose();
            _translateCts = null;
        }
    }

    private void OnCancelTranslateClick(object sender, RoutedEventArgs e) => _translateCts?.Cancel();

    private void OnApplyFilePatchClick(object sender, RoutedEventArgs e)
    {
        if (_currentGame is null) { Log("[UYARI] Önce oyun seçin."); return; }
        var project = EnsureProjectLoaded();
        if (project is null) return;

        try
        {
            var summary = _filePipeline.ApplyProjectToGame(project, _currentGame.GameDirectory);
            Log($"[OK] Yedekli yama uygulandı: {summary.FilesPatched} dosya, {summary.EntriesApplied} satır.");
        }
        catch (Exception ex) { Log($"[HATA] Yama uygulanamadı: {ex.Message}"); }
    }

    private void OnRestoreBackupsClick(object sender, RoutedEventArgs e)
    {
        if (_currentGame is null) { Log("[UYARI] Önce oyun seçin."); return; }
        try
        {
            var restored = BackupManager.RestoreAll(_currentGame.GameDirectory);
            Log($"[OK] Geri yüklenen orijinal dosya: {restored}");
        }
        catch (Exception ex) { Log($"[HATA] Geri yükleme başarısız: {ex.Message}"); }
    }

    private void OnExportXUnityClick(object sender, RoutedEventArgs e)
    {
        var project = EnsureProjectLoaded();
        if (project is null) return;

        var dialog = new SaveFileDialog { Filter = "Metin Sözlüğü (*.txt)|*.txt", FileName = "dictionary.tr.txt" };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var count = ProjectStore.ExportXUnityDictionary(project, dialog.FileName);
            Log($"[OK] Sözlük dışa aktarıldı: {count} satır -> {dialog.FileName}");
        }
        catch (Exception ex) { Log($"[HATA] Dışa aktarma başarısız: {ex.Message}"); }
    }

    private void OnOpenEditorTabClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is null && File.Exists(ProjectPathBox.Text.Trim()))
        {
            LoadProjectIntoEditor(ProjectStore.Load(ProjectPathBox.Text.Trim()));
        }
        EditorTabItem.IsSelected = true;
    }

    // ---------- Translation Editor Tab ----------

    private TranslationProject? EnsureProjectLoaded()
    {
        if (_currentProject is not null) return _currentProject;
        var path = ProjectPathBox.Text.Trim();
        if (!File.Exists(path))
        {
            Log("[UYARI] Önce bir proje çıkarın veya 'Proje Aç (.json)' ile yükleyin.");
            return null;
        }

        var proj = ProjectStore.Load(path);
        LoadProjectIntoEditor(proj);
        return proj;
    }

    private void SaveCurrentProject()
    {
        if (_currentProject is null) return;
        var path = ProjectPathBox.Text.Trim();
        if (string.IsNullOrEmpty(path))
        {
            var dialog = new SaveFileDialog { Filter = "MonRaido Proje (*.json)|*.json", FileName = "proje.monraido.json" };
            if (dialog.ShowDialog(this) != true) return;
            path = dialog.FileName;
            ProjectPathBox.Text = path;
        }

        ProjectStore.Save(_currentProject, path);
    }

    private void LoadProjectIntoEditor(TranslationProject project)
    {
        _currentProject = project;
        UpdateProjectStats(project);
        ApplyEditorFilter();
    }

    private void ApplyEditorFilter()
    {
        if (_currentProject is null)
        {
            EntriesGrid.ItemsSource = null;
            EditorCountText.Text = "0 satır";
            return;
        }

        var query = EditorSearchBox.Text.Trim();
        var statusText = EditorStatusFilter.SelectedItem as string ?? "Tümü";

        IEnumerable<TranslationEntry> items = _currentProject.Entries;

        if (!statusText.Equals("Tümü", StringComparison.Ordinal) &&
            Enum.TryParse<TranslationStatus>(statusText, out var parsedStatus))
        {
            items = items.Where(e => e.Status == parsedStatus);
        }

        if (!string.IsNullOrEmpty(query))
        {
            items = items.Where(e =>
                e.Key.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.SourceText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (e.TranslatedText?.Contains(query, StringComparison.OrdinalIgnoreCase) == true));
        }

        _filteredEntries = items.ToList();
        EntriesGrid.ItemsSource = _filteredEntries;
        EditorCountText.Text = $"{_filteredEntries.Count} / {_currentProject.Entries.Count} satır";
    }

    private void OnEditorFilterChanged(object sender, EventArgs e) => ApplyEditorFilter();

    private void OnEditorOpenProjectClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "MonRaido Proje Dosyası Aç", Filter = "MonRaido Proje (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            ProjectPathBox.Text = dialog.FileName;
            LoadProjectIntoEditor(ProjectStore.Load(dialog.FileName));
            Log($"[OK] Proje editöre yüklendi: {dialog.FileName}");
        }
        catch (Exception ex) { Log($"[HATA] Proje açılamadı: {ex.Message}"); }
    }

    private void OnEditorSaveProjectClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is null) { Log("[UYARI] Kaydedilecek açık proje yok."); return; }
        try
        {
            SaveCurrentProject();
            UpdateProjectStats(_currentProject);
            Log($"[OK] Proje kaydedildi: {ProjectPathBox.Text}");
        }
        catch (Exception ex) { Log($"[HATA] Kaydetme başarısız: {ex.Message}"); }
    }

    private void OnEditorLoadDictionaryClick(object sender, RoutedEventArgs e)
    {
        var gameDict = _currentGame is not null
            ? Path.Combine(_currentGame.GameDirectory, "BepInEx", "config", "MonRaido", "dictionary.tr.txt")
            : string.Empty;

        string dictPath = gameDict;
        if (string.IsNullOrEmpty(dictPath) || !File.Exists(dictPath))
        {
            var dialog = new OpenFileDialog { Title = "dictionary.tr.txt Seçin", Filter = "Metin Sözlüğü (*.txt)|*.txt" };
            if (dialog.ShowDialog(this) != true) return;
            dictPath = dialog.FileName;
        }

        try
        {
            var project = new TranslationProject
            {
                ProjectName = _currentGame?.GameName ?? "Runtime Sözlük",
                SourceLanguage = SourceLangBox.Text.Trim(),
                TargetLanguage = TargetLangBox.Text.Trim()
            };
            if (_currentGame is not null) project.Game = _currentGame;

            var idx = 0;
            foreach (var rawLine in File.ReadAllLines(dictPath, Encoding.UTF8))
            {
                var line = rawLine.TrimEnd('\r', '\n');
                if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith(";", StringComparison.Ordinal))
                    continue;

                var eq = FindUnescapedEquals(line);
                if (eq <= 0) continue;

                var src = RuntimeDictionary.UnescapeAutoTranslator(line[..eq]);
                var dst = RuntimeDictionary.UnescapeAutoTranslator(line[(eq + 1)..]);
                if (src.Length == 0) continue;

                var key = $"dict:{idx++:D5}";
                project.Entries.Add(new TranslationEntry
                {
                    Id = TextHasher.CreateEntryId("dictionary.tr.txt", key),
                    Key = key,
                    SourceFile = "dictionary.tr.txt",
                    SourceText = src,
                    TranslatedText = dst,
                    SourceHash = TextHasher.ComputeSha256Hex(src),
                    Context = "runtime-dict",
                    Status = TranslationStatus.Approved
                });
            }

            LoadProjectIntoEditor(project);
            Log($"[OK] Oyun sözlüğü editöre yüklendi: {project.Entries.Count} satır ({dictPath}).");
        }
        catch (Exception ex) { Log($"[HATA] Sözlük okunamadı: {ex.Message}"); }
    }

    private void OnEditorSaveDictionaryClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is null || _currentGame is null)
        {
            Log("[UYARI] Önce proje yükleyin ve oyun klasörünü seçin.");
            return;
        }

        try
        {
            var dictPath = Path.Combine(_currentGame.GameDirectory, "BepInEx", "config", "MonRaido", "dictionary.tr.txt");
            var count = ProjectStore.ExportXUnityDictionary(_currentProject, dictPath);
            Log($"[OK] {count} satır oyun sözlüğüne yazıldı (oyun açıksa 2.5 sn içinde yenilenir!): {dictPath}");
        }
        catch (Exception ex) { Log($"[HATA] Sözlük yazılamadı: {ex.Message}"); }
    }

    private void OnEditorSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _syncingDetail = true;
        try
        {
            if (EntriesGrid.SelectedItem is TranslationEntry entry)
            {
                DetailSourceBox.Text = entry.SourceText;
                DetailTargetBox.Text = entry.TranslatedText ?? string.Empty;
            }
            else
            {
                DetailSourceBox.Text = string.Empty;
                DetailTargetBox.Text = string.Empty;
            }
        }
        finally
        {
            _syncingDetail = false;
        }
    }

    private void OnDetailTargetChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingDetail || EntriesGrid.SelectedItem is not TranslationEntry entry) return;
        entry.TranslatedText = DetailTargetBox.Text;
        entry.Status = string.IsNullOrWhiteSpace(entry.TranslatedText)
            ? TranslationStatus.Untranslated
            : TranslationStatus.Approved;
        entry.UpdatedAt = DateTimeOffset.UtcNow;
        EntriesGrid.Items.Refresh();
        if (_currentProject is not null) UpdateProjectStats(_currentProject);
    }

    private void OnEditorCellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.Row.Item is not TranslationEntry entry) return;
        Dispatcher.BeginInvoke(() =>
        {
            entry.Status = string.IsNullOrWhiteSpace(entry.TranslatedText)
                ? TranslationStatus.Untranslated
                : TranslationStatus.Approved;
            entry.UpdatedAt = DateTimeOffset.UtcNow;
            _syncingDetail = true;
            if (ReferenceEquals(EntriesGrid.SelectedItem, entry))
            {
                DetailTargetBox.Text = entry.TranslatedText ?? string.Empty;
            }
            _syncingDetail = false;
            if (_currentProject is not null) UpdateProjectStats(_currentProject);
        });
    }

    private void OnEditorApproveSelectedClick(object sender, RoutedEventArgs e)
    {
        if (EntriesGrid.SelectedItem is not TranslationEntry entry) return;
        entry.Status = TranslationStatus.Approved;
        entry.UpdatedAt = DateTimeOffset.UtcNow;
        EntriesGrid.Items.Refresh();
        if (_currentProject is not null) UpdateProjectStats(_currentProject);
    }

    private void OnEditorIgnoreSelectedClick(object sender, RoutedEventArgs e)
    {
        if (EntriesGrid.SelectedItem is not TranslationEntry entry) return;
        entry.Status = TranslationStatus.Ignored;
        entry.UpdatedAt = DateTimeOffset.UtcNow;
        EntriesGrid.Items.Refresh();
        if (_currentProject is not null) UpdateProjectStats(_currentProject);
    }

    private void OnEditorApproveAllClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is null) return;
        var count = 0;
        foreach (var entry in _currentProject.Entries)
        {
            if (entry.Status == TranslationStatus.MachineTranslated && !string.IsNullOrWhiteSpace(entry.TranslatedText))
            {
                entry.Status = TranslationStatus.Approved;
                count++;
            }
        }
        EntriesGrid.Items.Refresh();
        UpdateProjectStats(_currentProject);
        Log($"[OK] {count} makine çevirisi satırı onaylandı.");
    }

    private void OnEditorApplyGlossaryClick(object sender, RoutedEventArgs e)
    {
        var project = EnsureProjectLoaded();
        if (project is null) return;

        var updated = DefaultGameGlossary.ApplyExactMatches(project, project.Glossary, overwriteMachineTranslated: true);
        EntriesGrid.Items.Refresh();
        UpdateProjectStats(project);
        ApplyEditorFilter();
        Log($"[OK] Oyun terimleri sözlüğü uygulandı: {updated} satır doğal Türkçeyle güncellendi ve onaylandı.");
    }

    private void OnEditorQualityCheckClick(object sender, RoutedEventArgs e)
    {
        var project = EnsureProjectLoaded();
        if (project is null) return;

        var report = TranslationQualityChecker.Audit(project, markIssuesAsNeedsReview: true);
        UpdateProjectStats(project);

        if (report.IssueCount == 0)
        {
            Log($"[KALİTE OK] {report.CheckedCount} çevrilmiş satır denetlendi — 0 sorun bulundu!");
        }
        else
        {
            Log($"[KALİTE] {report.CheckedCount} satır denetlendi — {report.IssueCount} şüpheli satır 'NeedsReview' işaretlendi.");
            foreach (var issue in report.Issues.Take(10))
            {
                Log($"  - {issue.Key}: {issue.Reason}");
            }
            EditorStatusFilter.SelectedItem = "NeedsReview";
        }

        ApplyEditorFilter();
    }

    private void OnExportPatchZipClick(object sender, RoutedEventArgs e)
    {
        var project = EnsureProjectLoaded();
        if (project is null || _currentGame is null)
        {
            Log("[UYARI] Paylaşılabilir yama üretmek için oyun analiz edilmiş ve proje yüklü olmalı.");
            return;
        }

        var safeName = string.Concat(_currentGame.GameName.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_');
        var dialog = new SaveFileDialog
        {
            Title = "Paylaşılabilir Türkçe Yama Paketi Kaydet",
            Filter = "Türkçe Yama ZIP (*.zip)|*.zip",
            FileName = $"{safeName}_TR_Yama_v1.0.zip"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var gameDir = _currentGame.GameDirectory;
            var files = new List<(string Source, string Relative)>();

            // Include every patched file recorded by source file entries in the project.
            var relSources = project.Entries
                .Select(en => en.SourceFile)
                .Where(s => !string.IsNullOrWhiteSpace(s) && !s.StartsWith("runtime/", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var rel in relSources)
            {
                var full = Path.Combine(gameDir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(full))
                {
                    files.Add((full, rel));

                    // If it's an Addressables bundle, automatically include catalog.json too!
                    if (full.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))
                    {
                        var catalog = AddressablesCatalogPatcher.FindCatalogJsonForBundle(full);
                        if (catalog is not null && File.Exists(catalog))
                        {
                            var catRel = Path.GetRelativePath(gameDir, catalog).Replace('\\', '/');
                            if (!files.Any(f => f.Relative.Equals(catRel, StringComparison.OrdinalIgnoreCase)))
                            {
                                files.Add((catalog, catRel));
                            }
                        }
                    }
                }
            }

            // Include runtime dictionary if present (never include runtime_settings.ini with API keys!).
            var dictFull = Path.Combine(gameDir, "BepInEx", "config", "MonRaido", "dictionary.tr.txt");
            if (File.Exists(dictFull) && !files.Any(f => f.Relative.EndsWith("dictionary.tr.txt", StringComparison.OrdinalIgnoreCase)))
            {
                files.Add((dictFull, "BepInEx/config/MonRaido/dictionary.tr.txt"));
            }

            if (files.Count == 0)
            {
                Log("[UYARI] Pakete eklenecek yamalı dosya bulunamadı. Önce 'Bundle'ı Paketle' veya 'Oyuna Yedekli Uygula' çalıştırın.");
                return;
            }

            var result = PatchPackageExporter.ExportZip(project, dialog.FileName, files, patchVersion: "1.0.0", author: "MonRaido Game Translator");
            Log($"[OK] Paylaşılabilir yama hazır ({result.FilesIncluded} dosya, %{result.CompletionPercent:F1}): {result.ZipPath}");
            SetStatus("Yama paketi hazır", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] Yama paketi oluşturulamadı: {ex.Message}");
        }
    }

    private async void OnEditorRetranslateRowClick(object sender, RoutedEventArgs e)
    {
        if (EntriesGrid.SelectedItem is not TranslationEntry entry) return;
        var settings = BuildSettingsFromUi();
        if (settings.Engine == RuntimeEngineKind.Offline)
        {
            Log("[UYARI] Yeniden çevirmek için 'Çeviri Motoru' sekmesinden çevrimiçi/yerel bir motor seçin.");
            return;
        }

        try
        {
            SetStatus("Satır çevriliyor...", "#F59E0B");
            var result = await Task.Run(() => RuntimeTranslator.Translate(entry.SourceText, settings));
            if (!string.IsNullOrWhiteSpace(result))
            {
                entry.TranslatedText = result;
                entry.Status = TranslationStatus.MachineTranslated;
                entry.UpdatedAt = DateTimeOffset.UtcNow;
                _syncingDetail = true;
                DetailTargetBox.Text = result;
                _syncingDetail = false;
                EntriesGrid.Items.Refresh();
                if (_currentProject is not null) UpdateProjectStats(_currentProject);
                Log($"[OK] Yeniden çevrildi ({settings.Engine}): {entry.Key}");
            }
            SetStatus("Hazır", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] Satır çevrilemedi: {ex.Message}");
            SetStatus("Hata", "#EF4444");
        }
    }

    private static int FindUnescapedEquals(string line)
    {
        var backslashes = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\') { backslashes++; continue; }
            if (line[i] == '=' && backslashes % 2 == 0) return i;
            backslashes = 0;
        }
        return -1;
    }

    private void UpdateProjectStats(TranslationProject project)
    {
        var total = project.Entries.Count;
        var approved = project.Entries.Count(e => e.Status == TranslationStatus.Approved);
        var machine = project.Entries.Count(e => e.Status == TranslationStatus.MachineTranslated);
        var review = project.Entries.Count(e => e.Status == TranslationStatus.NeedsReview);
        var untranslated = project.Entries.Count(e => e.Status == TranslationStatus.Untranslated);
        var pct = total > 0 ? (double)(approved + machine) / total * 100.0 : 0.0;

        ProjectStatsText.Text =
            $"Proje: {project.ProjectName}  |  Toplam: {total}  |  Onaylı: {approved}  |  Makine: {machine}  |  İnceleme: {review}  |  Kalan: {untranslated}  |  İlerleme: %{pct:F1}";
    }

    private void SetStatus(string text, string hexColor)
    {
        StatusBadge.Text = text;
        StatusBadge.Foreground = (SolidColorBrush)new BrushConverter().ConvertFromString(hexColor)!;
    }

    private void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        LogBox.AppendText(line);
        LogBox.ScrollToEnd();
    }

    private async void OnUeListLocresClick(object sender, RoutedEventArgs e)
    {
        if (_currentUnrealInfo is null)
        {
            Log("[UYARI] Önce bir Unreal Engine oyunu seçip analiz edin.");
            return;
        }

        try
        {
            SetStatus(".locres aranıyor...", "#F59E0B");
            var ue = _currentUnrealInfo;
            var aes = UeAesKeyBox.Text.Trim();
            var list = await Task.Run(() => _unrealPakReader.ListLocresFiles(ue.PaksDirectory, ue.BaseInfo.EngineVersion, aes, includeEngine: false));
            _cachedUeLocresPaths = list.ToList();
            UeLocresCombo.ItemsSource = list;
            if (list.Count > 0)
            {
                UeLocresCombo.SelectedIndex = 0;
                RefreshUeTargetCultures(list[0]);
                Log($"[UE] {list.Count} adet oyun .locres dosyası bulundu (<Oyun>/Content/Localization/).");
            }
            else
            {
                RefreshUeTargetCultures(null);
                Log("[UE UYARI] <Oyun>/Content/Localization/ altında .locres bulunamadı (metinler StringTable / DataTable / Blueprint içinde olabilir).");
            }
            SetStatus("Hazır", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] .locres listelenemedi (şifreliyse AES Key girin): {ex.Message}");
            SetStatus("Hata", "#EF4444");
        }
    }

    private async void OnUeExtractLocresClick(object sender, RoutedEventArgs e)
    {
        if (_currentUnrealInfo is null) { Log("[UYARI] Önce bir Unreal oyunu analiz edin."); return; }
        var internalPath = UeLocresCombo.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(internalPath)) { Log("[UYARI] Önce 'Locres Listele' ile bir .locres seçin."); return; }

        try
        {
            SetStatus(".locres çıkarılıyor...", "#F59E0B");
            var ue = _currentUnrealInfo;
            var aes = UeAesKeyBox.Text.Trim();
            var projPath = ProjectPathBox.Text.Trim();
            if (string.IsNullOrEmpty(projPath))
            {
                projPath = Path.Combine(AppContext.BaseDirectory, "projects", $"{ue.BaseInfo.GameName}.monraido.json");
                ProjectPathBox.Text = projPath;
            }

            var project = File.Exists(projPath)
                ? ProjectStore.Load(projPath)
                : new TranslationProject { ProjectName = ue.BaseInfo.GameName, SourceLanguage = SourceLangBox.Text.Trim(), TargetLanguage = TargetLangBox.Text.Trim() };
            project.Game = ue.BaseInfo;

            var entries = await Task.Run(() => _unrealPakReader.ExtractLocresEntries(ue.PaksDirectory, internalPath, ue.BaseInfo.EngineVersion, aes));
            var merge = ProjectStore.MergeEntries(project, entries);
            ProjectStore.Save(project, projPath);
            LoadProjectIntoEditor(project);
            Log($"[UE OK] {entries.Count} satır çıkarıldı ({internalPath}) — Yeni: {merge.Added}, Korunan: {merge.PreservedTranslations}");
            SetStatus("Hazır", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] .locres çıkarılamadı: {ex.Message}");
            SetStatus("Hata", "#EF4444");
        }
    }

    private async void OnUeListFontsClick(object sender, RoutedEventArgs e)
    {
        if (_currentUnrealInfo is null) { Log("[UYARI] Önce bir Unreal oyunu analiz edin."); return; }

        try
        {
            SetStatus(".ufont aranıyor...", "#F59E0B");
            var ue = _currentUnrealInfo;
            var aes = UeAesKeyBox.Text.Trim();
            var fonts = await Task.Run(() => _unrealPakReader.ListUfontFiles(ue.PaksDirectory, ue.BaseInfo.EngineVersion, aes));
            UeTargetFontCombo.ItemsSource = fonts;
            if (fonts.Count > 0)
            {
                UeTargetFontCombo.SelectedIndex = 0;
                Log($"[UE] {fonts.Count} adet .ufont bulundu (Content/Fonts en üstte).");
            }
            else
            {
                Log("[UE UYARI] Pak içinde .ufont bulunamadı.");
            }
            SetStatus("Hazır", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] Fontlar listelenemedi: {ex.Message}");
            SetStatus("Hata", "#EF4444");
        }
    }

    private void OnUeBrowseSourceFontClick(object sender, RoutedEventArgs e)
    {
        var unrealFontsDir = Path.Combine(_cacheDirectory, "UnrealFonts");
        Directory.CreateDirectory(unrealFontsDir);

        var dialog = new OpenFileDialog
        {
            Title = "Türkçe Destekli Font Seçin (.ufont / .ttf / .otf)",
            InitialDirectory = unrealFontsDir,
            Filter = "Font Dosyaları (*.ufont;*.ttf;*.otf)|*.ufont;*.ttf;*.otf|Tüm Dosyalar (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) == true)
        {
            UeSourceFontBox.Text = dialog.FileName;
        }
    }

    private void OnUeLocresSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshUeTargetCultures(UeLocresCombo.SelectedItem as string);
    }

    private void RefreshUeTargetCultures(string? selectedLocresPath)
    {
        var choices = new List<UeCultureChoice>();
        var sourceCulture = selectedLocresPath is null
            ? null
            : UnrealLocresPipeline.ExtractCultureFromLocresPath(selectedLocresPath);
        choices.Add(new UeCultureChoice(
            sourceCulture is null ? "Orijinal (değiştirme)" : $"Orijinal ({sourceCulture})",
            null));

        if (!string.IsNullOrWhiteSpace(selectedLocresPath) && _cachedUeLocresPaths.Count > 0)
        {
            var selectedTarget = UnrealLocresPipeline.ExtractLocalizationTarget(selectedLocresPath);
            var cultures = _cachedUeLocresPaths
                .Where(p =>
                    selectedTarget is null ||
                    string.Equals(UnrealLocresPipeline.ExtractLocalizationTarget(p), selectedTarget, StringComparison.OrdinalIgnoreCase))
                .Select(UnrealLocresPipeline.ExtractCultureFromLocresPath)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase);

            foreach (var code in cultures)
            {
                choices.Add(new UeCultureChoice(code!, code));
            }
        }

        UeTargetCultureCombo.ItemsSource = choices;
        UeTargetCultureCombo.SelectedIndex = 0;
    }

    private async void OnUeBuildPakClick(object sender, RoutedEventArgs e)
    {
        if (_currentUnrealInfo is null) { Log("[UYARI] Önce bir Unreal oyunu analiz edin."); return; }
        var project = EnsureProjectLoaded();
        if (project is null) return;

        var selectedCulture = (UeTargetCultureCombo.SelectedItem as UeCultureChoice)?.CultureCode;

        Dictionary<string, string>? fontOverrides = null;
        if (UeEnableFontOverrideCheck.IsChecked == true)
        {
            var targetUfont = UeTargetFontCombo.SelectedItem as string;
            var sourceFont = UeSourceFontBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(targetUfont) || !File.Exists(sourceFont))
            {
                Log("[UYARI] Font override açık ama hedef .ufont veya kaynak font dosyası seçili değil.");
                return;
            }

            fontOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [targetUfont] = sourceFont
            };
        }

        try
        {
            SetStatus("~mods .pak üretiliyor...", "#F59E0B");
            var gameDir = _currentUnrealInfo.BaseInfo.GameDirectory;
            var aes = UeAesKeyBox.Text.Trim();
            var result = await Task.Run(() => _unrealPipeline.BuildModsPak(
                project,
                gameDir,
                aesKeyHex: aes,
                fontOverrides: fontOverrides,
                overrideCulture: selectedCulture));
            var cultureNote = string.IsNullOrWhiteSpace(selectedCulture) ? string.Empty : $" | Hedef dil: {selectedCulture}";
            var fontNote = fontOverrides is null ? string.Empty : $" | Font override: {fontOverrides.Keys.First()}";
            Log($"[UE OK] Yama .pak üretildi ({result.FilesPatched} dosya, {result.EntriesApplied} satır{cultureNote}{fontNote}): {result.OutputPakPath}");
            SetStatus(".pak hazır", "#22C55E");
        }
        catch (Exception ex)
        {
            Log($"[HATA] .pak üretilemedi: {ex.Message}");
            SetStatus("Hata", "#EF4444");
        }
    }

    private void OnUeRemovePakClick(object sender, RoutedEventArgs e)
    {
        if (_currentUnrealInfo is null) { Log("[UYARI] Önce bir Unreal oyunu analiz edin."); return; }
        var pakPath = Path.Combine(_currentUnrealInfo.ModsDirectory, "zzz_MonRaido_TR_P.pak");
        if (File.Exists(pakPath))
        {
            File.Delete(pakPath);
            Log($"[UE OK] Yama .pak kaldırıldı: {pakPath}");
        }
        else
        {
            Log("Kaldırılacak zzz_MonRaido_TR_P.pak bulunamadı.");
        }
    }

    // ---------- Manual AI Batch Copy/Paste (Gemini / ChatGPT) ----------

    private void OnManualAiSepPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ManualAiSeparatorBox is null) return;
        var preset = ManualAiSepPresetCombo.SelectedItem as string;
        if (!string.IsNullOrEmpty(preset) && !string.Equals(preset, "Özel", StringComparison.Ordinal))
        {
            ManualAiSeparatorBox.Text = preset;
        }
    }

    private void OnManualAiBuildChunksClick(object sender, RoutedEventArgs e)
    {
        var project = EnsureProjectLoaded();
        if (project is null) return;

        if (!int.TryParse(ManualAiMaxCharsBox.Text.Trim(), out var maxChars) || maxChars < 200)
        {
            maxChars = 4000;
            ManualAiMaxCharsBox.Text = "4000";
        }

        var separator = string.IsNullOrWhiteSpace(ManualAiSeparatorBox.Text) ? "---" : ManualAiSeparatorBox.Text;
        _manualAiOptions = new ManualAiBatchOptions
        {
            MaxCharacters = maxChars,
            Separator = separator,
            IncludeNumbers = ManualAiNumberedCheck.IsChecked == true,
            IncludePromptHeader = ManualAiPromptCheck.IsChecked == true,
            EscapeNewlines = ManualAiEscapeNewlinesCheck.IsChecked == true,
            SourceLanguage = string.IsNullOrWhiteSpace(SourceLangBox.Text) ? project.SourceLanguage : SourceLangBox.Text.Trim(),
            TargetLanguage = string.IsNullOrWhiteSpace(TargetLangBox.Text) ? project.TargetLanguage : TargetLangBox.Text.Trim()
        };

        var filter = ManualAiFilterCombo.SelectedItem as string ?? "Çevrilmemiş";
        IEnumerable<TranslationEntry> source = filter switch
        {
            "Çevrilmemiş" => project.Entries.Where(x => x.Status == TranslationStatus.Untranslated && !string.IsNullOrWhiteSpace(x.SourceText)),
            "Çevrilmemiş + Makine" => project.Entries.Where(x => (x.Status == TranslationStatus.Untranslated || x.Status == TranslationStatus.MachineTranslated) && !string.IsNullOrWhiteSpace(x.SourceText)),
            "İncelemede" => project.Entries.Where(x => x.Status == TranslationStatus.NeedsReview && !string.IsNullOrWhiteSpace(x.SourceText)),
            _ => project.Entries.Where(x => x.Status != TranslationStatus.Ignored && !string.IsNullOrWhiteSpace(x.SourceText))
        };

        var list = source.ToList();
        if (list.Count == 0)
        {
            _manualAiChunks = [];
            ManualAiChunkCombo.ItemsSource = null;
            ManualAiSourceBox.Clear();
            ManualAiStatsText.Text = "0 parça";
            ManualAiResultText.Foreground = System.Windows.Media.Brushes.Orange;
            ManualAiResultText.Text = $"'{filter}' filtresine uyan satır bulunamadı.";
            return;
        }

        _manualAiChunks = ManualAiBatchHelper.BuildChunks(list, _manualAiOptions).ToList();
        RefreshManualAiChunkCombo(selectIndex: 0);
        ManualAiResultText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(134, 239, 172));
        ManualAiResultText.Text = $"{list.Count} satır, {_manualAiChunks.Count} parçaya bölündü (limit: {maxChars} krk, ayraç: '{separator}').";
        Log($"[ELLE AI] {list.Count} satır -> {_manualAiChunks.Count} parça (limit: {maxChars}, ayraç: '{separator}').");
    }

    private void RefreshManualAiChunkCombo(int selectIndex)
    {
        var choices = _manualAiChunks
            .Select(c => new ManualAiChunkChoice(
                $"Parça {c.Index} / {_manualAiChunks.Count} — {c.Entries.Count} satır ({c.CharacterCount} krk) [{(c.IsImported ? "Aktarıldı" : "Bekliyor")}]",
                c))
            .ToList();

        ManualAiChunkCombo.ItemsSource = choices;
        if (choices.Count > 0)
        {
            ManualAiChunkCombo.SelectedIndex = Math.Clamp(selectIndex, 0, choices.Count - 1);
        }

        var done = _manualAiChunks.Count(c => c.IsImported);
        ManualAiStatsText.Text = $"{done} / {_manualAiChunks.Count} tamam";
    }

    private void OnManualAiChunkSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ManualAiChunkCombo.SelectedItem is ManualAiChunkChoice choice)
        {
            ManualAiSourceBox.Text = choice.Chunk.FormattedText;
        }
        else
        {
            ManualAiSourceBox.Clear();
        }

        UpdateManualAiCountPreview();
    }

    private void OnManualAiResponseTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateManualAiCountPreview();
    }

    private void UpdateManualAiCountPreview()
    {
        if (ManualAiCountCompareText is null) return;
        if (ManualAiChunkCombo.SelectedItem is not ManualAiChunkChoice choice)
        {
            ManualAiCountCompareText.Text = string.Empty;
            return;
        }

        var expected = choice.Chunk.Entries.Count;
        var sep = string.IsNullOrWhiteSpace(ManualAiSeparatorBox.Text) ? _manualAiOptions.Separator : ManualAiSeparatorBox.Text;
        var received = ManualAiBatchHelper.SplitResponseSegments(ManualAiResponseBox.Text, sep).Count;

        if (received == 0)
        {
            ManualAiCountCompareText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
            ManualAiCountCompareText.Text = $"Beklenen: {expected} | Gelen: 0";
        }
        else if (received == expected)
        {
            ManualAiCountCompareText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(134, 239, 172));
            ManualAiCountCompareText.Text = $"Beklenen: {expected} | Gelen: {received} ✓ EŞİT";
        }
        else
        {
            ManualAiCountCompareText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(252, 165, 165));
            ManualAiCountCompareText.Text = $"Beklenen: {expected} | Gelen: {received} ✕ UYUŞMUYOR";
        }
    }

    private void OnManualAiPrevChunkClick(object sender, RoutedEventArgs e)
    {
        if (ManualAiChunkCombo.Items.Count == 0) return;
        if (ManualAiChunkCombo.SelectedIndex > 0)
        {
            ManualAiChunkCombo.SelectedIndex--;
        }
    }

    private void OnManualAiNextChunkClick(object sender, RoutedEventArgs e)
    {
        if (ManualAiChunkCombo.Items.Count == 0) return;
        if (ManualAiChunkCombo.SelectedIndex < ManualAiChunkCombo.Items.Count - 1)
        {
            ManualAiChunkCombo.SelectedIndex++;
        }
    }

    private void OnManualAiCopyChunkClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ManualAiSourceBox.Text))
        {
            Log("[UYARI] Önce 'Parçaları Oluştur' butonuna tıklayın.");
            return;
        }

        Clipboard.SetText(ManualAiSourceBox.Text);
        var idx = (ManualAiChunkCombo.SelectedItem as ManualAiChunkChoice)?.Chunk.Index ?? 0;
        ManualAiResultText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(147, 197, 253));
        ManualAiResultText.Text = $"Parça {idx} panoya kopyalandı ({ManualAiSourceBox.Text.Length} krk). Gemini veya ChatGPT'ye yapıştırın.";
    }

    private void OnManualAiPasteResponseClick(object sender, RoutedEventArgs e)
    {
        if (Clipboard.ContainsText())
        {
            ManualAiResponseBox.Text = Clipboard.GetText();
        }
    }

    private void OnManualAiImportChunkClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is null)
        {
            Log("[UYARI] Yüklü proje yok.");
            return;
        }

        if (ManualAiChunkCombo.SelectedItem is not ManualAiChunkChoice choice)
        {
            Log("[UYARI] Önce 'Parçaları Oluştur' ile bir parça seçin.");
            return;
        }

        var status = ManualAiTargetStatusCombo.SelectedItem is TranslationStatus st
            ? st
            : TranslationStatus.NeedsReview;
        var currentIndex = ManualAiChunkCombo.SelectedIndex;
        var res = ManualAiBatchHelper.ParseAndApply(choice.Chunk, ManualAiResponseBox.Text, _manualAiOptions, status);

        if (!res.Succeeded)
        {
            ManualAiResultText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(252, 165, 165));
            ManualAiResultText.Text = res.Message;
            Log($"[ELLE AI UYARI] {res.Message}");
            return;
        }

        SaveCurrentProject();
        UpdateProjectStats(_currentProject);
        ApplyEditorFilter();

        var warnText = res.PlaceholderWarnings.Count > 0
            ? $" | Yer tutucu uyarısı ({res.PlaceholderWarnings.Count}): {string.Join("; ", res.PlaceholderWarnings.Take(3))}"
            : string.Empty;
        ManualAiResultText.Foreground = res.MissingNumbers.Count == 0 && res.PlaceholderWarnings.Count == 0
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(134, 239, 172))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(252, 211, 77));
        ManualAiResultText.Text = res.Message + warnText;
        Log($"[ELLE AI OK] {res.Message}{warnText}");

        var nextIndex = currentIndex;
        if (ManualAiAutoAdvanceCheck.IsChecked == true && currentIndex < _manualAiChunks.Count - 1)
        {
            nextIndex = currentIndex + 1;
            ManualAiResponseBox.Clear();
        }

        RefreshManualAiChunkCombo(selectIndex: nextIndex);
    }

    // ---------- GitHub App & Mod Profiles Updater ----------

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        await CheckUpdatesCoreAsync(silentIfUpToDate: false);
    }

    private async Task CheckUpdatesCoreAsync(bool silentIfUpToDate)
    {
        var repo = UpdaterRepoBox.Text.Trim();
        _updaterConfig.GitHubRepo = repo;
        if (!string.IsNullOrEmpty(repo))
        {
            try { GitHubUpdateService.SaveConfig(_updaterConfig); } catch { /* ignore */ }
        }

        if (!silentIfUpToDate)
        {
            SetStatus("Güncelleme kontrol ediliyor...", "#F59E0B");
        }

        var check = await GitHubUpdateService.CheckLatestReleaseAsync(_updaterConfig, _appVersion);
        _latestRelease = check.LatestRelease;

        UpdateProfilesButton.IsEnabled = check.ProfilesAssetAvailable;
        OpenReleasePageButton.IsEnabled = !string.IsNullOrWhiteSpace(check.LatestRelease?.HtmlUrl);

        if (!check.Succeeded)
        {
            UpdaterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(252, 211, 77));
            UpdaterStatusText.Text = check.Message;
            if (!silentIfUpToDate)
            {
                Log($"[GÜNCELLEME] {check.Message}");
                SetStatus("Hazır", "#22C55E");
            }
            return;
        }

        if (check.AppUpdateAvailable)
        {
            UpdaterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(134, 239, 172));
            UpdaterStatusText.Text = check.Message;
            Log($"[GÜNCELLEME] {check.Message}");
            SetStatus($"Yeni: {check.LatestRelease?.TagName}", "#22C55E");
        }
        else
        {
            UpdaterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253));
            UpdaterStatusText.Text = check.Message;
            if (!silentIfUpToDate)
            {
                Log($"[GÜNCELLEME] {check.Message}");
                SetStatus("Güncel", "#22C55E");
            }
        }
    }

    private async void OnUpdateProfilesFromGitHubClick(object sender, RoutedEventArgs e)
    {
        if (_latestRelease is null || string.IsNullOrWhiteSpace(_latestRelease.ProfilesZipUrl))
        {
            Log("[UYARI] Önce 'Güncelleme Kontrol Et' ile mod profili paketi bulun.");
            return;
        }

        try
        {
            SetStatus("Profiller indiriliyor...", "#F59E0B");
            UpdateProfilesButton.IsEnabled = false;
            var res = await GitHubUpdateService.DownloadAndInstallProfilesAsync(_latestRelease, _profilesRoot, _appVersion);
            if (!res.Succeeded)
            {
                UpdaterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 165));
                UpdaterStatusText.Text = res.Message;
                Log($"[HATA] {res.Message}");
                SetStatus("Hata", "#EF4444");
                return;
            }

            LoadProfilesCatalog();
            if (_currentGame is not null)
            {
                var resolution = ModProfileResolver.Resolve(_currentGame, _allProfiles);
                if (resolution.Primary is not null)
                {
                    ProfileCombo.SelectedItem = resolution.Primary;
                    UpdateProfileCard(resolution.Primary);
                }
            }

            UpdaterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(134, 239, 172));
            UpdaterStatusText.Text = res.Message;
            Log($"[GÜNCELLEME OK] {res.Message}");
            SetStatus("Profiller güncel", "#22C55E");
        }
        finally
        {
            UpdateProfilesButton.IsEnabled = !string.IsNullOrWhiteSpace(_latestRelease?.ProfilesZipUrl);
        }
    }

    private void OnOpenReleasePageClick(object sender, RoutedEventArgs e)
    {
        var url = _latestRelease?.HtmlUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
    }

    private void OnClearLogClick(object sender, RoutedEventArgs e) => LogBox.Clear();
}
