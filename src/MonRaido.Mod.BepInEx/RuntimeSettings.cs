using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MonRaido.Mod.BepInEx;

public enum RuntimeEngineKind
{
    Offline = 0,
    NllbLocal = 1,
    GoogleFree = 2,
    OpenAiCompatible = 3,
    DeepL = 4
}

public sealed class RuntimeSettings
{
    public RuntimeEngineKind Engine { get; set; } = RuntimeEngineKind.GoogleFree;
    public string SourceLanguage { get; set; } = "auto";
    public string TargetLanguage { get; set; } = "tr";
    public bool AutoTranslate { get; set; } = true;
    public bool CollectMissing { get; set; } = true;
    public bool LoadFallbackFont { get; set; } = false;

    public string NllbEndpoint { get; set; } = "http://127.0.0.1:7860/api/v4/translator";
    public string OpenAiEndpoint { get; set; } = "http://127.0.0.1:11434/v1/chat/completions";
    public string OpenAiModel { get; set; } = "qwen2.5:7b";
    public string DeepLEndpoint { get; set; } = "https://api-free.deepl.com/v2/translate";
    public string ApiKey { get; set; } = string.Empty;

    public static RuntimeSettings Load(string path)
    {
        var settings = new RuntimeSettings();
        if (!File.Exists(path))
        {
            return settings;
        }

        foreach (var rawLine in File.ReadAllLines(path, Encoding.UTF8))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith(";", StringComparison.Ordinal))
            {
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = line.Substring(0, eq).Trim();
            var value = line.Substring(eq + 1).Trim();

            switch (key.ToLowerInvariant())
            {
                case "engine":
                    if (Enum.TryParse<RuntimeEngineKind>(value, ignoreCase: true, out var engine))
                    {
                        settings.Engine = engine;
                    }
                    break;
                case "sourcelanguage":
                    settings.SourceLanguage = value;
                    break;
                case "targetlanguage":
                    settings.TargetLanguage = value;
                    break;
                case "autotranslate":
                    if (bool.TryParse(value, out var auto))
                    {
                        settings.AutoTranslate = auto;
                    }
                    break;
                case "collectmissing":
                    if (bool.TryParse(value, out var collect))
                    {
                        settings.CollectMissing = collect;
                    }
                    break;
                case "loadfallbackfont":
                    if (bool.TryParse(value, out var loadFont))
                    {
                        settings.LoadFallbackFont = loadFont;
                    }
                    break;
                case "nllbendpoint":
                    settings.NllbEndpoint = value;
                    break;
                case "openaiendpoint":
                    settings.OpenAiEndpoint = value;
                    break;
                case "openaimodel":
                    settings.OpenAiModel = value;
                    break;
                case "deeplendpoint":
                    settings.DeepLEndpoint = value;
                    break;
                case "apikey":
                    settings.ApiKey = value;
                    break;
            }
        }

        return settings;
    }

    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var lines = new List<string>
        {
            "# MonRaido Oyun İçi Çeviri Ayarları (Alt+T veya F8 ile düzenlenebilir)",
            $"Engine={Engine}",
            $"SourceLanguage={SourceLanguage}",
            $"TargetLanguage={TargetLanguage}",
            $"AutoTranslate={AutoTranslate}",
            $"CollectMissing={CollectMissing}",
            $"LoadFallbackFont={LoadFallbackFont}",
            $"NllbEndpoint={NllbEndpoint}",
            $"OpenAiEndpoint={OpenAiEndpoint}",
            $"OpenAiModel={OpenAiModel}",
            $"DeepLEndpoint={DeepLEndpoint}",
            $"ApiKey={ApiKey}"
        };

        File.WriteAllLines(path, lines, new UTF8Encoding(false));
    }
}
