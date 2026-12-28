using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MonRaido.Core.Models;
using MonRaido.Core.Text;

namespace MonRaido.Core.Storage;

public sealed record MergeSummary(int Added, int Updated, int Unchanged, int PreservedTranslations);

public static class ProjectStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    public static void Save(TranslationProject project, string path)
    {
        ArgumentNullException.ThrowIfNull(project);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        project.UpdatedAt = DateTimeOffset.UtcNow;
        var tempPath = fullPath + ".tmp";
        var json = JsonSerializer.Serialize(project, JsonOptions);
        File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, fullPath, overwrite: true);
    }

    public static TranslationProject Load(string path)
    {
        var json = File.ReadAllText(path, Encoding.UTF8);
        return JsonSerializer.Deserialize<TranslationProject>(json, JsonOptions)
               ?? throw new InvalidDataException($"Project file could not be parsed: {path}");
    }

    /// <summary>
    /// Merges newly extracted entries into an existing project while preserving
    /// completed translations whenever the source text hash has not changed.
    /// </summary>
    public static MergeSummary MergeEntries(TranslationProject project, IEnumerable<TranslationEntry> incoming)
    {
        ArgumentNullException.ThrowIfNull(project);
        var existingById = project.Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);

        var added = 0;
        var updated = 0;
        var unchanged = 0;
        var preserved = 0;

        foreach (var entry in incoming)
        {
            if (string.IsNullOrEmpty(entry.Id))
            {
                entry.Id = TextHasher.CreateEntryId(entry.SourceFile, entry.Key);
            }

            if (string.IsNullOrEmpty(entry.SourceHash))
            {
                entry.SourceHash = TextHasher.ComputeSha256Hex(entry.SourceText);
            }

            if (!existingById.TryGetValue(entry.Id, out var current))
            {
                project.Entries.Add(entry);
                existingById[entry.Id] = entry;
                added++;
                continue;
            }

            if (string.Equals(current.SourceHash, entry.SourceHash, StringComparison.Ordinal))
            {
                unchanged++;
                if (!string.IsNullOrEmpty(current.TranslatedText))
                {
                    preserved++;
                }

                continue;
            }

            current.SourceText = entry.SourceText;
            current.SourceHash = entry.SourceHash;
            current.Context = entry.Context;
            current.Status = string.IsNullOrEmpty(current.TranslatedText)
                ? TranslationStatus.Untranslated
                : TranslationStatus.NeedsReview;
            current.UpdatedAt = DateTimeOffset.UtcNow;
            updated++;
        }

        project.UpdatedAt = DateTimeOffset.UtcNow;
        return new MergeSummary(added, updated, unchanged, preserved);
    }

    /// <summary>
    /// Exports translated entries into XUnity.AutoTranslator / runtime mod compatible
    /// "source=target" UTF-8 dictionary format with escaped newlines.
    /// </summary>
    public static int ExportXUnityDictionary(TranslationProject project, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(project);
        var fullPath = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var writtenSources = new HashSet<string>(StringComparer.Ordinal);
        var sb = new StringBuilder();
        var count = 0;

        foreach (var entry in project.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.SourceText) ||
                string.IsNullOrWhiteSpace(entry.TranslatedText) ||
                entry.Status == TranslationStatus.Ignored)
            {
                continue;
            }

            var source = EscapeAutoTranslatorLine(entry.SourceText);
            var target = EscapeAutoTranslatorLine(entry.TranslatedText);

            if (!writtenSources.Add(source))
            {
                continue;
            }

            sb.Append(source).Append('=').AppendLine(target);
            count++;
        }

        File.WriteAllText(fullPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return count;
    }

    /// <summary>
    /// Exports a compact source->target JSON dictionary for MonRaido's BepInEx plugin.
    /// </summary>
    public static int ExportRuntimeDictionaryJson(TranslationProject project, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(project);
        var fullPath = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in project.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.SourceText) ||
                string.IsNullOrWhiteSpace(entry.TranslatedText) ||
                entry.Status == TranslationStatus.Ignored)
            {
                continue;
            }

            map.TryAdd(entry.SourceText, entry.TranslatedText);
        }

        var json = JsonSerializer.Serialize(map, JsonOptions);
        File.WriteAllText(fullPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return map.Count;
    }

    private static string EscapeAutoTranslatorLine(string value)
    {
        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\r\n", "\\n", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\n", StringComparison.Ordinal)
            .Replace("=", "\\=", StringComparison.Ordinal);
    }
}
