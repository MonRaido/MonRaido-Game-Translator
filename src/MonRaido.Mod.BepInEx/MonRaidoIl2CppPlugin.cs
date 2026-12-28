/*
 * MonRaido.Mod.BepInEx - IL2CPP Runtime Hook Plugin v0.4.0
 *
 * Features:
 *   - Hooks TMPro.TMP_Text (set_text / SetText), TextMeshProUGUI/TextMeshPro OnEnable,
 *     UnityEngine.UI.Text (set_text / OnEnable), and UnityEngine.UIElements.TextElement.set_text
 *   - In-game IMGUI overlay UI (F8 / Alt+T) with live engine switching
 *   - Multi-engine async background queue:
 *       Offline | NLLB Local Docker (:7860) | Google Free | OpenAI/Gemini/Ollama | DeepL
 *   - Auto script detection for NLLB (Cyrillic -> rus_Cyrl, Latin -> eng_Latn, etc.)
 *   - Live on-screen component refresh when background translations finish
 *   - Lazy fallback TMP font bundle loading (Unity 6 safe LoadFromMemory with static pin)
 */

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.UIElements;

namespace MonRaido.Mod.BepInEx;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public sealed class MonRaidoIl2CppPlugin : BasePlugin
{
    public const string PluginGuid = "com.monraido.gametranslator.il2cpp";
    public const string PluginName = "MonRaido Game Translator (IL2CPP)";
    public const string PluginVersion = "0.4.4";

    private static readonly RuntimeDictionary Dictionary = new();
    private static readonly ConcurrentQueue<string> TranslationQueue = new();
    private static readonly ConcurrentDictionary<string, byte> InFlight = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte> ProcessedNoChange = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, DateTime> FailedBackoff = new(StringComparer.Ordinal);
    private static readonly List<WeakReference<TMP_Text>> TrackedTmpTexts = new();
    private static readonly List<WeakReference<Text>> TrackedLegacyTexts = new();
    private static readonly Dictionary<IntPtr, string> OriginalTextByPtr = new();
    private static readonly object TrackLock = new();

    private static ManualLogSource? _log;
    private static string _settingsPath = string.Empty;
    private static string _missingStringsPath = string.Empty;
    private static string _fallbackBundlePath = string.Empty;
    private static bool _isApplying;
    private static bool _fallbackLoadAttempted;
    private static bool _fallbackRegistered;
    private static bool _refreshPending;
    private static bool _showTranslation = true;
    private static bool _workerRunning;
    private static TMP_FontAsset? _fallbackFontAsset;
    private static Il2CppStructArray<byte>? _pinnedBundleBytes;
    private static int _translatedHits;
    private static int _missingHits;
    private static int _apiRequests;
    private static int _activeHooks;
    private static string _lastStatus = "Hazır";
    private static string _networkWarning = string.Empty;
    private static bool _networkWarningLogged;

    private Harmony? _harmony;
    private Thread? _workerThread;
    private Timer? _reloadTimer;

    public static RuntimeSettings Settings { get; private set; } = new();
    public static string SettingsPath => _settingsPath;
    public static bool ShowTranslation => _showTranslation;
    public static int ActiveHookCount => _activeHooks;
    public static int DictionaryCount => Dictionary.Count;
    public static int TranslatedHits => _translatedHits;
    public static int ApiRequestCount => _apiRequests;
    public static int QueueCount => TranslationQueue.Count;
    public static string LastStatus => _lastStatus;
    public static string NetworkWarning => _networkWarning;

    public static void ClearNetworkWarning()
    {
        _networkWarning = string.Empty;
        _networkWarningLogged = false;
    }

