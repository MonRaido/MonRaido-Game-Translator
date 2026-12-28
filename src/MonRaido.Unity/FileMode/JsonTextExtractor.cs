using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MonRaido.Core.Models;
using MonRaido.Core.Text;

namespace MonRaido.Unity.FileMode;

public sealed partial class JsonTextExtractor : ITextExtractor
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly HashSet<string> TechnicalKeyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "guid", "uuid", "key", "hash", "version", "type", "sprite", "icon",
        "prefab", "path", "url", "uri", "color", "hex", "font", "shader", "scene"
    };

    [GeneratedRegex(@"^(https?://|www\.|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|#[0-9a-fA-F]{3,8}|[+-]?\d+(?:\.\d+)?)$", RegexOptions.Compiled)]
    private static partial Regex TechnicalValueRegex();

    public bool CanHandle(string filePath) =>
        Path.GetExtension(filePath).Equals(".json", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<TranslationEntry> Extract(string gameDirectory, string filePath)
    {
        var json = File.ReadAllText(filePath, Encoding.UTF8);
        var root = JsonNode.Parse(json);
        if (root is null)
        {
            return [];
        }

        var relativePath = Path.GetRelativePath(gameDirectory, filePath).Replace('\\', '/');
        var entries = new List<TranslationEntry>();
        WalkNode(root, string.Empty, null, relativePath, entries);
        return entries;
    }

    public int ApplyTranslations(string filePath, IReadOnlyDictionary<string, string> translationsByKey)
    {
        var json = File.ReadAllText(filePath, Encoding.UTF8);
        var root = JsonNode.Parse(json);
        if (root is null)
        {
            return 0;
        }

        var applied = ApplyToNode(root, string.Empty, translationsByKey);
        if (applied > 0)
        {
            var output = root.ToJsonString(WriteOptions);
            File.WriteAllText(filePath, output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        return applied;
    }

    private static void WalkNode(
        JsonNode node,
        string path,
        string? propertyName,
        string relativeFile,
        List<TranslationEntry> entries)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    if (value is null)
                    {
                        continue;
                    }

                    var childPath = string.IsNullOrEmpty(path) ? key : $"{path}.{key}";
                    WalkNode(value, childPath, key, relativeFile, entries);
                }
                break;

            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    var item = array[i];
                    if (item is null)
                    {
                        continue;
                    }

                    var childPath = $"{path}[{i}]";
                    WalkNode(item, childPath, propertyName, relativeFile, entries);
                }
                break;

            case JsonValue value when value.TryGetValue<string>(out var text):
                if (!ShouldTranslate(propertyName, text))
                {
                    return;
                }

                entries.Add(new TranslationEntry
                {
                    Id = TextHasher.CreateEntryId(relativeFile, path),
                    Key = path,
                    SourceFile = relativeFile,
                    SourceText = text,
                    SourceHash = TextHasher.ComputeSha256Hex(text),
                    Context = propertyName,
                    Status = TranslationStatus.Untranslated
                });
                break;
        }
    }

    private static int ApplyToNode(
        JsonNode node,
        string path,
        IReadOnlyDictionary<string, string> translationsByKey)
    {
        var applied = 0;

        switch (node)
        {
            case JsonObject obj:
                var keys = obj.Select(kvp => kvp.Key).ToList();
                foreach (var key in keys)
                {
                    var value = obj[key];
                    if (value is null)
                    {
                        continue;
                    }

                    var childPath = string.IsNullOrEmpty(path) ? key : $"{path}.{key}";
                    if (value is JsonValue && translationsByKey.TryGetValue(childPath, out var translated))
                    {
                        obj[key] = translated;
                        applied++;
                    }
                    else
                    {
                        applied += ApplyToNode(value, childPath, translationsByKey);
                    }
                }
                break;

            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    var item = array[i];
                    if (item is null)
                    {
                        continue;
                    }

                    var childPath = $"{path}[{i}]";
                    if (item is JsonValue && translationsByKey.TryGetValue(childPath, out var translated))
                    {
                        array[i] = translated;
                        applied++;
                    }
                    else
                    {
                        applied += ApplyToNode(item, childPath, translationsByKey);
                    }
                }
                break;
        }

        return applied;
    }

    private static bool ShouldTranslate(string? propertyName, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (propertyName is not null && TechnicalKeyNames.Contains(propertyName))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (TechnicalValueRegex().IsMatch(trimmed))
        {
            return false;
        }

        return trimmed.Any(char.IsLetter);
    }
}
