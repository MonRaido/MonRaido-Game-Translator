using System;
using System.Diagnostics;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MonRaido.Mod.BepInEx;

/// <summary>
/// Lightweight IMGUI overlay (XUnity-style Alt+T / F8 panel) that lets players switch
/// translation engines (Offline, local NLLB Docker, Google Free, OpenAI/Ollama, DeepL),
/// edit endpoints/API keys, test connectivity, and trigger live screen refreshes in-game.
/// Uses direct GUI.* calls instead of GUILayout.Window delegates for maximum Unity 6 IL2CPP stability.
/// </summary>
public sealed class MonRaidoOverlayBehaviour : MonoBehaviour
{
    private bool _visible;
    private Rect _panelRect = new Rect(24, 24, 480, 448);
    private string _testResult = string.Empty;
    private bool _lastF8;
    private bool _lastF9;
    private bool _lastAltT;
    private bool _lastAltO;
    private bool _lastAltR;
    private bool _lastAltL;
    private bool _lastAltM;
    private float _nextRefreshCheck;
    private GUIStyle? _headerStyle;
    private GUIStyle? _labelStyle;
    private GUIStyle? _smallStyle;
    private GUIStyle? _buttonStyle;
    private GUIStyle? _activeButtonStyle;

    public MonRaidoOverlayBehaviour(IntPtr ptr) : base(ptr) { }

    private void Update()
    {
        PollHotkeys();

        if (Time.unscaledTime >= _nextRefreshCheck)
        {
            _nextRefreshCheck = Time.unscaledTime + 0.5f;
            MonRaidoIl2CppPlugin.FlushPendingRefreshOnMainThread();
        }
    }

