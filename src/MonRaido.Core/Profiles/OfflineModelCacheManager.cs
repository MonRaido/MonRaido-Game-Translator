using System.Text;

namespace MonRaido.Core.Profiles;

public sealed record OfflineModelsStatus(
    string BaseDirectory,
    string ArgosDirectory,
    IReadOnlyList<string> ArgosModelFiles,
    string OpusDirectory,
    bool HasOpusModel,
    string? HelperScriptPath)
{
    public bool HasArgosModel => ArgosModelFiles.Count > 0;
}

/// <summary>
/// Manages the optional Cache\OfflineModels folder for lightweight offline
/// translation models (Argos Translate .argosmodel and Helsinki-NLP/opus-mt-en-tr).
/// Models stay outside the main app zip so downloads remain small (~7 MB).
/// </summary>
public static class OfflineModelCacheManager
{
    public const string ArgosDirectDownloadUrl = "https://www.argosopentech.com/argospm/v1/translate-en_tr-1_5.argosmodel";
    public const string ArgosIndexUrl = "https://raw.githubusercontent.com/argosopentech/argospm-index/main/index.json";
    public const string OpusHuggingFaceUrl = "https://huggingface.co/Helsinki-NLP/opus-mt-en-tr";

    public static string GetDefaultDirectory() =>
        Path.Combine(BepInExCacheManager.GetCacheDirectory(), "OfflineModels");

    public static string EnsureDirectory(string? baseDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(baseDirectory)
            ? GetDefaultDirectory()
            : Path.GetFullPath(baseDirectory);

        var argosDir = Path.Combine(dir, "argos");
        var opusDir = Path.Combine(dir, "opus-mt-en-tr");
        Directory.CreateDirectory(argosDir);
        Directory.CreateDirectory(opusDir);

        var readmePath = Path.Combine(dir, "BENI_OKU.txt");
        if (!File.Exists(readmePath))
        {
            const string text = """
                MonRaido Game Translator — Çevrimdışı AI Model Cache Klasörü
                ============================================================

                Bu modeller ana uygulamayı hafif tutmak (~7 MB) için isteğe bağlıdır.
                İki model de yerel köprü üzerinden http://127.0.0.1:7860/api/v4/translator
                adresinde çalışır (uygulamada 'NllbLocal' motoruyla uyumludur; güvenlik duvarı
                internet çıkışını engellese bile tamamen çevrimdışı çalışır!).

                ------------------------------------------------------------
                1) ARGOS TRANSLATE (EN -> TR, .argosmodel, ~80-120 MB, MIT)
                ------------------------------------------------------------
                Klasör : Cache\OfflineModels\argos\
                İndirme: https://www.argosopentech.com/argospm/v1/translate-en_tr-1_5.argosmodel
                İndeks : https://raw.githubusercontent.com/argosopentech/argospm-index/main/index.json

                Kurulum (Python):
                  pip install argostranslate

                Başlatma:
                  python scripts\local_offline_translator_server.py --engine argos
                (argos\ klasörüne .argosmodel atarsanız ilk açılışta otomatik yükler;
                 isterseniz 'argospm install translate-en_tr' ile de kurabilirsiniz.)

                ------------------------------------------------------------
                2) OPUS-MT (Helsinki-NLP/opus-mt-en-tr, ~300 MB PyTorch / daha küçük int8)
                ------------------------------------------------------------
                Klasör : Cache\OfflineModels\opus-mt-en-tr\
                Sayfa  : https://huggingface.co/Helsinki-NLP/opus-mt-en-tr

                İndirme (manuel):
                  Hugging Face 'Files and versions' sekmesindeki model dosyalarını
                  (config.json, pytorch_model.bin veya model.safetensors, source.spm,
                   target.spm, tokenizer_config.json, vocab.json) bu klasöre atın.

                Kurulum (Python):
                  pip install transformers sentencepiece torch

                Başlatma:
                  python scripts\local_offline_translator_server.py --engine opus
                (Klasörde dosya yoksa bir kez Hugging Face'ten indirip önbelleğe alır;
                 sonrasında tamamen çevrimdışı çalışır.)

                Opsiyonel ONNX dönüştürme:
                  pip install optimum[onnxruntime]
                  optimum-cli export onnx --model Helsinki-NLP/opus-mt-en-tr ./opus-mt-en-tr-onnx
                """;
            File.WriteAllText(readmePath, text, new UTF8Encoding(false));
        }

        return dir;
    }

    public static OfflineModelsStatus Inspect(string? baseDirectory = null)
    {
        var dir = EnsureDirectory(baseDirectory);
        var argosDir = Path.Combine(dir, "argos");
        var opusDir = Path.Combine(dir, "opus-mt-en-tr");

        var argosFiles = Directory.Exists(argosDir)
            ? Directory.GetFiles(argosDir, "*.argosmodel", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];

        var hasOpus = Directory.Exists(opusDir) &&
                      File.Exists(Path.Combine(opusDir, "config.json")) &&
                      (File.Exists(Path.Combine(opusDir, "model.safetensors")) ||
                       File.Exists(Path.Combine(opusDir, "pytorch_model.bin")) ||
                       File.Exists(Path.Combine(opusDir, "encoder_model.onnx")));

        return new OfflineModelsStatus(
            dir,
            argosDir,
            argosFiles,
            opusDir,
            hasOpus,
            FindHelperScriptPath());
    }

    public static string? FindHelperScriptPath()
    {
        var probe = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && probe is not null; i++, probe = probe.Parent)
        {
            var candidate = Path.Combine(probe.FullName, "scripts", "local_offline_translator_server.py");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            var direct = Path.Combine(probe.FullName, "local_offline_translator_server.py");
            if (File.Exists(direct))
            {
                return direct;
            }
        }

        return null;
    }
}