    public override void Load()
    {
        _log = Log;
        var configDir = Path.Combine(Paths.ConfigPath, "MonRaido");
        Directory.CreateDirectory(configDir);

        _settingsPath = Path.Combine(configDir, "runtime_settings.ini");
        var dictPath = Path.Combine(configDir, "dictionary.tr.txt");
        _missingStringsPath = Path.Combine(configDir, "missing_strings.txt");
        _fallbackBundlePath = Path.Combine(configDir, "fallback_tmp_font.bundle");

        Settings = RuntimeSettings.Load(_settingsPath);
        if (!File.Exists(_settingsPath))
        {
            Settings.Save(_settingsPath);
        }

        var loaded = Dictionary.LoadFromAutoTranslatorTxt(dictPath);
        _log.LogInfo($"MonRaido IL2CPP v{PluginVersion} | Engine={Settings.Engine} | AutoTranslate={Settings.AutoTranslate} | Loaded={loaded}");

        _harmony = new Harmony(PluginGuid);
        var hooked = 0;

        hooked += TryPatchSetter(_harmony, typeof(TMP_Text), "text");
        hooked += TryPatchMethod(_harmony, typeof(TMP_Text), "SetText", new[] { typeof(string), typeof(bool) }, nameof(SetTextPrefix));
        hooked += TryPatchMethod(_harmony, typeof(TMP_Text), "SetText", new[] { typeof(string) }, nameof(SetTextPrefix));
        hooked += TryPatchSetter(_harmony, typeof(Text), "text");
        hooked += TryPatchSetter(_harmony, typeof(TextElement), "text");
        hooked += TryPatchMethod(_harmony, typeof(TextMeshProUGUI), "OnEnable", Type.EmptyTypes, nameof(TmpOnEnablePostfix), isPostfix: true);
        hooked += TryPatchMethod(_harmony, typeof(TextMeshPro), "OnEnable", Type.EmptyTypes, nameof(TmpOnEnablePostfix), isPostfix: true);
        hooked += TryPatchMethod(_harmony, typeof(Text), "OnEnable", Type.EmptyTypes, nameof(LegacyTextOnEnablePostfix), isPostfix: true);
        _activeHooks = hooked;
        _log.LogInfo($"MonRaido IL2CPP active hooks: {hooked}");

        if (Settings.LoadFallbackFont && File.Exists(_fallbackBundlePath))
        {
            _log.LogInfo($"Fallback TMP font bundle queued for lazy load: {_fallbackBundlePath}");
        }

        RegisterOverlay();

        _workerRunning = true;
        _workerThread = new Thread(TranslationWorkerLoop)
        {
            IsBackground = true,
            Name = "MonRaido-TranslatorWorker"
        };
        _workerThread.Start();

        _reloadTimer = new Timer(_ =>
        {
            try
            {
                if (Dictionary.ReloadIfChanged())
                {
                    _refreshPending = true;
                    _lastStatus = $"Sözlük yenilendi ({Dictionary.Count})";
                    _log?.LogInfo($"Hot-reloaded dictionary ({Dictionary.Count} entries).");
                }
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"Hot-reload failed: {ex.Message}");
            }
        }, null, TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(2.5));