    private void PollHotkeys()
    {
        bool f8 = false, f9 = false, altT = false, altO = false, altR = false, altL = false, altM = false;

        try
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                var alt = kb.leftAltKey.isPressed || kb.rightAltKey.isPressed;
                f8 = kb.f8Key.isPressed;
                f9 = kb.f9Key.isPressed;
                altT = alt && kb.tKey.isPressed;
                altO = alt && kb.oKey.isPressed;
                altR = alt && kb.rKey.isPressed;
                altL = alt && kb.lKey.isPressed;
                altM = alt && kb.mKey.isPressed;
            }
        }
        catch
        {
            // Fall back to legacy Input if InputSystem is unavailable.
        }

        if (!f8 && !f9 && !altT && !altO && !altR && !altL && !altM)
        {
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
                // Legacy input disabled.
            }
        }

        if ((f8 && !_lastF8) || (altT && !_lastAltT))
        {
            _visible = !_visible;
            if (_visible)
            {
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }
        }

        if ((f9 && !_lastF9) || (altO && !_lastAltO))
        {
            MonRaidoIl2CppPlugin.ToggleTranslationMode();
            _testResult = MonRaidoIl2CppPlugin.ShowTranslation
                ? "Çeviri görünümüne geçildi."
                : "Orijinal görünümüne geçildi.";
        }

        if (altR && !_lastAltR)
        {
            MonRaidoIl2CppPlugin.ReloadDictionaryAndRefresh();
        }

        if (altL && !_lastAltL)
        {
            MonRaidoIl2CppPlugin.Settings.AutoTranslate = !MonRaidoIl2CppPlugin.Settings.AutoTranslate;
            MonRaidoIl2CppPlugin.SaveSettings();
        }

        if (altM && !_lastAltM)
        {
            MonRaidoIl2CppPlugin.Settings.CollectMissing = !MonRaidoIl2CppPlugin.Settings.CollectMissing;
            MonRaidoIl2CppPlugin.SaveSettings();
        }

        _lastF8 = f8;
        _lastF9 = f9;
        _lastAltT = altT;
        _lastAltO = altO;
        _lastAltR = altR;
        _lastAltL = altL;
        _lastAltM = altM;
    }

    private void OnGUI()
    {
        if (!_visible)
        {
            return;
        }

        EnsureStyles();

        var s = MonRaidoIl2CppPlugin.Settings;
        var netWarn = MonRaidoIl2CppPlugin.NetworkWarning;
        var hasNetWarn = !string.IsNullOrEmpty(netWarn);
        var x = _panelRect.x;
        var y = _panelRect.y;
        var w = _panelRect.width;
        var h = _panelRect.height + (hasNetWarn ? 48f : 0f);

        GUI.Box(new Rect(x, y, w, h), GUIContent.none);
        GUI.Box(new Rect(x, y, w, h), GUIContent.none);

        float cx = x + 14;
        float cy = y + 10;
        float cw = w - 28;

        // Title bar
        GUI.Label(new Rect(cx, cy, cw - 34, 24), $"MonRaido Game Translator v{MonRaidoIl2CppPlugin.PluginVersion}", _headerStyle);
        if (GUI.Button(new Rect(x + w - 38, cy, 26, 22), "X", _buttonStyle))
        {
            _visible = false;
            return;
        }
        cy += 28;

        // Status line
        GUI.Label(
            new Rect(cx, cy, cw, 20),
            $"Hook: {MonRaidoIl2CppPlugin.ActiveHookCount} | Sözlük: {MonRaidoIl2CppPlugin.DictionaryCount} | API: {MonRaidoIl2CppPlugin.ApiRequestCount} | Kuyruk: {MonRaidoIl2CppPlugin.QueueCount}",
            _smallStyle);
        cy += 20;

        GUI.Label(new Rect(cx, cy, cw, 20), $"Durum: {MonRaidoIl2CppPlugin.LastStatus}", _smallStyle);
        cy += 24;

        if (hasNetWarn)
        {
            var prevWarnColor = GUI.color;
            GUI.color = new Color(1f, 0.45f, 0.35f);
            GUI.Box(new Rect(cx, cy, cw, 40), GUIContent.none);
            GUI.color = new Color(1f, 0.85f, 0.40f);
            GUI.Label(new Rect(cx + 6, cy + 3, cw - 12, 34), netWarn, _smallStyle);
            GUI.color = prevWarnColor;
            cy += 46;
        }

        // Prominent Original <-> Translated toggle button
        var prevToggleColor = GUI.color;
        var isTr = MonRaidoIl2CppPlugin.ShowTranslation;
        GUI.color = isTr ? new Color(0.55f, 1.0f, 0.55f) : new Color(1.0f, 0.80f, 0.40f);
        var toggleLabel = isTr
            ? "Görünüm: ÇEVİRİ AKTİF  —  Orijinale Geç (F9 / Alt+O)"
            : "Görünüm: ORİJİNAL METİN  —  Çeviriye Geç (F9 / Alt+O)";
        if (GUI.Button(new Rect(cx, cy, cw, 28), toggleLabel))
        {
            MonRaidoIl2CppPlugin.ToggleTranslationMode();
            _testResult = MonRaidoIl2CppPlugin.ShowTranslation
                ? "Çeviri görünümüne geçildi."
                : "Orijinal görünümüne geçildi.";
        }
        GUI.color = prevToggleColor;
        cy += 34;

        // Engine selector row
        GUI.Label(new Rect(cx, cy, cw, 18), "Çeviri Motoru:", _labelStyle);
        cy += 20;

        float bw = (cw - 16) / 5f;
        DrawEngineButton(new Rect(cx + (bw + 4) * 0, cy, bw, 26), "Offline", RuntimeEngineKind.Offline, s);
        DrawEngineButton(new Rect(cx + (bw + 4) * 1, cy, bw, 26), "NLLB", RuntimeEngineKind.NllbLocal, s);
        DrawEngineButton(new Rect(cx + (bw + 4) * 2, cy, bw, 26), "Google", RuntimeEngineKind.GoogleFree, s);
        DrawEngineButton(new Rect(cx + (bw + 4) * 3, cy, bw, 26), "OpenAI", RuntimeEngineKind.OpenAiCompatible, s);
        DrawEngineButton(new Rect(cx + (bw + 4) * 4, cy, bw, 26), "DeepL", RuntimeEngineKind.DeepL, s);
        cy += 34;

        // Language pair (using stripped-safe buttons instead of GUI.TextField)
        GUI.Label(new Rect(cx, cy + 2, 65, 22), "Kaynak:", _labelStyle);
        float lbw = 54f;
        DrawLangButton(new Rect(cx + 62 + (lbw + 3) * 0, cy, lbw, 22), "auto", true, s.SourceLanguage);
        DrawLangButton(new Rect(cx + 62 + (lbw + 3) * 1, cy, lbw, 22), "en", true, s.SourceLanguage);
        DrawLangButton(new Rect(cx + 62 + (lbw + 3) * 2, cy, lbw, 22), "ru", true, s.SourceLanguage);
        DrawLangButton(new Rect(cx + 62 + (lbw + 3) * 3, cy, lbw, 22), "ja", true, s.SourceLanguage);
        DrawLangButton(new Rect(cx + 62 + (lbw + 3) * 4, cy, lbw, 22), "zh", true, s.SourceLanguage);
        GUI.Label(new Rect(cx + 355, cy + 2, 95, 22), $"Hedef: {s.TargetLanguage}", _labelStyle);
        cy += 30;

        // Engine-specific read-only info (edit URL/API key safely in runtime_settings.ini)
        switch (s.Engine)
        {
            case RuntimeEngineKind.NllbLocal:
                GUI.Label(new Rect(cx, cy, cw, 18), $"NLLB Adresi: {s.NllbEndpoint}", _labelStyle);
                cy += 20;
                GUI.Label(new Rect(cx, cy, cw, 34), "Otomatik alfabe algılama aktif (Kiril → rus_Cyrl, Latin → eng_Latn).\nAdres/model değiştirmek için aşağıdaki 'Ayar Dosyasını Aç' butonunu kullanın.", _smallStyle);
                cy += 42;
                break;

            case RuntimeEngineKind.OpenAiCompatible:
                GUI.Label(new Rect(cx, cy, cw, 18), $"Endpoint: {s.OpenAiEndpoint}", _smallStyle);
                cy += 20;
                var keyState = string.IsNullOrWhiteSpace(s.ApiKey) ? "Yok (Ollama/LM Studio)" : "Ayarlı";
                GUI.Label(new Rect(cx, cy, cw, 18), $"Model: {s.OpenAiModel} | API Key: {keyState}", _smallStyle);
                cy += 22;
                GUI.Label(new Rect(cx, cy, cw, 18), "Endpoint / Model / Key düzenlemek için 'Ayar Dosyasını Aç'a tıklayın.", _smallStyle);
                cy += 20;
                break;

            case RuntimeEngineKind.DeepL:
                GUI.Label(new Rect(cx, cy, cw, 18), $"DeepL: {s.DeepLEndpoint}", _smallStyle);
                cy += 20;
                var deepKey = string.IsNullOrWhiteSpace(s.ApiKey) ? "Ayarlanmadı!" : "Ayarlı";
                GUI.Label(new Rect(cx, cy, cw, 18), $"API Key: {deepKey}  ('Ayar Dosyasını Aç' ile girin)", _smallStyle);
                cy += 42;
                break;

            case RuntimeEngineKind.GoogleFree:
                GUI.Label(new Rect(cx, cy, cw, 34), "Google Translate (Ücretsiz) — API anahtarı gerekmez.\nOtomatik olarak seçili kaynak dilden Türkçeye çevirir.", _smallStyle);
                cy += 62;
                break;

            default:
                GUI.Label(new Rect(cx, cy, cw, 34), "Offline mod: Yalnızca dictionary.tr.txt dosyası kullanılır.\nDışarıya hiçbir ağ isteği gönderilmez.", _smallStyle);
                cy += 62;
                break;
        }

        // Toggles
        s.AutoTranslate = GUI.Toggle(new Rect(cx, cy, 220, 22), s.AutoTranslate, "  Canlı Otomatik Çeviri (Alt+L)");
        s.CollectMissing = GUI.Toggle(new Rect(cx + 225, cy, 220, 22), s.CollectMissing, "  Eksik Metin Topla (Alt+M)");
        cy += 30;

        // Action buttons row 1
        float aw = (cw - 8) / 3f;
        if (GUI.Button(new Rect(cx, cy, aw, 28), "Ayarları Kaydet"))
        {
            MonRaidoIl2CppPlugin.SaveSettings();
        }

        if (GUI.Button(new Rect(cx + aw + 4, cy, aw, 28), "Sözlüğü Yenile"))
        {
            MonRaidoIl2CppPlugin.ReloadDictionaryAndRefresh();
        }

        if (GUI.Button(new Rect(cx + (aw + 4) * 2, cy, aw, 28), "Kuyruğu Temizle"))
        {
            MonRaidoIl2CppPlugin.ClearQueue();
        }
        cy += 34;

        // Action buttons row 2
        float aw2 = (cw - 8) / 3f;
        if (GUI.Button(new Rect(cx, cy, aw2, 28), "Metinleri Yenile"))
        {
            MonRaidoIl2CppPlugin.TriggerFullRefresh();
        }

        if (GUI.Button(new Rect(cx + aw2 + 4, cy, aw2, 28), "Motoru Test Et"))
        {
            _testResult = "Test ediliyor...";
            MonRaidoIl2CppPlugin.TestActiveEngineAsync(result => _testResult = result);
        }

        if (GUI.Button(new Rect(cx + (aw2 + 4) * 2, cy, aw2, 28), "Ayar Dosyasını Aç"))
        {
            OpenSettingsFile();
        }
        cy += 34;

        // Test result
        GUI.Label(new Rect(cx, cy, cw, 38), _testResult, _smallStyle);
        cy += 40;

        GUI.Label(new Rect(cx, cy, cw, 20), "Kısayollar: F8/Alt+T Panel | F9/Alt+O Orijinal↔Çeviri | Alt+R Yenile | Alt+L Oto | Alt+M Topla", _smallStyle);
    }

    [HideFromIl2Cpp]
    private void DrawEngineButton(Rect rect, string label, RuntimeEngineKind kind, RuntimeSettings settings)
    {
        var prevColor = GUI.color;
        if (settings.Engine == kind)
        {
            GUI.color = new Color(0.55f, 1.0f, 0.55f);
        }

        if (GUI.Button(rect, label))
        {
            settings.Engine = kind;
            MonRaidoIl2CppPlugin.ClearNetworkWarning();
            MonRaidoIl2CppPlugin.SaveSettings();
            _testResult = $"Motor değiştirildi: {kind}";
        }

        GUI.color = prevColor;
    }

    [HideFromIl2Cpp]
    private void DrawLangButton(Rect rect, string code, bool isSource, string current)
    {
        var prevColor = GUI.color;
        if (string.Equals(current, code, StringComparison.OrdinalIgnoreCase))
        {
            GUI.color = new Color(0.55f, 1.0f, 0.55f);
        }

        if (GUI.Button(rect, code))
        {
            if (isSource)
            {
                MonRaidoIl2CppPlugin.Settings.SourceLanguage = code;
            }
            else
            {
                MonRaidoIl2CppPlugin.Settings.TargetLanguage = code;
            }

            MonRaidoIl2CppPlugin.SaveSettings();
            _testResult = $"Dil güncellendi: {MonRaidoIl2CppPlugin.Settings.SourceLanguage} -> {MonRaidoIl2CppPlugin.Settings.TargetLanguage}";
        }

        GUI.color = prevColor;
    }

    [HideFromIl2Cpp]
    private void OpenSettingsFile()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "notepad.exe",
                Arguments = $"\"{MonRaidoIl2CppPlugin.SettingsPath}\"",
                UseShellExecute = true
            });
            _testResult = "runtime_settings.ini açıldı (düzenleyip kaydedin).";
        }
        catch (Exception ex)
        {
            _testResult = $"Açılamadı: {ex.Message}";
        }
    }

    private void EnsureStyles()
    {
        if (_headerStyle != null)
        {
            return;
        }

        _headerStyle = new GUIStyle
        {
            fontSize = 15,
            fontStyle = FontStyle.Bold
        };
        _headerStyle.normal.textColor = new Color(0.95f, 0.85f, 0.45f);

        _labelStyle = new GUIStyle
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold
        };
        _labelStyle.normal.textColor = Color.white;

        _smallStyle = new GUIStyle
        {
            fontSize = 11,
            wordWrap = true
        };
        _smallStyle.normal.textColor = new Color(0.85f, 0.90f, 0.95f);

        _buttonStyle = GUI.skin.button;
        _activeButtonStyle = GUI.skin.button;
    }
}
