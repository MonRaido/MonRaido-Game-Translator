using System.Text;
using System.Text.RegularExpressions;
using MonRaido.Core.Models;
using MonRaido.Core.Text;

namespace MonRaido.Core.Translation;

public sealed class ManualAiBatchOptions
{
    public int MaxCharacters { get; set; } = 4000;
    public string Separator { get; set; } = "---";
    public bool IncludeNumbers { get; set; } = true;
    public bool IncludePromptHeader { get; set; } = true;
    public bool EscapeNewlines { get; set; } = true;
    public string SourceLanguage { get; set; } = "en";
    public string TargetLanguage { get; set; } = "tr";
}

public sealed class ManualAiBatchChunk
{
    public int Index { get; init; }
    public required IReadOnlyList<TranslationEntry> Entries { get; init; }
    public required string FormattedText { get; init; }
    public int CharacterCount => FormattedText.Length;
    public bool IsImported { get; set; }
}

public sealed record ManualAiImportResult(
    bool Succeeded,
    int ExpectedCount,
    int ParsedCount,
    int AppliedCount,
    IReadOnlyList<int> MissingNumbers,
    IReadOnlyList<string> PlaceholderWarnings,
    string Message);

/// <summary>
/// Splits project entries into character-limited chunks with a custom separator
/// for manual copy-paste translation in Gemini / ChatGPT / Claude web interfaces,
/// and safely parses/aligns pasted responses back into TranslationEntry items.
/// </summary>
public static partial class ManualAiBatchHelper
{
    [GeneratedRegex(@"^\s*\[(\d+)\]\s*", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingNumberRegex();

    public static string NormalizeRawSeparator(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return "---";
        }

        return raw
            .Replace(@"\r\n", "\n", StringComparison.Ordinal)
            .Replace(@"\n", "\n", StringComparison.Ordinal)
            .Replace(@"\r", "\r", StringComparison.Ordinal)
            .Replace(@"\t", "\t", StringComparison.Ordinal);
    }

    public static string BuildJoinDelimiter(string? rawSeparator)
    {
        var expanded = NormalizeRawSeparator(rawSeparator);
        return expanded.Contains('\n', StringComparison.Ordinal)
            ? expanded
            : $"\n{expanded.Trim()}\n";
    }

    public static string BuildPromptHeader(ManualAiBatchOptions options)
    {
        var sepDisplay = NormalizeRawSeparator(options.Separator).Trim();
        if (string.IsNullOrEmpty(sepDisplay))
        {
            sepDisplay = "---";
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Aşağıdaki video oyunu metinlerini {options.SourceLanguage} dilinden doğal ve akıcı {options.TargetLanguage} diline çevir.");
        sb.AppendLine("Kurallar:");
        sb.AppendLine($"- Her kaydın arasındaki '{sepDisplay}' ayracını aynen koru.");
        if (options.IncludeNumbers)
        {
            sb.AppendLine("- Başındaki [1], [2] gibi sıra numaralarını silme ve değiştirme.");
        }
        sb.AppendLine("- {0}, %d, %s, <color=...> gibi yer tutucu ve etiketleri aynen koru.");
        if (options.EscapeNewlines)
        {
            sb.AppendLine(@"- Metin içindeki \n karakterlerini gerçek satır sonuna çevirme, \n olarak bırak.");
        }
        sb.AppendLine("- Açıklama, giriş veya not yazma; yalnızca çevrilmiş metni döndür.");
        sb.AppendLine();
        return sb.ToString();
    }

    public static IReadOnlyList<ManualAiBatchChunk> BuildChunks(
        IEnumerable<TranslationEntry> entries,
        ManualAiBatchOptions options)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(options);

        var maxChars = Math.Max(200, options.MaxCharacters);
        var delimiter = BuildJoinDelimiter(options.Separator);
        var header = options.IncludePromptHeader ? BuildPromptHeader(options) : string.Empty;

        var allEntries = entries.ToList();
        var chunks = new List<ManualAiBatchChunk>();
        var currentEntries = new List<TranslationEntry>();
        var currentBody = new StringBuilder();

        void Flush()
        {
            if (currentEntries.Count == 0)
            {
                return;
            }

            var text = header + currentBody;
            chunks.Add(new ManualAiBatchChunk
            {
                Index = chunks.Count + 1,
                Entries = currentEntries.ToList(),
                FormattedText = text
            });
            currentEntries.Clear();
            currentBody.Clear();
        }

        foreach (var entry in allEntries)
        {
            var nextNum = currentEntries.Count + 1;
            var candidate = FormatSingleEntry(entry.SourceText, nextNum, options);
            var projectedLength = header.Length + currentBody.Length + (currentEntries.Count > 0 ? delimiter.Length : 0) + candidate.Length;

            if (currentEntries.Count > 0 && projectedLength > maxChars)
            {
                Flush();
                nextNum = 1;
                candidate = FormatSingleEntry(entry.SourceText, nextNum, options);
            }

            if (currentEntries.Count > 0)
            {
                currentBody.Append(delimiter);
            }

            currentBody.Append(candidate);
            currentEntries.Add(entry);
        }

        Flush();
        return chunks;
    }

    public static IReadOnlyList<string> SplitResponseSegments(string? pastedResponse, string? rawSeparator)
    {
        if (string.IsNullOrWhiteSpace(pastedResponse))
        {
            return [];
        }

        var cleaned = StripCodeFence(pastedResponse.Replace("\r\n", "\n").Trim());
        var sepExpanded = NormalizeRawSeparator(rawSeparator);
        var sepToken = sepExpanded.Contains('\n', StringComparison.Ordinal)
            ? sepExpanded
            : sepExpanded.Trim();

        if (string.IsNullOrEmpty(sepToken))
        {
            sepToken = "---";
        }

        return cleaned
            .Split([sepToken], StringSplitOptions.None)
            .Select(s => s.Trim())
            .Where(s => !string.IsNullOrEmpty(s))
            .ToList();
    }

    public static ManualAiImportResult ParseAndApply(
        ManualAiBatchChunk chunk,
        string pastedResponse,
        ManualAiBatchOptions options,
        TranslationStatus targetStatus = TranslationStatus.NeedsReview)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        ArgumentNullException.ThrowIfNull(options);

        var expected = chunk.Entries.Count;
        if (string.IsNullOrWhiteSpace(pastedResponse))
        {
            return new ManualAiImportResult(
                false,
                expected,
                0,
                0,
                [],
                [],
                "Yapıştırılan yanıt boş.");
        }

        var sepExpanded = NormalizeRawSeparator(options.Separator);
        var sepDisplay = (sepExpanded.Contains('\n', StringComparison.Ordinal) ? sepExpanded : sepExpanded.Trim())
            .Replace("\n", "\\n", StringComparison.Ordinal);
        if (string.IsNullOrEmpty(sepDisplay))
        {
            sepDisplay = "---";
        }

        var rawSegments = SplitResponseSegments(pastedResponse, options.Separator);
        var missingNumbers = new List<int>();
        var duplicateNumbers = new List<int>();
        var placeholderWarnings = new List<string>();

        // Strict check #1: separator-split item count MUST equal sent entry count.
        if (rawSegments.Count != expected)
        {
            if (options.IncludeNumbers)
            {
                var foundNums = new HashSet<int>();
                foreach (var seg in rawSegments)
                {
                    var m = LeadingNumberRegex().Match(seg);
                    if (m.Success && int.TryParse(m.Groups[1].Value, out var n))
                    {
                        if (!foundNums.Add(n))
                        {
                            duplicateNumbers.Add(n);
                        }
                    }
                }

                if (foundNums.Count > 0)
                {
                    for (var i = 1; i <= expected; i++)
                    {
                        if (!foundNums.Contains(i))
                        {
                            missingNumbers.Add(i);
                        }
                    }
                }
            }

            var detail = missingNumbers.Count > 0
                ? $" Eksik numaralar: {string.Join(", ", missingNumbers.Take(15))}{(missingNumbers.Count > 15 ? "..." : "")}."
                : string.Empty;
            var dupDetail = duplicateNumbers.Count > 0
                ? $" Tekrar eden numaralar: {string.Join(", ", duplicateNumbers.Distinct().Take(10))}."
                : string.Empty;

            return new ManualAiImportResult(
                false,
                expected,
                rawSegments.Count,
                0,
                missingNumbers,
                [],
                $"Sayı uyuşmuyor! Verilen: {expected}, Gelen (ayraçla ayrılan): {rawSegments.Count}.{detail}{dupDetail} Hiçbir satır değiştirilmedi; ayraç ('{sepDisplay}') ve yanıtı kontrol edin.");
        }

        var applied = 0;

        if (options.IncludeNumbers)
        {
            var numbered = new Dictionary<int, string>();
            var invalidCount = 0;
            foreach (var seg in rawSegments)
            {
                var match = LeadingNumberRegex().Match(seg);
                if (!match.Success || !int.TryParse(match.Groups[1].Value, out var num))
                {
                    invalidCount++;
                    continue;
                }

                var body = seg[match.Length..].Trim();
                if (options.EscapeNewlines)
                {
                    body = UnescapeNewlines(body);
                }

                if (num < 1 || num > expected || string.IsNullOrEmpty(body))
                {
                    invalidCount++;
                    continue;
                }

                if (!numbered.TryAdd(num, body))
                {
                    duplicateNumbers.Add(num);
                }
            }

            // If user/AI kept numbering, require exact 1..expected coverage with zero duplicates.
            if (numbered.Count > 0)
            {
                for (var i = 1; i <= expected; i++)
                {
                    if (!numbered.ContainsKey(i))
                    {
                        missingNumbers.Add(i);
                    }
                }

                if (missingNumbers.Count > 0 || duplicateNumbers.Count > 0 || invalidCount > 0)
                {
                    var missDetail = missingNumbers.Count > 0
                        ? $" Eksik: {string.Join(", ", missingNumbers.Take(15))}{(missingNumbers.Count > 15 ? "..." : "")}."
                        : string.Empty;
                    var dupDetail = duplicateNumbers.Count > 0
                        ? $" Tekrar: {string.Join(", ", duplicateNumbers.Distinct().Take(10))}."
                        : string.Empty;
                    var invDetail = invalidCount > 0
                        ? $" Numarasız/boş/aralık dışı: {invalidCount}."
                        : string.Empty;

                    return new ManualAiImportResult(
                        false,
                        expected,
                        rawSegments.Count,
                        0,
                        missingNumbers,
                        [],
                        $"Numara eşleşmesi tam değil! Verilen: {expected}, Geçerli numaralı: {numbered.Count}.{missDetail}{dupDetail}{invDetail} Hiçbir satır değiştirilmedi.");
                }

                for (var i = 1; i <= expected; i++)
                {
                    ApplyOne(chunk.Entries[i - 1], numbered[i], targetStatus, placeholderWarnings);
                    applied++;
                }

                chunk.IsImported = true;
                return new ManualAiImportResult(
                    true,
                    expected,
                    rawSegments.Count,
                    applied,
                    [],
                    placeholderWarnings,
                    $"Parça {chunk.Index}: {applied}/{expected} satır birebir doğrulandı ve numara ile uygulandı.");
            }
        }

        // Positional mode (counts already strictly verified equal to expected).
        for (var i = 0; i < expected; i++)
        {
            var body = options.EscapeNewlines ? UnescapeNewlines(rawSegments[i]) : rawSegments[i];
            ApplyOne(chunk.Entries[i], body, targetStatus, placeholderWarnings);
            applied++;
        }

        chunk.IsImported = true;
        return new ManualAiImportResult(
            true,
            expected,
            rawSegments.Count,
            applied,
            [],
            placeholderWarnings,
            $"Parça {chunk.Index}: {applied}/{expected} satır birebir doğrulandı ve sırayla uygulandı.");
    }

