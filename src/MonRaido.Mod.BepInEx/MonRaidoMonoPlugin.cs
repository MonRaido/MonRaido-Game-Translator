/*
 * MonRaido.Mod.BepInEx.Mono - Universal Unity Mono Plugin v0.4.3 (BepInEx 5.x)
 *
 * Uses reflection for optional modules (TextMeshPro, UI.Text, UIElements, InputSystem)
 * so ONE compiled DLL works across Unity Mono games (2018 - Unity 6).
 *
 * Features (full parity with IL2CPP v0.4.3):
 *   - F8 / Alt+T : Open / Close in-game panel
 *   - F9 / Alt+O : Toggle Original <-> Translated live
 *   - Alt+R      : Reload dictionary.tr.txt & refresh screen
 *   - Alt+L      : Toggle Live Auto-Translate
 *   - Alt+M      : Toggle Missing String Capture
 *   - Multi-engine async queue: Offline | NLLB Local (:7860) | Google Free | OpenAI/Ollama | DeepL
 *   - Loop-proof ProcessedNoChange cache + clock/distance filters
 */

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace MonRaido.Mod.BepInEx;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public sealed class MonRaidoMonoPlugin : BaseUnityPlugin
{
    public const string PluginGuid = "com.monraido.gametranslator.mono";
    public const string PluginName = "MonRaido Game Translator (Mono)";
    public const string PluginVersion = "0.4.5";

    private static readonly RuntimeDictionary Dictionary = new();
    private static readonly ConcurrentQueue<string> TranslationQueue = new();
    private static readonly ConcurrentDictionary<string, byte> InFlight = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte> ProcessedNoChange = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, DateTime> FailedBackoff = new(StringComparer.Ordinal);
    private static readonly List<TrackedTextRef> TrackedTexts = new();
    private static readonly Dictionary<int, string> OriginalByInstanceId = new();
    private static readonly object TrackLock = new();

    private static ManualLogSource? _log;
    private static string _settingsPath = string.Empty;
    private static string _dictPath = string.Empty;
    private static string _missingStringsPath = string.Empty;
    private static string _fallbackBundlePath = string.Empty;
    private static bool _isApplying;
    private static bool _showTranslation = true;
    private static bool _refreshPending;
    private static bool _workerRunning;
    private static bool _fallbackAttempted;
    private static int _translatedHits;
    private static int _missingHits;
    private static int _apiRequests;
    private static int _activeHooks;
    private static string _lastStatus = "Hazır";
    private static string _networkWarning = string.Empty;
    private static bool _networkWarningLogged;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private Harmony? _harmony;
    private Thread? _workerThread;
    private Timer? _reloadTimer;

    // Overlay UI state
    private bool _panelVisible;
    private Rect _panelRect = new Rect(24, 24, 480, 448);
    private string _testResult = string.Empty;
    private bool _lastF8, _lastF9, _lastAltT, _lastAltO, _lastAltR, _lastAltL, _lastAltM;
    private float _nextRefreshCheck;
    private GUIStyle? _headerStyle;
    private GUIStyle? _labelStyle;
    private GUIStyle? _smallStyle;

    // Optional InputSystem reflection cache
    private static bool _inputSystemChecked;
    private static PropertyInfo? _kbCurrentProp;
    private static readonly Dictionary<string, PropertyInfo> _keyProps = new();

    public static RuntimeSettings Settings { get; private set; } = new();

    private sealed class TrackedTextRef
    {
        public WeakReference Target { get; }
        public PropertyInfo TextProperty { get; }
        public int InstanceId { get; }

        public TrackedTextRef(object target, PropertyInfo textProperty, int instanceId)
        {
            Target = new WeakReference(target);
            TextProperty = textProperty;
            InstanceId = instanceId;
        }
    }

    private void Awake()
    {
        _log = Logger;
        // Critical for Unity 2020/2021/2022 Mono: keep plugin alive across scene resets
        // even when BepInEx.cfg has HideManagerGameObject = false.
        gameObject.hideFlags = HideFlags.HideAndDontSave;
        DontDestroyOnLoad(gameObject);

        var configDir = Path.Combine(Paths.ConfigPath, "MonRaido");
        Directory.CreateDirectory(configDir);

        _settingsPath = Path.Combine(configDir, "runtime_settings.ini");
        _dictPath = Path.Combine(configDir, "dictionary.tr.txt");
        _missingStringsPath = Path.Combine(configDir, "missing_strings.txt");
        _fallbackBundlePath = Path.Combine(configDir, "fallback_tmp_font.bundle");

        Settings = RuntimeSettings.Load(_settingsPath);
        if (!File.Exists(_settingsPath))
        {
            Settings.Save(_settingsPath);
        }

        var loaded = Dictionary.LoadFromAutoTranslatorTxt(_dictPath);
        _log.LogInfo($"MonRaido Mono v{PluginVersion} | Engine={Settings.Engine} | AutoTranslate={Settings.AutoTranslate} | Loaded={loaded}");

        _harmony = new Harmony(PluginGuid);
        var hooked = 0;

        hooked += TryPatchSetter(_harmony, "TMPro.TMP_Text, Unity.TextMeshPro", "text");
        hooked += TryPatchMethodByName(_harmony, "TMPro.TMP_Text, Unity.TextMeshPro", "SetText", new[] { typeof(string), typeof(bool) }, nameof(SetTextPrefix));
        hooked += TryPatchMethodByName(_harmony, "TMPro.TMP_Text, Unity.TextMeshPro", "SetText", new[] { typeof(string) }, nameof(SetTextPrefix));
        hooked += TryPatchSetter(_harmony, "UnityEngine.UI.Text, UnityEngine.UI", "text");
        hooked += TryPatchSetter(_harmony, "UnityEngine.UIElements.TextElement, UnityEngine.UIElementsModule", "text");
        hooked += TryPatchMethodByName(_harmony, "TMPro.TextMeshProUGUI, Unity.TextMeshPro", "OnEnable", Type.EmptyTypes, nameof(ComponentOnEnablePostfix), isPostfix: true);
        hooked += TryPatchMethodByName(_harmony, "TMPro.TextMeshPro, Unity.TextMeshPro", "OnEnable", Type.EmptyTypes, nameof(ComponentOnEnablePostfix), isPostfix: true);
        hooked += TryPatchMethodByName(_harmony, "UnityEngine.UI.Text, UnityEngine.UI", "OnEnable", Type.EmptyTypes, nameof(ComponentOnEnablePostfix), isPostfix: true);

        _activeHooks = hooked;
        _log.LogInfo($"MonRaido Mono active hooks: {hooked}");

        _workerRunning = true;
        _workerThread = new Thread(TranslationWorkerLoop)
        {
            IsBackground = true,
            Name = "MonRaido-MonoTranslatorWorker"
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
                }
            }
            catch
            {
                // Ignore transient file locks during external edits.
            }
        }, null, TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(2.5));

        _lastStatus = $"{Settings.Engine} hazır (F8 / Alt+T)";
    }

    private void OnDestroy()
    {
        _log?.LogInfo($"MonRaido Mono OnDestroy called (Hits={_translatedHits}, Captured={_missingHits}).");
        // Do NOT unpatch Harmony on transient scene resets unless app is truly quitting.
        if (_quitting)
        {
            _workerRunning = false;
            _reloadTimer?.Dispose();
            _harmony?.UnpatchSelf();
        }
    }

    private static bool _quitting;

    private void OnApplicationQuit()
    {
        _quitting = true;
        _workerRunning = false;
        _reloadTimer?.Dispose();
        _harmony?.UnpatchSelf();
    }

    private void Update()
    {
        PollHotkeys();

        if (Time.unscaledTime >= _nextRefreshCheck)
        {
            _nextRefreshCheck = Time.unscaledTime + 0.5f;
            FlushPendingRefresh();
        }
    }

    private void PollHotkeys()
    {
        bool f8 = false, f9 = false, altT = false, altO = false, altR = false, altL = false, altM = false;

        try
        {
            var alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            f8 = Input.GetKey(KeyCode.F8);
            f9 = Input.GetKey(KeyCode.F9);
            altT = alt && Input.GetKey(KeyCode.T);
            altO = alt && Input.GetKey(KeyCode.O);
            altR = alt && Input.GetKey(KeyCode.R);
            altL = alt && Input.GetKey(KeyCode.L);
            altM = alt && Input.GetKey(KeyCode.M);
        }
        catch
        {
            // Legacy input might be disabled when project uses InputSystem only.
        }

        if (!f8 && !f9 && !altT && !altO && !altR && !altL && !altM)
        {
            TryPollNewInputSystem(ref f8, ref f9, ref altT, ref altO, ref altR, ref altL, ref altM);
        }

        // Win32 fallback: guarantees F8/F9/Alt+T/Alt+O work even on Unity 6 InputSystem-only games.
        if (!f8 && !f9 && !altT && !altO && !altR && !altL && !altM && Application.isFocused)
        {
            TryPollWin32Hotkeys(ref f8, ref f9, ref altT, ref altO, ref altR, ref altL, ref altM);
        }

        if ((f8 && !_lastF8) || (altT && !_lastAltT))
        {
            _panelVisible = !_panelVisible;
            if (_panelVisible)
            {
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }
        }

        if ((f9 && !_lastF9) || (altO && !_lastAltO))
        {
            ToggleTranslationMode();
            _testResult = _showTranslation ? "Çeviri görünümüne geçildi." : "Orijinal görünümüne geçildi.";
        }

        if (altR && !_lastAltR) ReloadDictionaryAndRefresh();
        if (altL && !_lastAltL) { Settings.AutoTranslate = !Settings.AutoTranslate; SaveSettings(); }
        if (altM && !_lastAltM) { Settings.CollectMissing = !Settings.CollectMissing; SaveSettings(); }

        _lastF8 = f8; _lastF9 = f9;
        _lastAltT = altT; _lastAltO = altO;
        _lastAltR = altR; _lastAltL = altL; _lastAltM = altM;
    }

    private static void TryPollNewInputSystem(
        ref bool f8, ref bool f9, ref bool altT, ref bool altO, ref bool altR, ref bool altL, ref bool altM)
    {
        try
        {
            if (!_inputSystemChecked)
            {
                _inputSystemChecked = true;
                var kbType = Type.GetType("UnityEngine.InputSystem.Keyboard, Unity.InputSystem", false);
                _kbCurrentProp = kbType?.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
            }

            var kb = _kbCurrentProp?.GetValue(null, null);
            if (kb == null) return;

            var alt = IsInputKeyPressed(kb, "leftAltKey") || IsInputKeyPressed(kb, "rightAltKey");
            f8 = IsInputKeyPressed(kb, "f8Key");
            f9 = IsInputKeyPressed(kb, "f9Key");
            altT = alt && IsInputKeyPressed(kb, "tKey");
            altO = alt && IsInputKeyPressed(kb, "oKey");
            altR = alt && IsInputKeyPressed(kb, "rKey");
            altL = alt && IsInputKeyPressed(kb, "lKey");
            altM = alt && IsInputKeyPressed(kb, "mKey");
        }
        catch
        {
            // Ignore reflection errors if InputSystem changes.
        }
    }

    private static bool IsInputKeyPressed(object keyboard, string propertyName)
    {
        if (!_keyProps.TryGetValue(propertyName, out var prop))
        {
            prop = keyboard.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
            if (prop == null) return false;
            _keyProps[propertyName] = prop;
        }

        var keyCtrl = prop.GetValue(keyboard, null);
        if (keyCtrl == null) return false;
        var pressedProp = keyCtrl.GetType().GetProperty("isPressed", BindingFlags.Public | BindingFlags.Instance);
        return pressedProp?.GetValue(keyCtrl, null) is true;
    }

    private static void TryPollWin32Hotkeys(
        ref bool f8, ref bool f9, ref bool altT, ref bool altO, ref bool altR, ref bool altL, ref bool altM)
    {
        try
        {
            bool alt = (GetAsyncKeyState(0x12) & 0x8000) != 0; // VK_MENU
            f8 = (GetAsyncKeyState(0x77) & 0x8000) != 0;       // VK_F8
            f9 = (GetAsyncKeyState(0x78) & 0x8000) != 0;       // VK_F9
            altT = alt && (GetAsyncKeyState(0x54) & 0x8000) != 0; // T
            altO = alt && (GetAsyncKeyState(0x4F) & 0x8000) != 0; // O
            altR = alt && (GetAsyncKeyState(0x52) & 0x8000) != 0; // R
            altL = alt && (GetAsyncKeyState(0x4C) & 0x8000) != 0; // L
            altM = alt && (GetAsyncKeyState(0x4D) & 0x8000) != 0; // M
        }
        catch
        {
            // Ignore on non-Windows environments.
        }
    }

    private void OnGUI()
    {
        if (!_panelVisible) return;
        EnsureStyles();

        var s = Settings;
        var hasNetWarn = !string.IsNullOrEmpty(_networkWarning);
        float x = _panelRect.x, y = _panelRect.y, w = _panelRect.width;
        float h = _panelRect.height + (hasNetWarn ? 48f : 0f);

        GUI.Box(new Rect(x, y, w, h), GUIContent.none);
        GUI.Box(new Rect(x, y, w, h), GUIContent.none);

        float cx = x + 14, cy = y + 10, cw = w - 28;

        GUI.Label(new Rect(cx, cy, cw - 34, 24), $"MonRaido Game Translator (Mono) v{PluginVersion}", _headerStyle);
        if (GUI.Button(new Rect(x + w - 38, cy, 26, 22), "X"))
        {
            _panelVisible = false;
            return;
        }
        cy += 28;

        GUI.Label(new Rect(cx, cy, cw, 20),
            $"Hook: {_activeHooks} | Sözlük: {Dictionary.Count} | API: {_apiRequests} | Kuyruk: {TranslationQueue.Count}",
            _smallStyle);
        cy += 20;
        GUI.Label(new Rect(cx, cy, cw, 20), $"Durum: {_lastStatus}", _smallStyle);
        cy += 24;

        if (hasNetWarn)
        {
            var warnPrev = GUI.color;
            GUI.color = new Color(1f, 0.45f, 0.35f);
            GUI.Box(new Rect(cx, cy, cw, 40), GUIContent.none);
            GUI.color = new Color(1f, 0.85f, 0.40f);
            GUI.Label(new Rect(cx + 6, cy + 3, cw - 12, 34), _networkWarning, _smallStyle);
            GUI.color = warnPrev;
            cy += 46;
        }

        // Prominent Original <-> Translated toggle
        var prevColor = GUI.color;
        GUI.color = _showTranslation ? new Color(0.55f, 1f, 0.55f) : new Color(1f, 0.80f, 0.40f);
        var toggleLabel = _showTranslation
            ? "Görünüm: ÇEVİRİ AKTİF  —  Orijinale Geç (F9 / Alt+O)"
            : "Görünüm: ORİJİNAL METİN  —  Çeviriye Geç (F9 / Alt+O)";
        if (GUI.Button(new Rect(cx, cy, cw, 28), toggleLabel))
        {
            ToggleTranslationMode();
            _testResult = _showTranslation ? "Çeviri görünümüne geçildi." : "Orijinal görünümüne geçildi.";
        }
        GUI.color = prevColor;
        cy += 34;

        // Engine buttons
        GUI.Label(new Rect(cx, cy, cw, 18), "Çeviri Motoru:", _labelStyle);
        cy += 20;
        float bw = (cw - 16) / 5f;
        DrawEngineButton(new Rect(cx + (bw + 4) * 0, cy, bw, 26), "Offline", RuntimeEngineKind.Offline);
        DrawEngineButton(new Rect(cx + (bw + 4) * 1, cy, bw, 26), "NLLB", RuntimeEngineKind.NllbLocal);
        DrawEngineButton(new Rect(cx + (bw + 4) * 2, cy, bw, 26), "Google", RuntimeEngineKind.GoogleFree);
        DrawEngineButton(new Rect(cx + (bw + 4) * 3, cy, bw, 26), "OpenAI", RuntimeEngineKind.OpenAiCompatible);
        DrawEngineButton(new Rect(cx + (bw + 4) * 4, cy, bw, 26), "DeepL", RuntimeEngineKind.DeepL);
        cy += 34;

        // Source language selector
        GUI.Label(new Rect(cx, cy + 2, 65, 22), "Kaynak:", _labelStyle);
        float lbw = 54f;
        DrawLangButton(new Rect(cx + 62 + (lbw + 3) * 0, cy, lbw, 22), "auto");
        DrawLangButton(new Rect(cx + 62 + (lbw + 3) * 1, cy, lbw, 22), "en");
        DrawLangButton(new Rect(cx + 62 + (lbw + 3) * 2, cy, lbw, 22), "ru");
        DrawLangButton(new Rect(cx + 62 + (lbw + 3) * 3, cy, lbw, 22), "ja");
        DrawLangButton(new Rect(cx + 62 + (lbw + 3) * 4, cy, lbw, 22), "zh");
        GUI.Label(new Rect(cx + 355, cy + 2, 95, 22), $"Hedef: {s.TargetLanguage}", _labelStyle);
        cy += 30;

        // Engine details
        switch (s.Engine)
        {
            case RuntimeEngineKind.NllbLocal:
                GUI.Label(new Rect(cx, cy, cw, 18), $"NLLB: {s.NllbEndpoint}", _labelStyle);
                cy += 20;
                GUI.Label(new Rect(cx, cy, cw, 34), "Otomatik alfabe algılama aktif (Kiril → rus_Cyrl, Latin → eng_Latn).", _smallStyle);
                cy += 42;
                break;
            case RuntimeEngineKind.OpenAiCompatible:
                GUI.Label(new Rect(cx, cy, cw, 18), $"Endpoint: {s.OpenAiEndpoint}", _smallStyle);
                cy += 20;
                GUI.Label(new Rect(cx, cy, cw, 34), $"Model: {s.OpenAiModel} | Key: {(string.IsNullOrWhiteSpace(s.ApiKey) ? "Yok" : "Ayarlı")}", _smallStyle);
                cy += 42;
                break;
            case RuntimeEngineKind.DeepL:
                GUI.Label(new Rect(cx, cy, cw, 18), $"DeepL: {s.DeepLEndpoint}", _smallStyle);
                cy += 20;
                GUI.Label(new Rect(cx, cy, cw, 34), $"API Key: {(string.IsNullOrWhiteSpace(s.ApiKey) ? "Ayarlanmadı!" : "Ayarlı")}", _smallStyle);
                cy += 42;
                break;
            case RuntimeEngineKind.GoogleFree:
                GUI.Label(new Rect(cx, cy, cw, 40), "Google Translate (Ücretsiz) — API anahtarı gerekmez.", _smallStyle);
                cy += 62;
                break;
            default:
                GUI.Label(new Rect(cx, cy, cw, 40), "Offline mod: Yalnızca dictionary.tr.txt dosyası kullanılır.", _smallStyle);
                cy += 62;
                break;
        }

        s.AutoTranslate = GUI.Toggle(new Rect(cx, cy, 220, 22), s.AutoTranslate, "  Canlı Otomatik Çeviri (Alt+L)");
        s.CollectMissing = GUI.Toggle(new Rect(cx + 225, cy, 220, 22), s.CollectMissing, "  Eksik Metin Topla (Alt+M)");
        cy += 30;

        float aw = (cw - 8) / 3f;
        if (GUI.Button(new Rect(cx, cy, aw, 28), "Ayarları Kaydet")) SaveSettings();
        if (GUI.Button(new Rect(cx + aw + 4, cy, aw, 28), "Sözlüğü Yenile")) ReloadDictionaryAndRefresh();
        if (GUI.Button(new Rect(cx + (aw + 4) * 2, cy, aw, 28), "Kuyruğu Temizle")) ClearQueue();
        cy += 34;

        if (GUI.Button(new Rect(cx, cy, aw, 28), "Metinleri Yenile")) TriggerFullRefresh();
        if (GUI.Button(new Rect(cx + aw + 4, cy, aw, 28), "Motoru Test Et"))
        {
            _testResult = "Test ediliyor...";
            TestActiveEngineAsync(res => _testResult = res);
        }
        if (GUI.Button(new Rect(cx + (aw + 4) * 2, cy, aw, 28), "Ayar Dosyasını Aç")) OpenSettingsFile();
        cy += 34;

        GUI.Label(new Rect(cx, cy, cw, 38), _testResult, _smallStyle);
        cy += 40;
        GUI.Label(new Rect(cx, cy, cw, 20), "Kısayollar: F8/Alt+T Panel | F9/Alt+O Orijinal↔Çeviri | Alt+R Yenile | Alt+L Oto | Alt+M Topla", _smallStyle);
    }

    private void DrawEngineButton(Rect rect, string label, RuntimeEngineKind kind)
    {
        var prev = GUI.color;
        if (Settings.Engine == kind) GUI.color = new Color(0.55f, 1f, 0.55f);
        if (GUI.Button(rect, label))
        {
            Settings.Engine = kind;
            _networkWarning = string.Empty;
            _networkWarningLogged = false;
            SaveSettings();
            _testResult = $"Motor değiştirildi: {kind}";
        }
        GUI.color = prev;
    }

    private void DrawLangButton(Rect rect, string code)
    {
        var prev = GUI.color;
        if (string.Equals(Settings.SourceLanguage, code, StringComparison.OrdinalIgnoreCase))
            GUI.color = new Color(0.55f, 1f, 0.55f);
        if (GUI.Button(rect, code))
        {
            Settings.SourceLanguage = code;
            SaveSettings();
            _testResult = $"Dil güncellendi: {Settings.SourceLanguage} -> {Settings.TargetLanguage}";
        }
        GUI.color = prev;
    }

    private void EnsureStyles()
    {
        if (_headerStyle != null) return;
        _headerStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold };
        _headerStyle.normal.textColor = new Color(0.95f, 0.85f, 0.45f);
        _labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold };
        _labelStyle.normal.textColor = Color.white;
        _smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = true };
        _smallStyle.normal.textColor = new Color(0.85f, 0.90f, 0.95f);
    }

    private void OpenSettingsFile()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = "notepad.exe", Arguments = $"\"{_settingsPath}\"", UseShellExecute = true });
            _testResult = "runtime_settings.ini açıldı.";
        }
        catch (Exception ex) { _testResult = $"Açılamadı: {ex.Message}"; }
    }

    private static void SaveSettings()
    {
        try
        {
            Settings.Save(_settingsPath);
            _lastStatus = $"Ayarlar kaydedildi ({Settings.Engine})";
        }
        catch (Exception ex) { _lastStatus = $"Kayıt hatası: {ex.Message}"; }
    }

    private static void ReloadDictionaryAndRefresh()
    {
        var count = Dictionary.LoadFromAutoTranslatorTxt(_dictPath);
        _refreshPending = true;
        _lastStatus = $"Yenilendi ({count} satır)";
    }

    private static void ClearQueue()
    {
        while (TranslationQueue.TryDequeue(out _)) { }
        InFlight.Clear();
        ProcessedNoChange.Clear();
        FailedBackoff.Clear();
        _networkWarning = string.Empty;
        _networkWarningLogged = false;
        _lastStatus = "Kuyruk temizlendi";
    }

    private static void TriggerFullRefresh()
    {
        _refreshPending = true;
        _lastStatus = _showTranslation ? "Çeviriler yenileniyor..." : "Orijinal metinler geri yükleniyor...";
    }

    private static void ToggleTranslationMode()
    {
        _showTranslation = !_showTranslation;
        _refreshPending = true;
        _lastStatus = _showTranslation ? "Mod: ÇEVİRİ aktif" : "Mod: ORİJİNAL aktif";
    }

    private static void TestActiveEngineAsync(Action<string> onComplete)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (Settings.Engine == RuntimeEngineKind.Offline) { onComplete("Offline mod aktif."); return; }
                var sw = Stopwatch.StartNew();
                var result = RuntimeTranslator.Translate("Hello world", Settings);
                sw.Stop();
                _networkWarning = string.Empty;
                _networkWarningLogged = false;
                onComplete(string.IsNullOrEmpty(result) ? "Boş yanıt." : $"OK ({sw.ElapsedMilliseconds} ms): {result}");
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
                if (Dictionary.TryTranslate(text, out _) || ProcessedNoChange.ContainsKey(text)) continue;
                Interlocked.Increment(ref _apiRequests);
                var translated = RuntimeTranslator.Translate(text, Settings);
                _networkWarning = string.Empty;
                _networkWarningLogged = false;
                if (!string.IsNullOrWhiteSpace(translated) &&
                    !string.Equals(translated.Trim(), text.Trim(), StringComparison.Ordinal))
                {
                    Dictionary.AddAndPersist(text, translated);
                    _refreshPending = true;
                    _lastStatus = $"{Settings.Engine}: {ShortPreview(text)} -> {ShortPreview(translated)}";
                    if (_translatedHits < 15) _log?.LogInfo($"[LIVE {Settings.Engine}] '{ShortPreview(text)}' -> '{ShortPreview(translated)}'");
                }
                else
                {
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
                        _log?.LogWarning($"{netWarn} | Detay: {ex.GetType().Name}: {ex.Message}");
                    }
                }
                _lastStatus = $"{Settings.Engine} hata: {ShortPreview(ex.Message)}";
                Thread.Sleep(1500);
            }
            finally
            {
                InFlight.TryRemove(text, out _);
            }
        }
    }

    private static void FlushPendingRefresh()
    {
        if (!_refreshPending || _isApplying) return;
        _refreshPending = false;
        _isApplying = true;
        try
        {
            lock (TrackLock)
            {
                for (var i = TrackedTexts.Count - 1; i >= 0; i--)
                {
                    var item = TrackedTexts[i];
                    var target = item.Target.Target;
                    if (target == null) { TrackedTexts.RemoveAt(i); continue; }
                    if (target is UnityEngine.Object uObj && uObj == null)
                    {
                        OriginalByInstanceId.Remove(item.InstanceId);
                        TrackedTexts.RemoveAt(i);
                        continue;
                    }

                    try
                    {
                        var current = item.TextProperty.GetValue(target, null) as string;
                        if (string.IsNullOrEmpty(current)) continue;

                        if (_showTranslation)
                        {
                            if (Dictionary.TryTranslate(current, out var tr))
                            {
                                OriginalByInstanceId[item.InstanceId] = current!;
                                item.TextProperty.SetValue(target, tr, null);
                                _translatedHits++;
                            }
                        }
                        else
                        {
                            if (OriginalByInstanceId.TryGetValue(item.InstanceId, out var orig))
                            {
                                if (!string.Equals(current, orig, StringComparison.Ordinal))
                                    item.TextProperty.SetValue(target, orig, null);
                            }
                            else if (Dictionary.TryGetOriginal(current, out var rev))
                            {
                                item.TextProperty.SetValue(target, rev, null);
                            }
                        }
                    }
                    catch
                    {
                        TrackedTexts.RemoveAt(i);
                    }
                }
            }
        }
        finally
        {
            _isApplying = false;
        }
    }

    private static int TryPatchSetter(Harmony harmony, string typeName, string propertyName)
    {
        try
        {
            var type = Type.GetType(typeName, false);
            var setter = type?.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance)?.GetSetMethod();
            if (setter == null) return 0;
            harmony.Patch(setter, prefix: new HarmonyMethod(typeof(MonRaidoMonoPlugin), nameof(TextSetterPrefix)));
            _log?.LogInfo($"Hooked {type!.FullName}.set_{propertyName}");
            return 1;
        }
        catch (Exception ex) { _log?.LogWarning($"Hook skipped {typeName}: {ex.Message}"); return 0; }
    }

    private static int TryPatchMethodByName(Harmony harmony, string typeName, string methodName, Type[] paramTypes, string patchName, bool isPostfix = false)
    {
        try
        {
            var type = Type.GetType(typeName, false);
            var method = type?.GetMethod(methodName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, paramTypes, null);
            if (method == null) return 0;
            var hm = new HarmonyMethod(typeof(MonRaidoMonoPlugin), patchName);
            if (isPostfix) harmony.Patch(method, postfix: hm); else harmony.Patch(method, prefix: hm);
            _log?.LogInfo($"Hooked {type!.FullName}.{methodName}({paramTypes.Length})");
            return 1;
        }
        catch (Exception ex) { _log?.LogWarning($"Hook skipped {typeName}.{methodName}: {ex.Message}"); return 0; }
    }

    private static void TextSetterPrefix(ref string value)
    {
        string? temp = value;
        if (ProcessString(ref temp) && temp != null) value = temp;
    }

    private static void SetTextPrefix(ref string sourceText)
    {
        string? temp = sourceText;
        if (ProcessString(ref temp) && temp != null) sourceText = temp;
    }

    private static void ComponentOnEnablePostfix(object __instance)
    {
        if (__instance == null || _isApplying) return;

        if (Settings.LoadFallbackFont && !_fallbackAttempted)
        {
            _fallbackAttempted = true;
            TryLoadFallbackTmpFont(_fallbackBundlePath);
        }

        try
        {
            var prop = __instance.GetType().GetProperty("text", BindingFlags.Public | BindingFlags.Instance);
            if (prop == null) return;
            var id = (__instance is UnityEngine.Object uObj) ? uObj.GetInstanceID() : __instance.GetHashCode();
            lock (TrackLock)
            {
                if (TrackedTexts.Count > 1500) TrackedTexts.RemoveRange(0, 300);
                TrackedTexts.Add(new TrackedTextRef(__instance, prop, id));
            }

            string? current = prop.GetValue(__instance, null) as string;
            var origBefore = current;
            if (ProcessString(ref current) && current != null)
            {
                if (!string.IsNullOrEmpty(origBefore))
                {
                    lock (TrackLock) { OriginalByInstanceId[id] = origBefore!; }
                }
                _isApplying = true;
                prop.SetValue(__instance, current, null);
            }
        }
        catch { }
        finally { _isApplying = false; }
    }

    private static bool ProcessString(ref string? value)
    {
        if (_isApplying || string.IsNullOrEmpty(value)) return false;
        _isApplying = true;
        try
        {
            if (!_showTranslation)
            {
                if (Settings.CollectMissing) Dictionary.RecordMissing(_missingStringsPath, value!, minLength: 2);
                return false;
            }

            if (Dictionary.TryTranslate(value, out var translated))
            {
                if (_translatedHits < 10) _log?.LogInfo($"[TR HIT] '{ShortPreview(value!)}' -> '{ShortPreview(translated)}'");
                value = translated;
                _translatedHits++;
                return true;
            }

            if (Settings.CollectMissing && Dictionary.RecordMissing(_missingStringsPath, value!, minLength: 2))
            {
                if (_missingHits < 10) _log?.LogInfo($"[CAPTURED] '{ShortPreview(value!)}'");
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
                        TranslationQueue.Enqueue(key);
                }
            }
        }
        finally { _isApplying = false; }
        return false;
    }

    private static void TryLoadFallbackTmpFont(string bundlePath)
    {
        if (!File.Exists(bundlePath)) return;
        try
        {
            var bundle = AssetBundle.LoadFromFile(bundlePath);
            var fontType = Type.GetType("TMPro.TMP_FontAsset, Unity.TextMeshPro", false);
            var settingsType = Type.GetType("TMPro.TMP_Settings, Unity.TextMeshPro", false);
            if (bundle == null || fontType == null || settingsType == null) return;
            var list = settingsType.GetProperty("fallbackFontAssets", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null) as System.Collections.IList;
            if (list == null) return;
            foreach (var asset in bundle.LoadAllAssets(fontType))
            {
                if (!list.Contains(asset))
                {
                    list.Add(asset);
                    _log?.LogInfo($"Registered fallback TMP font: {asset.name}");
                }
            }
        }
        catch (Exception ex) { _log?.LogWarning($"Fallback font skipped: {ex.Message}"); }
    }

    private static string ShortPreview(string value)
    {
        var clean = value.Replace("\r", " ").Replace("\n", " ");
        return clean.Length > 36 ? clean.Substring(0, 36) + "..." : clean;
    }
}
