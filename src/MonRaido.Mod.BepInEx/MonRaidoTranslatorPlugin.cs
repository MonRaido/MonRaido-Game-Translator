/*
 * MonRaido.Mod.BepInEx - Runtime Hook Blueprint (Mono BepInEx 5 / IL2CPP BepInEx 6)
 *
 * Build steps:
 *   1. Copy MonRaido.Mod.BepInEx.csproj.template -> MonRaido.Mod.BepInEx.csproj
 *   2. Configure target framework (netstandard2.0 for Mono, net6.0 for IL2CPP)
 *   3. Restore BepInEx + HarmonyX packages and compile.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace MonRaido.Mod.BepInEx;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public sealed class MonRaidoTranslatorPlugin : BaseUnityPlugin
{
    public const string PluginGuid = "com.monraido.gametranslator";
    public const string PluginName = "MonRaido Game Translator";
    public const string PluginVersion = "0.1.0";

    private static readonly RuntimeDictionary Dictionary = new();
    private static string _missingStringsPath = string.Empty;
    private static bool _collectMissing = true;
    private static bool _isApplying;

    private Harmony? _harmony;

    private void Awake()
    {
        var configDir = Path.Combine(Paths.ConfigPath, "MonRaido");
        Directory.CreateDirectory(configDir);

        var txtDictionaryPath = Path.Combine(configDir, "dictionary.tr.txt");
        _missingStringsPath = Path.Combine(configDir, "missing_strings.txt");

        Dictionary.LoadFromAutoTranslatorTxt(txtDictionaryPath);
        Logger.LogInfo($"MonRaido loaded {Dictionary.Count} translation entries from {txtDictionaryPath}");

        _harmony = new Harmony(PluginGuid);
        TryPatchUiTextSetter(_harmony, "UnityEngine.UI.Text, UnityEngine.UI");
        TryPatchUiTextSetter(_harmony, "TMPro.TMP_Text, Unity.TextMeshPro");
        TryLoadFallbackTmpFont(Path.Combine(configDir, "fallback_tmp_font.bundle"));
    }

    private void OnDestroy()
    {
        _harmony?.UnpatchSelf();
    }

    private void TryPatchUiTextSetter(Harmony harmony, string typeName)
    {
        var targetType = Type.GetType(typeName, throwOnError: false);
        var setter = targetType?.GetProperty("text", BindingFlags.Public | BindingFlags.Instance)?.GetSetMethod();
        if (setter == null)
        {
            return;
        }

        var prefix = new HarmonyMethod(typeof(MonRaidoTranslatorPlugin), nameof(TextSetterPrefix));
        harmony.Patch(setter, prefix: prefix);
        Logger.LogInfo($"Patched {targetType!.FullName}.set_text");
    }

    private static void TextSetterPrefix(ref string value)
    {
        if (_isApplying || string.IsNullOrEmpty(value))
        {
            return;
        }

        _isApplying = true;
        try
        {
            if (Dictionary.TryTranslate(value, out var translated))
            {
                value = translated;
            }
            else if (_collectMissing && value.Length >= 2)
            {
                Dictionary.RecordMissing(_missingStringsPath, value);
            }
        }
        finally
        {
            _isApplying = false;
        }
    }

    private void TryLoadFallbackTmpFont(string bundlePath)
    {
        if (!File.Exists(bundlePath))
        {
            Logger.LogInfo($"No fallback TMP font bundle found at {bundlePath} (skipping).");
            return;
        }

        try
        {
            var bundle = AssetBundle.LoadFromFile(bundlePath);
            if (bundle == null)
            {
                Logger.LogWarning($"Failed to load fallback font bundle: {bundlePath}");
                return;
            }

            // Attach loaded TMP_FontAsset objects to TMP_Settings.fallbackFontAssets via reflection
            // so the plugin avoids hard compile-time coupling to a specific TMP package version.
            var tmpSettingsType = Type.GetType("TMPro.TMP_Settings, Unity.TextMeshPro", false);
            var tmpFontAssetType = Type.GetType("TMPro.TMP_FontAsset, Unity.TextMeshPro", false);
            if (tmpSettingsType == null || tmpFontAssetType == null)
            {
                return;
            }

            var fallbackProp = tmpSettingsType.GetProperty("fallbackFontAssets", BindingFlags.Public | BindingFlags.Static);
            var fallbackList = fallbackProp?.GetValue(null) as System.Collections.IList;
            if (fallbackList == null)
            {
                return;
            }

            foreach (var asset in bundle.LoadAllAssets(tmpFontAssetType))
            {
                if (!fallbackList.Contains(asset))
                {
                    fallbackList.Add(asset);
                    Logger.LogInfo($"Registered Turkish fallback TMP font: {asset.name}");
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"Error loading fallback TMP font bundle: {ex.Message}");
        }
    }
}