    private static string FormatSingleEntry(string sourceText, int number, ManualAiBatchOptions options)
    {
        var text = options.EscapeNewlines ? EscapeNewlines(sourceText) : sourceText;
        return options.IncludeNumbers ? $"[{number}] {text}" : text;
    }

    private static void ApplyOne(
        TranslationEntry entry,
        string translated,
        TranslationStatus targetStatus,
        List<string> warnings)
    {
        var masked = PlaceholderMasker.Mask(entry.SourceText);
        if (masked.Tokens.Count > 0)
        {
            var normalizedTranslated = translated.Replace("\r\n", "\n", StringComparison.Ordinal);
            foreach (var token in masked.Tokens)
            {
                if (string.IsNullOrWhiteSpace(token))
                {
                    continue;
                }

                if (!normalizedTranslated.Contains(token, StringComparison.Ordinal))
                {
                    warnings.Add($"[{entry.Key}] Eksik yer tutucu: {token}");
                }
            }
        }

        entry.TranslatedText = translated;
        entry.Status = targetStatus;
        entry.UpdatedAt = DateTimeOffset.UtcNow;
    }

    private static string EscapeNewlines(string text)
    {
        return text
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
    }

    private static string UnescapeNewlines(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                var next = text[i + 1];
                if (next == 'n')
                {
                    sb.Append('\n');
                    i++;
                    continue;
                }

                if (next == '\\')
                {
                    sb.Append('\\');
                    i++;
                    continue;
                }
            }

            sb.Append(text[i]);
        }

        return sb.ToString();
    }

    private static string StripCodeFence(string text)
    {
        if (!text.StartsWith("```", StringComparison.Ordinal))
        {
            return text;
        }

        var firstNewline = text.IndexOf('\n');
        var lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
        if (firstNewline >= 0 && lastFence > firstNewline)
        {
            return text[(firstNewline + 1)..lastFence].Trim();
        }

        return text;
    }
}
