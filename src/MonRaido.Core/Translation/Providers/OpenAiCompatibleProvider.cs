using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using MonRaido.Core.Glossary;

namespace MonRaido.Core.Translation.Providers;

public sealed class OpenAiCompatibleOptions
{
    public string Endpoint { get; set; } = "https://api.openai.com/v1/chat/completions";
    public string Model { get; set; } = "gpt-4o-mini";
    public string? ApiKey { get; set; }
    public double Temperature { get; set; } = 0.2;
}

/// <summary>
/// Works with any OpenAI-compatible Chat Completions endpoint (OpenAI, Gemini OpenAI compat,
/// DeepSeek, Ollama, LM Studio).
/// </summary>
public sealed class OpenAiCompatibleProvider : ITranslationProvider
{
    private readonly HttpClient _httpClient;
    private readonly OpenAiCompatibleOptions _options;

    public OpenAiCompatibleProvider(OpenAiCompatibleOptions options, HttpClient? httpClient = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
    }

    public string Name => $"OpenAI-Compatible ({_options.Model})";

    public async Task<IReadOnlyList<string>> TranslateBatchAsync(
        TranslationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Texts.Count == 0)
        {
            return [];
        }

        var systemPrompt = new StringBuilder();
        systemPrompt.AppendLine(
            $"You are a professional video game translator. Translate each string in the JSON array from '{request.SourceLanguage}' to '{request.TargetLanguage}'.");
        systemPrompt.AppendLine("Rules:");
        systemPrompt.AppendLine("1. Preserve all placeholder markers like [[PH0]], [[PH1]] verbatim and in valid positions.");
        systemPrompt.AppendLine("2. Return ONLY a valid JSON array of strings with the exact same length and order as the input array.");
        systemPrompt.AppendLine("3. Keep UI labels concise and natural for games.");

        if (request.Glossary is { Count: > 0 })
        {
            var glossaryText = GlossaryApplier.BuildPromptInstructions(request.Glossary);
            if (!string.IsNullOrEmpty(glossaryText))
            {
                systemPrompt.AppendLine(glossaryText);
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Context))
        {
            systemPrompt.AppendLine($"Context: {request.Context}");
        }

        var payload = new
        {
            model = _options.Model,
            temperature = _options.Temperature,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt.ToString() },
                new { role = "user", content = JsonSerializer.Serialize(request.Texts) }
            }
        };

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
        }

        using var response = await _httpClient.SendAsync(httpRequest, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        response.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(body);
        var content = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? "[]";

        var cleaned = StripCodeFence(content);
        var translated = JsonSerializer.Deserialize<List<string>>(cleaned)
                         ?? throw new InvalidDataException("Provider returned invalid JSON array.");

        if (translated.Count != request.Texts.Count)
        {
            throw new InvalidDataException(
                $"Provider returned {translated.Count} items, expected {request.Texts.Count}.");
        }

        return translated;
    }

    private static string StripCodeFence(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var firstNewline = trimmed.IndexOf('\n');
        var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        if (firstNewline >= 0 && lastFence > firstNewline)
        {
            return trimmed[(firstNewline + 1)..lastFence].Trim();
        }

        return trimmed;
    }
}