        _lastStatus = $"{Settings.Engine} hazır (F8 / Alt+T)";
    }

    public override bool Unload()
    {
        _workerRunning = false;
        _reloadTimer?.Dispose();
        _harmony?.UnpatchSelf();
        _log?.LogInfo($"MonRaido unloaded. Hits={_translatedHits}, Captured={_missingHits}");
        return true;
    }

    public static void SaveSettings()
    {
        try
        {
            Settings.Save(_settingsPath);
            _lastStatus = $"Ayarlar kaydedildi ({Settings.Engine})";
            _log?.LogInfo($"Settings saved: Engine={Settings.Engine}, Auto={Settings.AutoTranslate}, Collect={Settings.CollectMissing}");
        }
        catch (Exception ex)
        {
            _lastStatus = $"Kayıt hatası: {ex.Message}";
        }
    }

    public static void ReloadDictionaryAndRefresh()
    {
        try
        {
            var dictPath = Path.Combine(Paths.ConfigPath, "MonRaido", "dictionary.tr.txt");
            var count = Dictionary.LoadFromAutoTranslatorTxt(dictPath);
            _refreshPending = true;
            _lastStatus = $"Yenilendi ({count} satır)";
        }
        catch (Exception ex)
        {
            _lastStatus = $"Yenileme hatası: {ex.Message}";
        }
    }

    public static void ClearQueue()
    {
        while (TranslationQueue.TryDequeue(out _)) { }
        InFlight.Clear();
        ProcessedNoChange.Clear();
        FailedBackoff.Clear();
        ClearNetworkWarning();
        _lastStatus = "Kuyruk temizlendi";
    }

    public static void TriggerFullRefresh()
    {
        _refreshPending = true;
        _lastStatus = _showTranslation ? "Çeviriler yenileniyor..." : "Orijinal metinler geri yükleniyor...";
    }

    public static void ToggleTranslationMode()
    {
        _showTranslation = !_showTranslation;
        _refreshPending = true;
        _lastStatus = _showTranslation ? "Mod: ÇEVİRİ aktif" : "Mod: ORİJİNAL aktif";
        _log?.LogInfo($"Translation view toggled -> {(_showTranslation ? "TRANSLATED" : "ORIGINAL")}");
    }

    public static void TestActiveEngineAsync(Action<string> onComplete)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (Settings.Engine == RuntimeEngineKind.Offline)
                {
                    onComplete("Offline mod aktif (çeviri isteği atılmadı).");
                    return;
                }

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var result = RuntimeTranslator.Translate("Hello world", Settings);
                sw.Stop();
                ClearNetworkWarning();
                onComplete(string.IsNullOrEmpty(result)
                    ? "Boş yanıt döndü."
                    : $"OK ({sw.ElapsedMilliseconds} ms): {result}");
            }
            catch (Exception ex)
            {
                var netWarn = RuntimeTranslator.FormatNetworkBlockWarning(ex, Settings.Engine);
                if (netWarn != null)
                {
                    _networkWarning = netWarn;
                    if (!_networkWarningLogged)
                    {
                        _networkWarningLogged = true;
                        _log?.LogWarning($"{netWarn} | Detay: {ex.GetType().Name}: {ex.Message}");
                    }
                }
                onComplete($"Hata: {ex.Message}");
            }
        });
    }

    public static void FlushPendingRefreshOnMainThread()
    {
        if (!_refreshPending || _isApplying)
        {
            return;
        }

        _refreshPending = false;
        _isApplying = true;
        try
        {
            lock (TrackLock)
            {
                for (var i = TrackedTmpTexts.Count - 1; i >= 0; i--)
                {
                    if (!TrackedTmpTexts[i].TryGetTarget(out var tmp) || tmp == null)
                    {
                        TrackedTmpTexts.RemoveAt(i);
                        continue;
                    }

                    try
                    {
                        var current = tmp.text;
                        if (_showTranslation)
                        {
                            if (Dictionary.TryTranslate(current, out var translated))
                            {
                                OriginalTextByPtr[tmp.Pointer] = current;
                                tmp.text = translated;
                                _translatedHits++;
                            }
                        }
                        else
                        {
                            if (OriginalTextByPtr.TryGetValue(tmp.Pointer, out var exactOriginal))
                            {
                                if (!string.Equals(current, exactOriginal, StringComparison.Ordinal))
                                {
                                    tmp.text = exactOriginal;
                                }
                            }
                            else if (Dictionary.TryGetOriginal(current, out var reverseOriginal))
                            {
                                tmp.text = reverseOriginal;
                            }
                        }
                    }
                    catch
                    {
                        OriginalTextByPtr.Remove(tmp.Pointer);
                        TrackedTmpTexts.RemoveAt(i);
                    }
                }

                for (var i = TrackedLegacyTexts.Count - 1; i >= 0; i--)
                {
                    if (!TrackedLegacyTexts[i].TryGetTarget(out var legacy) || legacy == null)
                    {
                        TrackedLegacyTexts.RemoveAt(i);
                        continue;
                    }

                    try
                    {
                        var current = legacy.text;
                        if (_showTranslation)
                        {
                            if (Dictionary.TryTranslate(current, out var translated))
                            {
                                OriginalTextByPtr[legacy.Pointer] = current;
                                legacy.text = translated;
                                _translatedHits++;
                            }
                        }
                        else
                        {
                            if (OriginalTextByPtr.TryGetValue(legacy.Pointer, out var exactOriginal))
                            {
                                if (!string.Equals(current, exactOriginal, StringComparison.Ordinal))
                                {
                                    legacy.text = exactOriginal;
                                }
                            }
                            else if (Dictionary.TryGetOriginal(current, out var reverseOriginal))
                            {
                                legacy.text = reverseOriginal;
                            }
                        }
                    }
                    catch
                    {
                        OriginalTextByPtr.Remove(legacy.Pointer);
                        TrackedLegacyTexts.RemoveAt(i);
                    }
                }
            }
        }
        finally
        {
            _isApplying = false;
        }
    }

    private void RegisterOverlay()
    {
        try
        {
            ClassInjector.RegisterTypeInIl2Cpp<MonRaidoOverlayBehaviour>();
            var go = new GameObject("MonRaidoOverlay");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<MonRaidoOverlayBehaviour>();
            _log?.LogInfo("In-game overlay ready (press F8 or Alt+T).");
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"Failed to register overlay UI: {ex.Message}");
        }
    }

    private static void TranslationWorkerLoop()
    {
        while (_workerRunning)
        {
            if (!Settings.AutoTranslate || Settings.Engine == RuntimeEngineKind.Offline)
            {
                Thread.Sleep(250);
                continue;
            }

            if (!TranslationQueue.TryDequeue(out var text))
            {
                Thread.Sleep(150);
                continue;
            }

            try
            {
                if (Dictionary.TryTranslate(text, out _) || ProcessedNoChange.ContainsKey(text))
                {
                    continue;
                }

                Interlocked.Increment(ref _apiRequests);
                var translated = RuntimeTranslator.Translate(text, Settings);
                ClearNetworkWarning();
                if (!string.IsNullOrWhiteSpace(translated) &&
                    !string.Equals(translated.Trim(), text.Trim(), StringComparison.Ordinal))
                {
                    Dictionary.AddAndPersist(text, translated);
                    _refreshPending = true;
                    _lastStatus = $"{Settings.Engine}: {ShortPreview(text)} -> {ShortPreview(translated)}";
                    if (_translatedHits < 15)
                    {
                        _log?.LogInfo($"[LIVE {Settings.Engine}] '{ShortPreview(text)}' -> '{ShortPreview(translated)}'");
                    }
                }
                else
                {
                    // Remember identical/empty results so we never re-request the same string forever.
                    ProcessedNoChange[text] = 1;
                }

                Thread.Sleep(60);
            }
            catch (Exception ex)
            {
                FailedBackoff[text] = DateTime.UtcNow.AddSeconds(20);
                var netWarn = RuntimeTranslator.FormatNetworkBlockWarning(ex, Settings.Engine);
                if (netWarn != null)
                {
                    _networkWarning = netWarn;
                    if (!_networkWarningLogged)
                    {
                        _networkWarningLogged = true;
                        _log?.LogWarning(netWarn);
                    }
                }
                _lastStatus = $"{Settings.Engine} hata: {ShortPreview(ex.Message)}";
                _log?.LogWarning($"Translate failed ({Settings.Engine}): {ex.Message}");
                // Gentle backoff when local NLLB/Ollama server is stopped.
                Thread.Sleep(1500);
            }
            finally
            {
                InFlight.TryRemove(text, out _);
            }
        }
    }

    private static string ShortPreview(string value)
    {
        var clean = value.Replace("\r", " ").Replace("\n", " ");
        return clean.Length > 36 ? clean.Substring(0, 36) + "..." : clean;
    }

    private static int TryPatchSetter(Harmony harmony, Type targetType, string propertyName)
    {
        try
        {
            var setter = AccessTools.PropertySetter(targetType, propertyName);
            if (setter == null)
            {
                return 0;
            }

            var prefix = new HarmonyMethod(typeof(MonRaidoIl2CppPlugin), nameof(TextSetterPrefix));
            harmony.Patch(setter, prefix: prefix);
            _log?.LogInfo($"Hooked {targetType.FullName}.set_{propertyName}");
            return 1;
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"Failed to hook {targetType.FullName}.set_{propertyName}: {ex.Message}");
            return 0;
        }
    }

    private static int TryPatchMethod(
        Harmony harmony,
        Type targetType,
        string methodName,
        Type[] parameterTypes,
        string patchMethodName,
        bool isPostfix = false)
    {
        try
        {
            var method = AccessTools.Method(targetType, methodName, parameterTypes);
            if (method == null)
            {
                return 0;
            }

            var patch = new HarmonyMethod(typeof(MonRaidoIl2CppPlugin), patchMethodName);
            if (isPostfix)
            {
                harmony.Patch(method, postfix: patch);
            }
            else
            {
                harmony.Patch(method, prefix: patch);
            }

            _log?.LogInfo($"Hooked {targetType.FullName}.{methodName}({parameterTypes.Length})");
            return 1;
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"Failed to hook {targetType.FullName}.{methodName}: {ex.Message}");
            return 0;
        }
    }

    private static void TextSetterPrefix(ref string value)
    {
        string? temp = value;
        if (ProcessString(ref temp) && temp != null)
        {
            value = temp;
        }
    }

    private static void SetTextPrefix(ref string sourceText)
    {
        string? temp = sourceText;
        if (ProcessString(ref temp) && temp != null)
        {
            sourceText = temp;
        }
    }

    private static void TmpOnEnablePostfix(TMP_Text __instance)
    {
        if (__instance == null || _isApplying)
        {
            return;
        }

        if (Settings.LoadFallbackFont && !_fallbackLoadAttempted && !string.IsNullOrEmpty(_fallbackBundlePath))
        {
            _fallbackLoadAttempted = true;
            TryLoadFallbackTmpFont(_fallbackBundlePath);
        }

        if (!_fallbackRegistered && _fallbackFontAsset != null)
        {
            TryRegisterFallbackFont(__instance);
        }

        TrackTmp(__instance);

        try
        {
            string? current = __instance.text;
            var origBefore = current;
            if (ProcessString(ref current) && current != null)
            {
                if (!string.IsNullOrEmpty(origBefore))
                {
                    lock (TrackLock) { OriginalTextByPtr[__instance.Pointer] = origBefore; }
                }

                _isApplying = true;
                __instance.text = current;
            }
        }
        catch
        {
            // Ignore transient native teardown exceptions.
        }
        finally
        {
            _isApplying = false;
        }
    }

    private static void LegacyTextOnEnablePostfix(Text __instance)
    {
        if (__instance == null || _isApplying)
        {
            return;
        }

        TrackLegacy(__instance);

        try
        {
            string? current = __instance.text;
            var origBefore = current;
            if (ProcessString(ref current) && current != null)
            {
                if (!string.IsNullOrEmpty(origBefore))
                {
                    lock (TrackLock) { OriginalTextByPtr[__instance.Pointer] = origBefore; }
                }

                _isApplying = true;
                __instance.text = current;
            }
        }
        catch
        {
            // Ignore transient native teardown exceptions.
        }
        finally
        {
            _isApplying = false;
        }
    }

    private static void TrackTmp(TMP_Text tmp)
    {
        lock (TrackLock)
        {
            if (TrackedTmpTexts.Count > 1500)
            {
                TrackedTmpTexts.RemoveRange(0, 300);
            }

            TrackedTmpTexts.Add(new WeakReference<TMP_Text>(tmp));
        }
    }

    private static void TrackLegacy(Text legacy)
    {
        lock (TrackLock)
        {
            if (TrackedLegacyTexts.Count > 500)
            {
                TrackedLegacyTexts.RemoveRange(0, 100);
            }

            TrackedLegacyTexts.Add(new WeakReference<Text>(legacy));
        }
    }

    private static bool ProcessString(ref string? value)
    {
        if (_isApplying || string.IsNullOrEmpty(value))
        {
            return false;
        }

        _isApplying = true;
        try
        {
            if (!_showTranslation)
            {
                // Keep original visible when toggled to Original mode; still allow missing capture.
                if (Settings.CollectMissing)
                {
                    Dictionary.RecordMissing(_missingStringsPath, value!, minLength: 2);
                }

                return false;
            }

            if (Dictionary.TryTranslate(value, out var translated))
            {
                if (_translatedHits < 10)
                {
                    _log?.LogInfo($"[TR HIT] '{ShortPreview(value!)}' -> '{ShortPreview(translated)}'");
                }

                value = translated;
                _translatedHits++;
                return true;
            }

            if (Settings.CollectMissing && Dictionary.RecordMissing(_missingStringsPath, value!, minLength: 2))
            {
                if (_missingHits < 10)
                {
                    _log?.LogInfo($"[CAPTURED] '{ShortPreview(value!)}'");
                }

                _missingHits++;
            }

            if (Settings.AutoTranslate &&
                Settings.Engine != RuntimeEngineKind.Offline &&
                RuntimeTextFilter.ShouldCollect(value, minLength: 2) &&
                !Dictionary.IsKnownTranslatedOutput(value))
            {
                var key = value!.Trim();
                if (!ProcessedNoChange.ContainsKey(key) &&
                    (!FailedBackoff.TryGetValue(key, out var retryAt) || DateTime.UtcNow >= retryAt))
                {
                    if (InFlight.TryAdd(key, 1) && TranslationQueue.Count < 400)
                    {
                        TranslationQueue.Enqueue(key);
                    }
                }
            }
        }
        finally
        {
            _isApplying = false;
        }

        return false;
    }

    private static void TryLoadFallbackTmpFont(string bundlePath)
    {
        if (!File.Exists(bundlePath))
        {
            return;
        }

        try
        {
            AssetBundle? bundle = null;
            var rawBytes = File.ReadAllBytes(bundlePath);

            try
            {
                _pinnedBundleBytes = new Il2CppStructArray<byte>(rawBytes);
                bundle = AssetBundle.LoadFromMemory(_pinnedBundleBytes);
                if (bundle != null)
                {
                    _log?.LogInfo($"Loaded fallback font bundle via LoadFromMemory ({rawBytes.Length} bytes).");
                }
            }
            catch (Exception memEx)
            {
                _log?.LogInfo($"LoadFromMemory fallback note: {memEx.Message}");
            }

            if (bundle == null)
            {
                try
                {
                    bundle = AssetBundle.LoadFromFile(bundlePath);
                }
                catch (Exception fileEx)
                {
                    _log?.LogWarning($"LoadFromFile failed: {fileEx.Message}");
                }
            }

            if (bundle == null)
            {
                _log?.LogInfo($"Fallback TMP font bundle not loaded (using game's built-in font).");
                return;
            }

            var assets = bundle.LoadAllAssets(Il2CppType.Of<TMP_FontAsset>());
            if (assets == null || assets.Length == 0)
            {
                _log?.LogWarning("Fallback bundle loaded but contained no TMP_FontAsset objects.");
                return;
            }

            foreach (var obj in assets)
            {
                var fontAsset = obj.TryCast<TMP_FontAsset>();
                if (fontAsset == null)
                {
                    continue;
                }

                _fallbackFontAsset = fontAsset;
                _log?.LogInfo($"Loaded Turkish fallback TMP font: {fontAsset.name}");
                TryRegisterFallbackFont(null);
                break;
            }
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"Error loading fallback TMP font bundle: {ex.Message}");
        }
    }

    private static void TryRegisterFallbackFont(TMP_Text? instance)
    {
        if (_fallbackFontAsset == null)
        {
            return;
        }

        try
        {
            var fallbackList = TMP_Settings.fallbackFontAssets;
            if (fallbackList != null)
            {
                if (!fallbackList.Contains(_fallbackFontAsset))
                {
                    fallbackList.Add(_fallbackFontAsset);
                    _log?.LogInfo($"Registered global TMP_Settings fallback font: {_fallbackFontAsset.name}");
                }

                _fallbackRegistered = true;
            }
        }
        catch
        {
            // TMP_Settings may not be ready yet.
        }

        try
        {
            var font = instance?.font;
            if (font != null)
            {
                var list = font.fallbackFontAssetTable;
                if (list != null && !list.Contains(_fallbackFontAsset))
                {
                    list.Add(_fallbackFontAsset);
                }
            }
        }
        catch
        {
            // Ignore per-font fallback registration errors.
        }
    }
}
