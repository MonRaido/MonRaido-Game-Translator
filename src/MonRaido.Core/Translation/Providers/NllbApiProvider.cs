using System.Text.Json;

namespace MonRaido.Core.Translation.Providers;

public sealed class NllbApiOptions
{
    public string Endpoint { get; set; } = "http://127.0.0.1:7860/api/v4/translator";
    public bool AutoDetectScript { get; set; } = true;
}

/// <summary>
/// Connects to a local NLLB Docker API server such as
/// http://127.0.0.1:7860/api/v4/translator?text=...&amp;source=eng_Latn&amp;target=tur_Latn.
/// </summary>
public sealed class NllbApiProvider : ITranslationProvider
{
    private readonly HttpClient _httpClient;
    private readonly NllbApiOptions _options;

    public NllbApiProvider(NllbApiOptions? options = null, HttpClient? httpClient = null)
    {
        _options = options ?? new NllbApiOptions();
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public string Name => $"NLLB Local ({_options.Endpoint})";

    public async Task<IReadOnlyList<string>> TranslateBatchAsync(
        TranslationRequest request,
        CancellationToken cancellationToken = default)
    {
        var results = new List<string>(request.Texts.Count);
        var targetCode = ToNllbCode(request.TargetLanguage, fallback: "tur_Latn");

        foreach (var text in request.Texts)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                results.Add(text);
                continue;
            }

            var sourceCode = ResolveSourceCode(request.SourceLanguage, text, _options.AutoDetectScript);
            var url = BuildUrl(_options.Endpoint, text, sourceCode, targetCode);

            using var response = await _httpClient.GetAsync(url, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            response.EnsureSuccessStatusCode();

            results.Add(ParseResponse(body));
        }

        return results;
    }

    public static string BuildUrl(string endpoint, string text, string sourceCode, string targetCode)
    {
        var separator = endpoint.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return $"{endpoint}{separator}text={Uri.EscapeDataString(text)}&source={Uri.EscapeDataString(sourceCode)}&target={Uri.EscapeDataString(targetCode)}";
    }

    public static string ResolveSourceCode(string? configured, string text, bool autoDetectScript)
    {
        if (autoDetectScript &&
            (string.IsNullOrWhiteSpace(configured) ||
             configured.Equals("auto", StringComparison.OrdinalIgnoreCase)))
        {
            return DetectScriptCode(text);
        }

        if (autoDetectScript && ContainsCyrillic(text) &&
            (configured!.Equals("en", StringComparison.OrdinalIgnoreCase) ||
             configured.Equals("eng_Latn", StringComparison.OrdinalIgnoreCase)))
        {
            return "rus_Cyrl";
        }

        return ToNllbCode(configured, fallback: DetectScriptCode(text));
    }

    public static string DetectScriptCode(string text)
    {
        foreach (var ch in text)
        {
            if (ch is >= '\u0400' and <= '\u04FF')
            {
                return "rus_Cyrl";
            }

            if (ch is >= '\u3040' and <= '\u30FF')
            {
                return "jpn_Jpan";
            }

            if (ch is >= '\uAC00' and <= '\uD7AF')
            {
                return "kor_Hang";
            }

            if (ch is >= '\u4E00' and <= '\u9FFF')
            {
                return "zho_Hans";
            }
        }

        return "eng_Latn";
    }

    public static string ToNllbCode(string? code, string fallback)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return fallback;
        }

        var trimmed = code.Trim();
        if (trimmed.Contains('_', StringComparison.Ordinal))
        {
            return trimmed;
        }

        return trimmed.ToLowerInvariant() switch
        {
            "en" => "eng_Latn",
            "tr" => "tur_Latn",
            "ru" => "rus_Cyrl",
            "de" => "deu_Latn",
            "fr" => "fra_Latn",
            "es" => "spa_Latn",
            "it" => "ita_Latn",
            "pt" => "por_Latn",
            "pl" => "pol_Latn",
            "nl" => "nld_Latn",
            "uk" => "ukr_Cyrl",
            "cs" => "ces_Latn",
            "ja" => "jpn_Jpan",
            "ko" => "kor_Hang",
            "zh" => "zho_Hans",
            "ar" => "arb_Arab",
            _ => fallback
        };
    }

    public static string ParseResponse(string body)
    {
        var trimmed = body.Trim();
        if (trimmed.StartsWith('{'))
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            foreach (var prop in new[] { "result", "translation", "translated_text", "translatedText", "text" })
            {
                if (root.TryGetProperty(prop, out var value) && value.ValueKind == JsonValueKind.String)
                {
                    return value.GetString() ?? trimmed;
                }
            }
        }

        return trimmed.Trim('"');
    }

    private static bool ContainsCyrillic(string text) =>
        text.Any(ch => ch is >= '\u0400' and <= '\u04FF');
}
